<?php
declare(strict_types=1);
require '/var/www/usage/api/lib.php';

function h(?string $v): string
{
    return htmlspecialchars((string)$v, ENT_QUOTES | ENT_SUBSTITUTE, 'UTF-8');
}

$pdo = lm_db();
$hb24 = $pdo->query("SELECT COUNT(*) AS c, COUNT(DISTINCT install_id) AS u FROM heartbeats WHERE received_at >= datetime('now','-1 day')")->fetch();
$hbAll = $pdo->query('SELECT COUNT(*) AS c, COUNT(DISTINCT install_id) AS u FROM heartbeats')->fetch();
$versions = $pdo->query("SELECT version, COUNT(*) AS c FROM heartbeats WHERE received_at >= datetime('now','-7 days') GROUP BY version ORDER BY c DESC LIMIT 12")->fetchAll();
$models = $pdo->query("SELECT model, COUNT(*) AS c FROM heartbeats WHERE received_at >= datetime('now','-7 days') AND model != '' GROUP BY model ORDER BY c DESC LIMIT 12")->fetchAll();
$gcu = $pdo->query("SELECT gcu, COUNT(*) AS c FROM heartbeats WHERE received_at >= datetime('now','-7 days') GROUP BY gcu")->fetchAll();
$logs = $pdo->query('SELECT COUNT(*) AS c, COALESCE(SUM(bytes),0) AS b FROM logs')->fetch();
$crashes = $pdo->query('SELECT COUNT(*) AS c FROM logs WHERE crashed = 1')->fetch();
$recentCrash = $pdo->query('SELECT received_at, install_id, version, batch, bytes FROM logs WHERE crashed = 1 ORDER BY id DESC LIMIT 20')->fetchAll();
$fb = $pdo->query('SELECT COUNT(*) AS c FROM feedback')->fetch();
$diag = $pdo->query('SELECT COUNT(*) AS c FROM diagnostics')->fetch();
$dumps = $pdo->query('SELECT COUNT(*) AS c FROM crash_dumps')->fetch();
$recentFb = $pdo->query('SELECT ticket, received_at, version, model, contact, substr(message,1,120) AS m, status FROM feedback ORDER BY id DESC LIMIT 20')->fetchAll();
$recentDiag = $pdo->query('SELECT ticket, received_at, version, model, note, size, sha256, status FROM diagnostics ORDER BY id DESC LIMIT 20')->fetchAll();
$health = [
    'heartbeats_24h' => (int)($hb24['c'] ?? 0),
    'installs_24h' => (int)($hb24['u'] ?? 0),
    'heartbeats_all' => (int)($hbAll['c'] ?? 0),
    'installs_all' => (int)($hbAll['u'] ?? 0),
    'logs' => (int)($logs['c'] ?? 0),
    'log_bytes' => (int)($logs['b'] ?? 0),
    'crashes' => (int)($crashes['c'] ?? 0),
    'feedback' => (int)($fb['c'] ?? 0),
    'diagnostics' => (int)($diag['c'] ?? 0),
    'crash_dumps' => (int)($dumps['c'] ?? 0),
];
?>
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>L-Mechrevo 后台</title>
<style>
body{font:14px/1.5 system-ui,Segoe UI,Microsoft YaHei,sans-serif;background:#0b1220;color:#e4ecf7;margin:0;padding:24px}
h1,h2{font-weight:600} h1{font-size:20px} h2{font-size:16px;margin-top:28px}
.cards{display:grid;grid-template-columns:repeat(auto-fit,minmax(140px,1fr));gap:12px}
.card{background:#111a2b;border:1px solid #24344f;border-radius:10px;padding:14px}
.card b{display:block;font-size:22px;color:#5ce1ff}
table{width:100%;border-collapse:collapse;background:#111a2b;border:1px solid #24344f;border-radius:10px;overflow:hidden}
th,td{padding:8px 10px;border-bottom:1px solid #24344f;text-align:left;vertical-align:top}
th{background:#16223a;color:#8fa3bf;font-weight:500}
code{color:#9bd8ff}
.muted{color:#8fa3bf}
</style>
</head>
<body>
<h1>L-Mechrevo 后台</h1>
<p class="muted">生成时间 <?= h(gmdate('Y-m-d H:i:s')) ?> UTC · 数据库 <?= h(LM_DB_PATH) ?> · <a href="icc.php">ICC 校色库</a> · <a href="profiles.php">社区配置审核</a> · <a href="crash-dumps.php">崩溃转储</a></p>

<div class="cards">
  <div class="card">24h 心跳<b><?= h((string)$health['heartbeats_24h']) ?></b></div>
  <div class="card">24h 安装<b><?= h((string)$health['installs_24h']) ?></b></div>
  <div class="card">累计心跳<b><?= h((string)$health['heartbeats_all']) ?></b></div>
  <div class="card">累计安装<b><?= h((string)$health['installs_all']) ?></b></div>
  <div class="card">日志批次数<b><?= h((string)$health['logs']) ?></b></div>
  <div class="card">日志字节<b><?= h(number_format($health['log_bytes'])) ?></b></div>
  <div class="card">崩溃日志<b><?= h((string)$health['crashes']) ?></b></div>
  <div class="card">反馈<b><?= h((string)$health['feedback']) ?></b></div>
  <div class="card">诊断包<b><?= h((string)$health['diagnostics']) ?></b></div>
  <div class="card">崩溃转储<b><?= h((string)$health['crash_dumps']) ?></b></div>
</div>

<h2>近 7 天版本分布</h2>
<table><tr><th>版本</th><th>心跳</th></tr>
<?php foreach ($versions as $row): ?><tr><td><code><?= h($row['version']) ?></code></td><td><?= h((string)$row['c']) ?></td></tr><?php endforeach; ?>
</table>

<h2>近 7 天机型分布</h2>
<table><tr><th>机型</th><th>心跳</th></tr>
<?php foreach ($models as $row): ?><tr><td><?= h($row['model']) ?></td><td><?= h((string)$row['c']) ?></td></tr><?php endforeach; ?>
</table>

<h2>近 7 天 GCU 分布</h2>
<table><tr><th>GCU</th><th>心跳</th></tr>
<?php foreach ($gcu as $row): ?><tr><td><?= h((string)$row['gcu']) ?></td><td><?= h((string)$row['c']) ?></td></tr><?php endforeach; ?>
</table>

<h2>最近崩溃日志</h2>
<table><tr><th>时间</th><th>安装 ID</th><th>版本</th><th>批次</th><th>字节</th></tr>
<?php foreach ($recentCrash as $row): ?><tr><td><?= h($row['received_at']) ?></td><td><code><?= h($row['install_id']) ?></code></td><td><?= h($row['version']) ?></td><td><code><?= h($row['batch']) ?></code></td><td><?= h((string)$row['bytes']) ?></td></tr><?php endforeach; ?>
</table>

<h2>最近反馈</h2>
<table><tr><th>时间</th><th>编号</th><th>版本</th><th>机型</th><th>内容</th><th>状态</th></tr>
<?php foreach ($recentFb as $row): ?><tr><td><?= h($row['received_at']) ?></td><td><code><?= h($row['ticket']) ?></code></td><td><?= h($row['version']) ?></td><td><?= h($row['model']) ?></td><td><?= h($row['m']) ?></td><td><?= h($row['status']) ?></td></tr><?php endforeach; ?>
</table>

<h2>最近诊断包</h2>
<table><tr><th>时间</th><th>编号</th><th>版本</th><th>机型</th><th>说明</th><th>大小</th><th>状态</th><th>下载</th></tr>
<?php foreach ($recentDiag as $row): ?><tr><td><?= h($row['received_at']) ?></td><td><code><?= h($row['ticket']) ?></code></td><td><?= h($row['version']) ?></td><td><?= h($row['model']) ?></td><td><?= h($row['note']) ?></td><td><?= h((string)$row['size']) ?></td><td><?= h($row['status']) ?></td><td><a href="download.php?ticket=<?= h(urlencode($row['ticket'])) ?>">下载</a></td></tr><?php endforeach; ?>
</table>
</body>
</html>
