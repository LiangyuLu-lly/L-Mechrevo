<?php
declare(strict_types=1);
require __DIR__ . '/lib.php';

lm_cors();
lm_method('POST');
lm_rate_limit('log', 12, 60);

$data = lm_json_body(140000);
$batch = lm_text($data, 'batch', 64, true);
$log = $data['log'] ?? '';
if (!is_string($log)) {
    lm_error(400, 'invalid log');
}
if (strlen($log) > 131072) {
    lm_error(413, 'log too large');
}

$bytes = strlen($log);
$sha = strtoupper(hash('sha256', $log));
$crashed = str_contains($log, '--- crash ---') ? 1 : 0;

$installId = lm_text($data, 'id', 64);
$quotaKey = $installId !== '' ? $installId : 'ip:' . lm_ip_hash();

$pdo = lm_db();
// Keep the first 30 batches per install per day. The client still gets a valid
// receipt for later batches, so it stops retrying; we just do not store the flood.
if (lm_log_quota($quotaKey, 30)) {
    $stored = strlen($log) > 16384 ? substr($log, -16384) : $log;
    $blob = gzcompress($stored, 6);
    $stmt = $pdo->prepare(
        'INSERT OR IGNORE INTO logs(received_at, install_id, version, batch, bytes, sha256, body, body_blob, compressed, stored_bytes, crashed, ip_hash) ' .
        'VALUES(?,?,?,?,?,?,?,?,?,?,?,?)'
    );
    $stmt->bindValue(1, lm_now());
    $stmt->bindValue(2, $installId);
    $stmt->bindValue(3, lm_text($data, 'ver', 80));
    $stmt->bindValue(4, $batch);
    $stmt->bindValue(5, $bytes, PDO::PARAM_INT);
    $stmt->bindValue(6, $sha);
    $stmt->bindValue(7, null, PDO::PARAM_NULL);
    $stmt->bindValue(8, $blob, PDO::PARAM_LOB);
    $stmt->bindValue(9, 1, PDO::PARAM_INT);
    $stmt->bindValue(10, strlen($stored), PDO::PARAM_INT);
    $stmt->bindValue(11, $crashed, PDO::PARAM_INT);
    $stmt->bindValue(12, lm_ip_hash());
    $stmt->execute();
}

lm_json(200, [
    'ok' => true,
    'batch' => $batch,
    'bytes' => $bytes,
    'sha256' => $sha,
]);
