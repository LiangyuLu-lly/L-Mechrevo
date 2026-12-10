<?php
declare(strict_types=1);

const LM_DB_PATH = '/var/lib/lm/lm.sqlite';
const LM_UPLOAD_DIR = '/var/lib/lm/uploads';
const LM_CRASH_DIR = '/var/lib/lm/crashdumps';

header('X-Content-Type-Options: nosniff');
header('Referrer-Policy: no-referrer');

function lm_json(int $status, array $payload): void
{
    http_response_code($status);
    header('Content-Type: application/json; charset=utf-8');
    header('Cache-Control: no-store');
    echo json_encode($payload, JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES | JSON_INVALID_UTF8_SUBSTITUTE);
    exit;
}

function lm_ok(array $data = []): void
{
    lm_json(200, ['ok' => true, 'data' => $data]);
}

function lm_error(int $status, string $message): void
{
    lm_json($status, ['ok' => false, 'error' => $message]);
}

function lm_cors(): void
{
    $origin = $_SERVER['HTTP_ORIGIN'] ?? '';
    if (in_array($origin, ['https://l-mechrevo.cn', 'https://www.l-mechrevo.cn'], true)) {
        header('Access-Control-Allow-Origin: ' . $origin);
        header('Vary: Origin');
        header('Access-Control-Allow-Methods: GET, POST, OPTIONS');
        header('Access-Control-Allow-Headers: Content-Type');
        header('Access-Control-Max-Age: 600');
    }
    if (($_SERVER['REQUEST_METHOD'] ?? 'GET') === 'OPTIONS') {
        http_response_code(204);
        exit;
    }
}

function lm_method(string $method): void
{
    if (($_SERVER['REQUEST_METHOD'] ?? 'GET') !== $method) {
        lm_error(405, 'method not allowed');
    }
}

function lm_body(int $maxBytes): string
{
    $len = (int)($_SERVER['CONTENT_LENGTH'] ?? 0);
    if ($len > $maxBytes) {
        lm_error(413, 'body too large');
    }
    $raw = file_get_contents('php://input');
    if ($raw === false) {
        lm_error(400, 'empty body');
    }
    if (strlen($raw) > $maxBytes) {
        lm_error(413, 'body too large');
    }
    return $raw;
}

function lm_json_body(int $maxBytes): array
{
    $raw = lm_body($maxBytes);
    $data = json_decode($raw, true);
    if (!is_array($data)) {
        lm_error(400, 'invalid json');
    }
    return $data;
}

function lm_text(array $data, string $key, int $max = 200, bool $required = false): string
{
    $value = $data[$key] ?? '';
    if (!is_string($value)) {
        if ($required) {
            lm_error(400, 'invalid ' . $key);
        }
        return '';
    }
    $value = trim($value);
    if (mb_strlen($value, 'UTF-8') > $max) {
        $value = mb_substr($value, 0, $max, 'UTF-8');
    }
    if ($required && $value === '') {
        lm_error(400, 'missing ' . $key);
    }
    return $value;
}

function lm_int(array $data, string $key, int $min = 0, int $max = 1000000): int
{
    $value = $data[$key] ?? $min;
    if (!is_int($value) && !is_numeric($value)) {
        return $min;
    }
    return max($min, min($max, (int)$value));
}

function lm_bool(array $data, string $key): int
{
    return !empty($data[$key]) ? 1 : 0;
}

function lm_ip_hash(): string
{
    $ip = $_SERVER['REMOTE_ADDR'] ?? '';
    return hash('sha256', $ip . '|lm-2026-12');
}

function lm_db(): PDO
{
    static $pdo = null;
    if ($pdo instanceof PDO) {
        return $pdo;
    }
    $pdo = new PDO('sqlite:' . LM_DB_PATH);
    $pdo->setAttribute(PDO::ATTR_ERRMODE, PDO::ERRMODE_EXCEPTION);
    $pdo->setAttribute(PDO::ATTR_DEFAULT_FETCH_MODE, PDO::FETCH_ASSOC);
    $pdo->exec('PRAGMA journal_mode=WAL');
    $pdo->exec('PRAGMA synchronous=NORMAL');
    $pdo->exec('PRAGMA busy_timeout=10000');
    lm_schema($pdo);
    return $pdo;
}

