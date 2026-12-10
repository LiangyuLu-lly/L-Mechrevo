<?php
declare(strict_types=1);
require '/var/www/usage/api/lib.php';

lm_cors();
lm_method('POST');
$sha = strtoupper(trim((string)($_POST['sha'] ?? '')));
if (!preg_match('/^[A-F0-9]{64}$/', $sha)) {
    lm_error(400, 'bad sha');
}
$report = (string)($_POST['report'] ?? '');
if (strlen($report) > 512 * 1024) {
    lm_error(413, 'report too large');
}
$pdo = lm_db();
$stmt = $pdo->prepare('UPDATE crash_dumps SET report = ? WHERE sha256 = ?');
$stmt->execute([$report, $sha]);
if ($stmt->rowCount() === 0) {
    lm_error(404, 'not found');
}
lm_ok(['sha256' => $sha, 'report_bytes' => strlen($report)]);
