<?php
declare(strict_types=1);
require '/var/www/usage/api/lib.php';

function h(?string $v): string
{
    return htmlspecialchars((string)$v, ENT_QUOTES | ENT_SUBSTITUTE, 'UTF-8');
}

$pdo = lm_db();
$rows = $pdo->query(
    'SELECT sha256, received_at, install_id, version, filename, size, report ' .
    'FROM crash_dumps ORDER BY received_at DESC LIMIT 200'
)->fetchAll();
$total = 0;
foreach ($rows as $row) {
    $total += (int)$row['size'];
}
?>
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<title>崩溃转储 · L-Mechrevo 后台</title>
<style>
body{font:14px/1.6 system-ui,"Segoe UI","Microsoft YaHei",sans-serif;background:#0b1220;color:#e4ecf7;margin:0;padding:24px}
h1{font-size:20px;margin:0 0 6px}p{color:#8fa3bf}a{color:#5ce1ff}
table{width:100%;border-collapse:collapse;background:#111a2b;border:1px solid #24344f;border-radius:10px;overflow:hidden;margin-top:14px}
th,td{padding:7px 9px;border-bottom:1px solid #24344f;text-align:left;font-size:12px;vertical-align:top}
th{background:#16223a;color:#8fa3bf;font-weight:500}code{color:#9bd8ff}.muted{color:#6f829e}
button,input[type=submit]{padding:5px 9px;border:1px solid #24344f;border-radius:7px;background:#16223a;color:#e4ecf7;cursor:pointer}
</style>
</head>
<body>
<h1>崩溃转储</h1>
<p>共 <?= count($rows) ?> 个转储，合计 <?= number_format($total / 1048576, 1) ?> MiB。保留 90 天。</p>
<p>符号化：在 Windows 上运行 <code>powershell -File tools\release\symbolize-dump.ps1 -Dump &lt;下载的 .dmp&gt;</code>，
需要与转储版本一致的 PDB。服务器只保存原始转储，不自动解析 Windows 转储。</p>
<p><a href="index.php">← 返回后台</a></p>
<table>
<tr><th>时间</th><th>版本</th><th>安装 ID</th><th>文件</th><th>大小</th><th>SHA-256</th><th>分析</th><th>操作</th></tr>
<?php foreach ($rows as $row): ?>
<tr>
  <td><?= h($row['received_at']) ?></td>
  <td><?= h($row['version']) ?></td>
  <td><code><?= h(substr((string)$row['install_id'], 0, 12)) ?></code></td>
  <td><?= h($row['filename']) ?></td>
  <td><?= h(number_format(((int)$row['size']) / 1048576, 1)) ?> MiB</td>
  <td><code><?= h(substr($row['sha256'], 0, 16)) ?></code></td>
  <td><?= $row['report'] ? '<a href="crash-report.php?sha=' . h($row['sha256']) . '">查看</a>' : '<span class="muted">未生成</span>' ?></td>
  <td>
    <a href="crash-dump.php?sha=<?= h($row['sha256']) ?>">下载</a>
    <form action="crash-dump-delete.php" method="post" style="display:inline" onsubmit="return confirm('删除这个转储？')">
      <input type="hidden" name="sha" value="<?= h($row['sha256']) ?>">
      <input type="submit" value="删除">
    </form>
  </td>
</tr>
<?php endforeach; ?>
</table>
</body></html>
