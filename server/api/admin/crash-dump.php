<?php
declare(strict_types=1);
require '/var/www/usage/api/lib.php';

$sha = strtoupper(trim((string)($_GET['sha'] ?? '')));
if (!preg_match('/^[A-F0-9]{64}$/', $sha)) {
    http_response_code(400);
    exit('bad sha');
}
$pdo = lm_db();
$stmt = $pdo->prepare('SELECT path, filename FROM crash_dumps WHERE sha256 = ?');
$stmt->execute([$sha]);
$row = $stmt->fetch();
if (!$row) {
    http_response_code(404);
    exit('not found');
}
$real = realpath((string)$row['path']);
$base = realpath(LM_CRASH_DIR);
if ($real === false || $base === false || !str_starts_with($real, $base . DIRECTORY_SEPARATOR) || !is_file($real)) {
    http_response_code(404);
    exit('not found');
}
header('Content-Type: application/octet-stream');
header('Content-Disposition: attachment; filename="' . $sha . '.dmp"');
header('Content-Length: ' . (string)filesize($real));
header('Cache-Control: no-store');
readfile($real);