function lm_schema(PDO $pdo): void
{
    $pdo->exec(
        'CREATE TABLE IF NOT EXISTS heartbeats (' .
        'id INTEGER PRIMARY KEY AUTOINCREMENT, received_at TEXT NOT NULL, install_id TEXT, version TEXT, event TEXT, ' .
        'model TEXT, project TEXT, bios TEXT, gpu TEXT, gpu_name TEXT, cpu TEXT, gcu INTEGER, keyboard INTEGER, ' .
        'lightbar INTEGER, elevated INTEGER, tier TEXT, port INTEGER, os TEXT, upd TEXT, errors INTEGER, ip_hash TEXT)'
    );
    $pdo->exec('CREATE INDEX IF NOT EXISTS idx_hb_time ON heartbeats(received_at)');
    $pdo->exec('CREATE INDEX IF NOT EXISTS idx_hb_install ON heartbeats(install_id)');
    $pdo->exec('CREATE INDEX IF NOT EXISTS idx_hb_version ON heartbeats(version)');
    $pdo->exec(
        'CREATE TABLE IF NOT EXISTS logs (' .
        'id INTEGER PRIMARY KEY AUTOINCREMENT, received_at TEXT NOT NULL, install_id TEXT, version TEXT, batch TEXT UNIQUE, ' .
        'bytes INTEGER, sha256 TEXT, body TEXT, body_blob BLOB, compressed INTEGER DEFAULT 0, stored_bytes INTEGER DEFAULT 0, crashed INTEGER DEFAULT 0, ip_hash TEXT)'
    );
    $pdo->exec('CREATE INDEX IF NOT EXISTS idx_log_time ON logs(received_at)');
    $pdo->exec('CREATE TABLE IF NOT EXISTS log_quota (day TEXT NOT NULL, install_id TEXT NOT NULL, count INTEGER NOT NULL, PRIMARY KEY(day, install_id))');
    foreach ([
        'ALTER TABLE logs ADD COLUMN body_blob BLOB',
        'ALTER TABLE logs ADD COLUMN compressed INTEGER DEFAULT 0',
        'ALTER TABLE logs ADD COLUMN stored_bytes INTEGER DEFAULT 0',
        'ALTER TABLE logs ADD COLUMN crashed INTEGER DEFAULT 0',
    ] as $migration) {
        try {
            $pdo->exec($migration);
        } catch (Throwable $e) {
            // column already exists
        }
    }
    $pdo->exec(
        'CREATE TABLE IF NOT EXISTS feedback (' .
        'id INTEGER PRIMARY KEY AUTOINCREMENT, ticket TEXT UNIQUE, received_at TEXT NOT NULL, version TEXT, model TEXT, ' .
        'contact TEXT, message TEXT, include_logs INTEGER, log_body TEXT, ip_hash TEXT, status TEXT DEFAULT "new")'
    );
    $pdo->exec('CREATE INDEX IF NOT EXISTS idx_fb_time ON feedback(received_at)');
    $pdo->exec(
        'CREATE TABLE IF NOT EXISTS diagnostics (' .
        'id INTEGER PRIMARY KEY AUTOINCREMENT, ticket TEXT UNIQUE, received_at TEXT NOT NULL, version TEXT, model TEXT, ' .
        'note TEXT, filename TEXT, size INTEGER, sha256 TEXT, ip_hash TEXT, status TEXT DEFAULT "new")'
    );
    $pdo->exec('CREATE INDEX IF NOT EXISTS idx_diag_time ON diagnostics(received_at)');
    $pdo->exec(
        'CREATE TABLE IF NOT EXISTS icc_profiles (' .
        'id TEXT PRIMARY KEY, sha256 TEXT NOT NULL, filename TEXT, name TEXT, pnp TEXT, friendly TEXT, serial TEXT, mac TEXT, ' .
        'auto_match INTEGER DEFAULT 0, size INTEGER, created_at TEXT NOT NULL, status TEXT DEFAULT "approved")'
    );
    $pdo->exec('CREATE INDEX IF NOT EXISTS idx_icc_sha ON icc_profiles(sha256)');
    $pdo->exec(
        'CREATE TABLE IF NOT EXISTS shared_profiles (' .
        'id TEXT PRIMARY KEY, created_at TEXT NOT NULL, name TEXT, model TEXT, kind TEXT, schema_version INTEGER, ' .
        'payload TEXT, sha256 TEXT, status TEXT DEFAULT "pending", downloads INTEGER DEFAULT 0)'
    );
    $pdo->exec('CREATE INDEX IF NOT EXISTS idx_profile_status ON shared_profiles(status)');
    $pdo->exec(
        'CREATE TABLE IF NOT EXISTS crash_dumps (' .
        'sha256 TEXT PRIMARY KEY, received_at TEXT NOT NULL, install_id TEXT, version TEXT, ' .
        'filename TEXT, size INTEGER, path TEXT, report TEXT, ip_hash TEXT)'
    );
    $pdo->exec('CREATE INDEX IF NOT EXISTS idx_crash_dumps_received ON crash_dumps(received_at)');
    $pdo->exec('CREATE TABLE IF NOT EXISTS rate_limits (key TEXT PRIMARY KEY, window_start INTEGER, count INTEGER)');
}

