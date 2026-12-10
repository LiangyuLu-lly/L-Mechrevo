<?php
declare(strict_types=1);
require __DIR__ . '/lib.php';

lm_cors();
lm_method('GET');

$pdo = lm_db();
$rows = $pdo->query(
    'SELECT id, sha256, filename, name, pnp, friendly, serial, mac, auto_match, size, created_at ' .
    'FROM icc_profiles WHERE status = "approved" ORDER BY created_at, id'
)->fetchAll();

$profiles = [];
foreach ($rows as $row) {
    $profiles[] = [
        'id' => $row['id'],
        'name' => $row['name'] !== '' ? $row['name'] : $row['filename'],
        'pnp' => json_decode((string)$row['pnp'], true) ?: [],
        'friendly' => json_decode((string)$row['friendly'], true) ?: [],
        'serial' => json_decode((string)$row['serial'], true) ?: [],
        'mac' => json_decode((string)$row['mac'], true) ?: [],
        'auto_match' => (bool)$row['auto_match'],
        'download_url' => 'https://stats.l-mechrevo.cn/api/icc.php?download=' . $row['sha256'],
        'filename' => $row['filename'],
        'size' => (int)$row['size'],
        'sha256' => $row['sha256'],
    ];
}

$manifest = ['schema' => 1, 'generated' => gmdate('c'), 'profiles' => $profiles];
$body = json_encode($manifest, JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES | JSON_INVALID_UTF8_SUBSTITUTE);
$etag = '"' . hash('sha256', $body) . '"';
header('Content-Type: application/json; charset=utf-8');
header('Cache-Control: no-cache');
header('ETag: ' . $etag);
if (trim((string)($_SERVER['HTTP_IF_NONE_MATCH'] ?? '')) === $etag) {
    http_response_code(304);
    exit;
}
echo $body;
