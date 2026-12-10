<?php
declare(strict_types=1);
require __DIR__ . '/lib.php';

lm_cors();
lm_method('GET');

$sha = strtoupper(trim((string)($_GET['download'] ?? '')));
if (!preg_match('/^[A-F0-9]{64}$/', $sha)) {
    lm_error(400, 'bad sha256');
}

$pdo = lm_db();
$stmt = $pdo->prepare('SELECT filename FROM icc_profiles WHERE sha256 = ? AND status = "approved" LIMIT 1');
$stmt->execute([$sha]);
$row = $stmt->fetch();
if (!$row) {
    lm_error(404, 'not found');
}

$file = '/var/lib/lm/icc/' . strtolower($sha) . '.icc';
if (!is_file($file)) {
    lm_error(404, 'file missing');
}
$name = preg_replace('/[^A-Za-z0-9._-]+/', '_', basename((string)($row['filename'] ?? ($sha . '.icc'))));
header('Content-Type: application/vnd.iccprofile');
header('Content-Disposition: attachment; filename="' . $name . '"');
header('Content-Length: ' . (string)filesize($file));
header('X-Content-Type-Options: nosniff');
readfile($file);
