<?php
declare(strict_types=1);
require '/var/www/usage/api/lib.php';

lm_cors();
lm_method('POST');
$origin = (string)($_SERVER['HTTP_ORIGIN'] ?? '');
if ($origin !== '' && $origin !== 'https://stats.l-mechrevo.cn') {
    lm_error(403, 'bad origin');
}
$id = trim((string)($_POST['id'] ?? ''));
if (!preg_match('/^[a-f0-9]{16}$/', $id)) {
    lm_error(400, 'bad id');
}
$action = (string)($_POST['action'] ?? '');
$pdo = lm_db();
if ($action === 'approve') {
    $pdo->prepare('UPDATE shared_profiles SET status = "approved" WHERE id = ?')->execute([$id]);
    lm_ok(['id' => $id, 'status' => 'approved']);
}
if ($action === 'delete') {
    $pdo->prepare('DELETE FROM shared_profiles WHERE id = ?')->execute([$id]);
    lm_ok(['id' => $id, 'status' => 'deleted']);
}
lm_error(400, 'bad action');
