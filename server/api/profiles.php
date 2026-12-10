<?php
declare(strict_types=1);
require __DIR__ . '/lib.php';

lm_cors();

if (($_SERVER['REQUEST_METHOD'] ?? 'GET') === 'GET') {
    $id = trim((string)($_GET['id'] ?? ''));
    if ($id !== '') {
        if (!preg_match('/^[a-f0-9]{16}$/', $id)) {
            lm_error(400, 'bad id');
        }
        $pdo = lm_db();
        $stmt = $pdo->prepare('SELECT payload FROM shared_profiles WHERE id = ? AND status = "approved"');
        $stmt->execute([$id]);
        $row = $stmt->fetch();
        if (!$row) {
            lm_error(404, 'not found');
        }
        $pdo->prepare('UPDATE shared_profiles SET downloads = downloads + 1 WHERE id = ?')->execute([$id]);
        header('Content-Type: application/json; charset=utf-8');
        header('Content-Disposition: attachment; filename="LM-profile-' . $id . '.json"');
        header('Cache-Control: public, max-age=60');
        echo $row['payload'];
        exit;
    }

    $pdo = lm_db();
    $rows = $pdo->query(
        'SELECT id, name, model, kind, schema_version, sha256, created_at, downloads ' .
        'FROM shared_profiles WHERE status = "approved" ORDER BY created_at DESC, id'
    )->fetchAll();
    $profiles = [];
    foreach ($rows as $row) {
        $profiles[] = [
            'id' => $row['id'],
            'name' => $row['name'],
            'model' => $row['model'],
            'kind' => $row['kind'],
            'schema_version' => (int)$row['schema_version'],
            'sha256' => $row['sha256'],
            'created_at' => $row['created_at'],
            'downloads' => (int)$row['downloads'],
            'download_url' => 'https://stats.l-mechrevo.cn/api/profiles.php?id=' . $row['id'],
        ];
    }
    lm_ok(['profiles' => $profiles]);
}

lm_method('POST');
lm_rate_limit('profile-submit', 3, 3600);
$data = lm_json_body(65536);

$schema = isset($data['schema']) ? (int)$data['schema'] : 0;
if ($schema !== 1) {
    lm_error(400, 'schema must be 1');
}
$kind = (string)($data['kind'] ?? '');
if ($kind !== 'fan-curve') {
    lm_error(400, 'kind must be fan-curve');
}
$name = trim((string)($data['name'] ?? ''));
if ($name === '' || mb_strlen($name) > 80) {
    lm_error(400, 'name required (<=80)');
}
$model = trim((string)($data['model'] ?? ''));
$model = mb_substr($model, 0, 80);

foreach (['cpu', 'gpu'] as $curveName) {
    if (!isset($data[$curveName]) || !is_array($data[$curveName]) || count($data[$curveName]) !== 16) {
        lm_error(400, $curveName . ' must have 16 points');
    }
    $lastTemp = -1;
    foreach ($data[$curveName] as $point) {
        if (!is_array($point) || !isset($point['temp'], $point['duty'])) {
            lm_error(400, $curveName . ' point must contain temp/duty');
        }
        $temp = (int)$point['temp'];
        $duty = (int)$point['duty'];
        $disabled = ($temp === 255 && $duty === 255);
        if (!$disabled && ($temp < 0 || $temp > 120 || $duty < 0 || $duty > 100)) {
            lm_error(400, $curveName . ' point out of range');
        }
        if (($temp === 255) !== ($duty === 255)) {
            lm_error(400, $curveName . ' disabled point must be 255/255');
        }
        if ($temp < $lastTemp) {
            lm_error(400, $curveName . ' temperatures must be non-decreasing');
        }
        $lastTemp = $temp;
    }
}

$payload = json_encode($data, JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES);
if ($payload === false) {
    lm_error(400, 'invalid payload');
}
$id = bin2hex(random_bytes(8));
$pdo = lm_db();
$stmt = $pdo->prepare(
    'INSERT INTO shared_profiles(id, created_at, name, model, kind, schema_version, payload, sha256, status) ' .
    'VALUES(?,?,?,?,?,?,?,?, "pending")'
);
$stmt->execute([$id, lm_now(), mb_substr($name, 0, 80), $model, $kind, $schema, $payload, strtoupper(hash('sha256', $payload))]);
lm_ok(['id' => $id, 'status' => 'pending', 'note' => '等待维护者审核后公开']);
