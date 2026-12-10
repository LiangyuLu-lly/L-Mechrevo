<?php
declare(strict_types=1);
require '/var/www/usage/api/lib.php';

lm_cors();
lm_method('POST');

$origin = (string)($_SERVER['HTTP_ORIGIN'] ?? '');
if ($origin !== '' && $origin !== 'https://stats.l-mechrevo.cn') {
    lm_error(403, 'bad origin');
}
if (!isset($_FILES['file']) || !is_array($_FILES['file'])) {
    lm_error(400, 'missing file');
}
$file = $_FILES['file'];
if (($file['error'] ?? UPLOAD_ERR_NO_FILE) !== UPLOAD_ERR_OK) {
    lm_error(400, 'upload error');
}
$size = (int)($file['size'] ?? 0);
if ($size <= 0 || $size > 4 * 1024 * 1024) {
    lm_error(413, 'file too large');
}
$name = preg_replace('/[^A-Za-z0-9._-]+/', '_', basename((string)($file['name'] ?? 'profile.icc')));
if (!preg_match('/\.(icc|icm)$/i', (string)$name)) {
    lm_error(400, 'icc/icm required');
}
$bytes = file_get_contents((string)$file['tmp_name'], false, null, 0, 64);
if ($bytes === false || strlen($bytes) < 40 || substr($bytes, 36, 4) !== 'acsp') {
    lm_error(400, 'not an ICC profile');
}

$sha = strtoupper(hash_file('sha256', (string)$file['tmp_name']));
$dir = '/var/lib/lm/icc';
if (!is_dir($dir)) {
    mkdir($dir, 0750, true);
}
$dest = $dir . '/' . strtolower($sha) . '.icc';
if (!move_uploaded_file((string)$file['tmp_name'], $dest)) {
    lm_error(500, 'store failed');
}
chmod($dest, 0640);

function icc_array(string $key): string
{
    $raw = trim((string)($_POST[$key] ?? ''));
    if ($raw === '') {
        return '[]';
    }
    $out = [];
    foreach (preg_split('/[\s,;]+/', $raw) ?: [] as $part) {
        $part = trim($part);
        if ($part !== '' && mb_strlen($part) <= 80) {
            $out[] = $part;
        }
        if (count($out) >= 20) {
            break;
        }
    }
    return json_encode(array_values(array_unique($out)), JSON_UNESCAPED_UNICODE);
}

$id = bin2hex(random_bytes(8));
$profileName = trim((string)($_POST['name'] ?? ''));
if ($profileName === '') {
    $profileName = $name;
}
$profileName = mb_substr($profileName, 0, 100);
$auto = !empty($_POST['auto_match']) ? 1 : 0;

$pdo = lm_db();
$stmt = $pdo->prepare(
    'INSERT INTO icc_profiles(id, sha256, filename, name, pnp, friendly, serial, mac, auto_match, size, created_at, status) ' .
    'VALUES(?,?,?,?,?,?,?,?,?,?,?, "approved")'
);
$stmt->execute([
    $id,
    $sha,
    $name,
    $profileName,
    icc_array('pnp'),
    icc_array('friendly'),
    icc_array('serial'),
    icc_array('mac'),
    $auto,
    $size,
    lm_now(),
]);

lm_ok([
    'id' => $id,
    'sha256' => $sha,
    'size' => $size,
    'note' => '已入库；运行 sign-icc-manifest.py 并上传 icc-signed.json 后客户端才可自动匹配',
]);
