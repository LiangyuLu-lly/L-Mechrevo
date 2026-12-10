<?php
declare(strict_types=1);
require '/var/www/usage/api/lib.php';

$sha = strtoupper(trim((string)($_GET['sha'] ?? '')));
if (!preg_match('/^[A-F0-9]{64}$/', $sha)) {
    http_response_code(400);
    exit('bad sha');
}
$pdo = lm_db();
$stmt = $pdo->prepare('SELECT report FROM crash_dumps WHERE sha256 = ?');
$stmt->execute([$sha]);
$row = $stmt->fetch();
if (!$row || trim((string)$row['report']) === '') {
    http_response_code(404);
    exit('no report');
}
header('Content-Type: text/plain; charset=utf-8');
header('Cache-Control: no-store');
echo $row['report'];