function lm_rate_limit(string $bucket, int $limit, int $windowSeconds): void
{
    $pdo = lm_db();
    $key = $bucket . ':' . lm_ip_hash();
    $now = time();
    $oldest = $now - $windowSeconds;
    // One atomic upsert instead of BEGIN/SELECT/UPDATE: concurrent requests no longer
    // deadlock each other while holding a deferred transaction.
    $stmt = $pdo->prepare(
        'INSERT INTO rate_limits(key, window_start, count) VALUES(?,?,1) ' .
        'ON CONFLICT(key) DO UPDATE SET ' .
        'count = CASE WHEN rate_limits.window_start <= ? THEN 1 ELSE rate_limits.count + 1 END, ' .
        'window_start = CASE WHEN rate_limits.window_start <= ? THEN ? ELSE rate_limits.window_start END ' .
        'RETURNING count'
    );
    $stmt->execute([$key, $now, $oldest, $oldest, $now]);
    $count = (int)$stmt->fetchColumn();
    if ($count > $limit) {
        lm_error(429, 'rate limited');
    }
}

function lm_log_quota(string $installId, int $limitPerDay): bool
{
    $pdo = lm_db();
    $day = gmdate('Y-m-d');
    $stmt = $pdo->prepare(
        'INSERT INTO log_quota(day, install_id, count) VALUES(?,?,1) ' .
        'ON CONFLICT(day, install_id) DO UPDATE SET count = log_quota.count + 1 ' .
        'RETURNING count'
    );
    $stmt->execute([$day, $installId]);
    return ((int)$stmt->fetchColumn()) <= $limitPerDay;
}

function lm_now(): string
{
    return gmdate('Y-m-d\TH:i:s\Z');
}

function lm_version_parts(string $value): array
{
    $value = strtolower(trim($value));
    $value = preg_replace('/^v/', '', $value) ?? $value;
    $value = preg_replace('/^beta/', '', $value) ?? $value;
    preg_match_all('/\d+/', $value, $m);
    return array_map('intval', $m[0]);
}

function lm_version_cmp(string $a, string $b): int
{
    $pa = lm_version_parts($a);
    $pb = lm_version_parts($b);
    $n = max(count($pa), count($pb));
    for ($i = 0; $i < $n; $i++) {
        $x = $pa[$i] ?? 0;
        $y = $pb[$i] ?? 0;
        if ($x !== $y) {
            return $x <=> $y;
        }
    }
    return strcmp($a, $b) <=> 0;
}
