<?php
declare(strict_types=1);
require __DIR__ . '/lib.php';

lm_cors();
lm_method('GET');

$current = trim((string)($_GET['version'] ?? ''));
$channel = strtolower(trim((string)($_GET['channel'] ?? 'beta')));
if (!in_array($channel, ['beta', 'stable'], true)) {
    $channel = 'beta';
}

$file = __DIR__ . '/data/releases.json';
$raw = is_file($file) ? file_get_contents($file) : false;
$data = $raw === false ? null : json_decode($raw, true);
if (!is_array($data) || !isset($data['channels']) || !is_array($data['channels'])) {
    lm_error(503, 'release data unavailable');
}

$channels = $data['channels'];
$fallback = false;
$release = $channels[$channel] ?? null;
if (!is_array($release) || empty($release['latest'])) {
    if ($channel !== 'beta' && isset($channels['beta']) && is_array($channels['beta'])) {
        $release = $channels['beta'];
        $fallback = true;
    } else {
        lm_error(503, 'release channel unavailable');
    }
}

$latest = trim((string)($release['latest'] ?? ''));
$rollout = isset($release['rollout']) ? max(0, min(100, (int)$release['rollout'])) : 100;
$bucket = ((int)sprintf('%u', crc32(lm_ip_hash()))) % 100;
$rolloutEligible = $bucket < $rollout;
$minVersion = trim((string)($release['min_version'] ?? ''));
$belowMin = $current !== '' && $minVersion !== '' && lm_version_cmp($current, $minVersion) < 0;
$newer = $current !== '' && $latest !== '' && lm_version_cmp($latest, $current) > 0;
$available = $newer && $rolloutEligible;

lm_ok([
    'current_version' => $current,
    'latest_version' => $latest,
    'channel' => $channel,
    'channel_fallback' => $fallback,
    'update_available' => $available,
    'release_date' => $release['release_date'] ?? null,
    'notes' => (string)($release['notes'] ?? ''),
    'filename' => $release['filename'] ?? null,
    'size' => isset($release['size']) ? (int)$release['size'] : null,
    'sha256' => $release['sha256'] ?? null,
    'download_url' => $release['download_url'] ?? null,
    'download_page' => $release['download_page'] ?? 'https://l-mechrevo.cn',
    'min_version' => $minVersion !== '' ? $minVersion : null,
    'rollout' => $rollout,
    'rollout_eligible' => $rolloutEligible,
    'force' => !empty($release['force']) || $belowMin,
    'signed_force' => !empty($release['force']),
    'signature_alg' => $release['signature_alg'] ?? null,
    'public_key_id' => $release['public_key_id'] ?? null,
    'signature' => $release['signature'] ?? null,
]);
