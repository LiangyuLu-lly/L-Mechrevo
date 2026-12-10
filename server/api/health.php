<?php
declare(strict_types=1);
require __DIR__ . '/lib.php';

lm_cors();
lm_method('GET');

try {
    $pdo = lm_db();
    $hb = $pdo->query('SELECT COUNT(*) AS c FROM heartbeats')->fetch();
    $logs = $pdo->query('SELECT COUNT(*) AS c FROM logs')->fetch();
    $crashes = $pdo->query('SELECT COUNT(*) AS c FROM logs WHERE crashed = 1')->fetch();
    $fb = $pdo->query('SELECT COUNT(*) AS c FROM feedback')->fetch();
    $diag = $pdo->query('SELECT COUNT(*) AS c FROM diagnostics')->fetch();
    $dumps = $pdo->query('SELECT COUNT(*) AS c, COALESCE(SUM(size),0) AS b FROM crash_dumps')->fetch();
    lm_ok([
        'time' => lm_now(),
        'db' => true,
        'uploads_writable' => is_writable(LM_UPLOAD_DIR),
        'crashdumps_writable' => is_writable(LM_CRASH_DIR),
        'disk_free' => (int)disk_free_space('/var/lib/lm'),
        'disk_total' => (int)disk_total_space('/var/lib/lm'),
        'counts' => [
            'heartbeats' => (int)($hb['c'] ?? 0),
            'logs' => (int)($logs['c'] ?? 0),
            'crashes' => (int)($crashes['c'] ?? 0),
            'feedback' => (int)($fb['c'] ?? 0),
            'diagnostics' => (int)($diag['c'] ?? 0),
            'crash_dumps' => (int)($dumps['c'] ?? 0),
            'crash_dump_bytes' => (int)($dumps['b'] ?? 0),
        ],
    ]);
} catch (Throwable $e) {
    lm_error(503, 'unhealthy');
}
