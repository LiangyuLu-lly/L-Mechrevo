<?php
declare(strict_types=1);
require '/var/www/usage/api/lib.php';

lm_cors();
lm_method('POST');
$sha = strtoupper(trim((string)($_POST['sha'] ?? '')));
if (!preg_match('/^[A-F0-9]{64}$/', $sha)) {
    lm_error(400, 'bad sha');
}
$pdo = lm_db();
$stmt = $pdo->prepare('SELECT path FROM crash_dumps WHERE sha256 = ?');
$stmt->execute([$sha]);
$row = $stmt->fetch();
if ($row) {
    $real = realpath((string)$row['path']);
    $base = realpath(LM_CRASH_DIR);
    if ($real !== false && $base !== false && str_starts_with($real, $base . DIRECTORY_SEPARATOR) && is_file($real)) {
        unlink($real);
    }
    $pdo->prepare('DELETE FROM crash_dumps WHERE sha256 = ?')->execute([$sha]);
}
lm_ok(['sha256' => $sha, 'status' => 'deleted']);
