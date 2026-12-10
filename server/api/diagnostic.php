<?php
declare(strict_types=1);
require __DIR__ . '/lib.php';

lm_cors();
lm_method('POST');
lm_rate_limit('diagnostic', 3, 3600);

if (!isset($_FILES['file']) || !is_array($_FILES['file'])) {
    lm_error(400, 'missing file');
}
$file = $_FILES['file'];
if (($file['error'] ?? UPLOAD_ERR_NO_FILE) !== UPLOAD_ERR_OK) {
    lm_error(400, 'upload error');
}
$size = (int)($file['size'] ?? 0);
if ($size <= 0 || $size > 50 * 1024 * 1024) {
    lm_error(413, 'file too large');
}
$name = basename((string)($file['name'] ?? 'diagnostic.zip'));
if (!preg_match('/\.zip$/i', $name)) {
    lm_error(400, 'zip required');
}

$mime = '';
if (function_exists('finfo_open')) {
    $fi = finfo_open(FILEINFO_MIME_TYPE);
    if ($fi !== false) {
        $mime = (string)finfo_file($fi, (string)$file['tmp_name']);
        finfo_close($fi);
    }
}
if (!in_array($mime, ['application/zip', 'application/x-zip-compressed', 'application/octet-stream'], true)) {
    lm_error(400, 'zip required');
}

$ticket = 'LM-' . gmdate('Ymd') . '-' . strtoupper(bin2hex(random_bytes(3)));
$dest = LM_UPLOAD_DIR . '/' . $ticket . '.zip';
if (!move_uploaded_file((string)$file['tmp_name'], $dest)) {
    lm_error(500, 'store failed');
}
chmod($dest, 0640);
$sha = hash_file('sha256', $dest);
$realSize = filesize($dest);

$pdo = lm_db();
$stmt = $pdo->prepare(
    'INSERT INTO diagnostics(ticket, received_at, version, model, note, filename, size, sha256, ip_hash) ' .
    'VALUES(?,?,?,?,?,?,?,?,?)'
);
$stmt->execute([
    $ticket,
    lm_now(),
    lm_text($_POST, 'ver', 80),
    lm_text($_POST, 'model', 80),
    lm_text($_POST, 'note', 500),
    $name,
    (int)$realSize,
    $sha,
    lm_ip_hash(),
]);

lm_ok(['ticket' => $ticket, 'size' => (int)$realSize, 'sha256' => $sha]);
