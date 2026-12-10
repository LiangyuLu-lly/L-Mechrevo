<?php
declare(strict_types=1);
require __DIR__ . '/lib.php';

lm_cors();
lm_method('POST');
lm_rate_limit('heartbeat', 120, 60);

$data = lm_json_body(16384);
$event = lm_text($data, 'event', 16);
if (!in_array($event, ['start', 'beat', 'stop'], true)) {
    $event = 'beat';
}

$pdo = lm_db();
$stmt = $pdo->prepare(
    'INSERT INTO heartbeats(received_at, install_id, version, event, model, project, bios, gpu, gpu_name, cpu, ' .
    'gcu, keyboard, lightbar, elevated, tier, port, os, upd, errors, ip_hash) ' .
    'VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)'
);
$stmt->execute([
    lm_now(),
    lm_text($data, 'id', 64),
    lm_text($data, 'ver', 80),
    $event,
    lm_text($data, 'model', 80),
    lm_text($data, 'project', 80),
    lm_text($data, 'bios', 80),
    lm_text($data, 'gpu', 16),
    lm_text($data, 'gpu_name', 80),
    lm_text($data, 'cpu', 80),
    lm_bool($data, 'gcu'),
    lm_bool($data, 'keyboard'),
    lm_bool($data, 'lightbar'),
    lm_bool($data, 'elevated'),
    lm_text($data, 'tier', 80),
    lm_int($data, 'port', 0, 65535),
    lm_text($data, 'os', 80),
    lm_text($data, 'upd', 80),
    lm_int($data, 'errors', 0, 1000000),
    lm_ip_hash(),
]);

lm_json(200, ['ok' => true]);
