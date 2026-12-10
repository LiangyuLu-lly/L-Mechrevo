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

$pdo = lm_db();
$stmt = $pdo->prepare('SELECT sha256 FROM icc_profiles WHERE id = ?');
$stmt->execute([$id]);
$row = $stmt->fetch();
if (!$row) {
    lm_error(404, 'not found');
}
$pdo->prepare('DELETE FROM icc_profiles WHERE id = ?')->execute([$id]);
$stmt = $pdo->prepare('SELECT COUNT(*) AS c FROM icc_profiles WHERE sha256 = ?');
$stmt->execute([$row['sha256']]);
if ((int)($stmt->fetch()['c'] ?? 0) === 0) {
    @unlink('/var/lib/lm/icc/' . strtolower($row['sha256']) . '.icc');
}
lm_ok(['deleted' => $id]);
