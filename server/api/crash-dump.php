<?php
declare(strict_types=1);
require __DIR__ . '/lib.php';

lm_cors();
lm_method('POST');
lm_rate_limit('crash-dump', 4, 3600);

if (!isset($_FILES['file']) || !is_array($_FILES['file'])) {
    lm_error(400, 'missing file');
}
$file = $_FILES['file'];
if (($file['error'] ?? UPLOAD_ERR_NO_FILE) !== UPLOAD_ERR_OK) {
    lm_error(400, 'upload error');
}
$size = (int)($file['size'] ?? 0);
if ($size <= 0 || $size > 128 * 1024 * 1024) {
    lm_error(413, 'file too large');
}
$name = basename((string)($file['name'] ?? 'crash.dmp'));
if (!preg_match('/\.(dmp|zip)$/i', $name)) {
    lm_error(400, 'dmp or zip required');
}
$tmp = (string)$file['tmp_name'];
$sha = strtoupper(hash_file('sha256', $tmp));
if ($sha === false) {
    lm_error(500, 'hash failed');
}
$declared = strtoupper(trim((string)($_POST['sha256'] ?? '')));
if ($declared !== '' && !hash_equals($sha, $declared)) {
    lm_error(400, 'sha256 mismatch');
}

$pdo = lm_db();
$total = (int)$pdo->query('SELECT COALESCE(SUM(size), 0) FROM crash_dumps')->fetchColumn();
if ($total > 4 * 1024 * 1024 * 1024) {
    lm_error(507, 'crash dump storage full');
}
$existing = $pdo->prepare('SELECT sha256, size FROM crash_dumps WHERE sha256 = ?');
$existing->execute([$sha]);
if ($existing->fetch()) {
    lm_ok(['sha256' => $sha, 'size' => $size, 'duplicate' => true]);
}

$dir = LM_CRASH_DIR . '/' . gmdate('Ym');
if (!is_dir($dir) && !mkdir($dir, 0750, true) && !is_dir($dir)) {
    lm_error(500, 'store failed');
}
$dest = $dir . '/' . $sha . '.dmp';
if (!move_uploaded_file($tmp, $dest)) {
    lm_error(500, 'store failed');
}
chmod($dest, 0640);
$realSize = (int)filesize($dest);

$stmt = $pdo->prepare(
    'INSERT OR IGNORE INTO crash_dumps(sha256, received_at, install_id, version, filename, size, path, ip_hash) ' .
    'VALUES(?,?,?,?,?,?,?,?)'
);
$stmt->execute([
    $sha,
    lm_now(),
    mb_substr(lm_text($_POST, 'install_id', 64), 0, 64),
    mb_substr(lm_text($_POST, 'version', 80), 0, 80),
    mb_substr($name, 0, 120),
    $realSize,
    $dest,
    lm_ip_hash(),
]);
lm_ok(['sha256' => $sha, 'size' => $realSize, 'duplicate' => false]);
