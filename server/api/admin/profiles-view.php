<?php
declare(strict_types=1);
require '/var/www/usage/api/lib.php';

$id = trim((string)($_GET['id'] ?? ''));
if (!preg_match('/^[a-f0-9]{16}$/', $id)) {
    http_response_code(400);
    exit('bad id');
}
$pdo = lm_db();
$stmt = $pdo->prepare('SELECT payload FROM shared_profiles WHERE id = ?');
$stmt->execute([$id]);
$row = $stmt->fetch();
if (!$row) {
    http_response_code(404);
    exit('not found');
}
header('Content-Type: text/plain; charset=utf-8');
header('Cache-Control: no-store');
echo $row['payload'];
