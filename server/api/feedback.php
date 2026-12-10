<?php
declare(strict_types=1);
require __DIR__ . '/lib.php';

lm_cors();
lm_method('POST');
lm_rate_limit('feedback', 6, 3600);

$data = lm_json_body(262144);
$message = lm_text($data, 'message', 4000);
if ($message === '') {
    $message = lm_text($data, 'msg', 4000);
}
if (mb_strlen($message, 'UTF-8') < 10) {
    lm_error(400, 'message too short');
}

$ticket = 'LM-' . gmdate('Ymd') . '-' . strtoupper(bin2hex(random_bytes(3)));
$logBody = '';
if (isset($data['log']) && is_string($data['log'])) {
    $logBody = substr($data['log'], 0, 65536);
}

$pdo = lm_db();
$stmt = $pdo->prepare(
    'INSERT INTO feedback(ticket, received_at, version, model, contact, message, include_logs, log_body, ip_hash) ' .
    'VALUES(?,?,?,?,?,?,?,?,?)'
);
$stmt->execute([
    $ticket,
    lm_now(),
    lm_text($data, 'ver', 80),
    lm_text($data, 'model', 80),
    lm_text($data, 'contact', 200),
    $message,
    lm_bool($data, 'include_logs'),
    $logBody,
    lm_ip_hash(),
]);

lm_ok(['ticket' => $ticket]);
