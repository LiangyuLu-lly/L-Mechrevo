<?php
declare(strict_types=1);
require '/var/www/usage/api/lib.php';

function h(?string $v): string
{
    return htmlspecialchars((string)$v, ENT_QUOTES | ENT_SUBSTITUTE, 'UTF-8');
}

$pdo = lm_db();
$rows = $pdo->query(
    'SELECT id, created_at, name, model, kind, schema_version, sha256, status, downloads ' .
    'FROM shared_profiles ORDER BY status = "pending" DESC, created_at DESC'
)->fetchAll();
?>
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<title>社区配置审核 · L-Mechrevo 后台</title>
<style>
body{font:14px/1.6 system-ui,"Segoe UI","Microsoft YaHei",sans-serif;background:#0b1220;color:#e4ecf7;margin:0;padding:24px}
h1{font-size:20px;margin:0 0 6px}p{color:#8fa3bf}a{color:#5ce1ff}
table{width:100%;border-collapse:collapse;background:#111a2b;border:1px solid #24344f;border-radius:10px;overflow:hidden;margin-top:14px}
th,td{padding:7px 9px;border-bottom:1px solid #24344f;text-align:left;font-size:12px;vertical-align:top}
th{background:#16223a;color:#8fa3bf;font-weight:500}code{color:#9bd8ff}.muted{color:#6f829e}
button,input[type=submit]{padding:5px 9px;border:1px solid #24344f;border-radius:7px;background:#16223a;color:#e4ecf7;cursor:pointer}
.tag{display:inline-block;padding:1px 7px;border:1px solid #24344f;border-radius:999px;font-size:11px}
.pending{color:#ffb547}.approved{color:#35c46b}
</style>
</head>
<body>
<h1>社区配置审核</h1>
<p>只接受 <code>fan-curve</code>（16 点 CPU/GPU 曲线，255/255 表示禁用点）。审核通过后才会出现在公开页和 API。</p>
<p><a href="index.php">← 返回后台</a> · <a href="https://l-mechrevo.cn/profiles/" target="_blank" rel="noopener">公开配置页</a></p>
<table>
<tr><th>状态</th><th>名称</th><th>机型</th><th>类型</th><th>创建</th><th>下载</th><th>操作</th></tr>
<?php foreach ($rows as $row): ?>
<tr>
  <td><span class="tag <?= h($row['status']) ?>"><?= h($row['status']) ?></span></td>
  <td><?= h($row['name']) ?><br><code><?= h($row['sha256']) ?></code></td>
  <td><?= h($row['model']) ?></td>
  <td><?= h($row['kind']) ?></td>
  <td><?= h($row['created_at']) ?></td>
  <td><?= h((string)$row['downloads']) ?></td>
  <td>
    <a href="profiles-view.php?id=<?= h(urlencode($row['id'])) ?>" target="_blank" rel="noopener">查看</a>
    <?php if ($row['status'] === 'pending'): ?>
    <form action="profiles-approve.php" method="post" style="display:inline">
      <input type="hidden" name="id" value="<?= h($row['id']) ?>">
      <input type="hidden" name="action" value="approve">
      <input type="submit" value="通过">
    </form>
    <?php endif; ?>
    <form action="profiles-approve.php" method="post" style="display:inline">
      <input type="hidden" name="id" value="<?= h($row['id']) ?>">
      <input type="hidden" name="action" value="delete">
      <input type="submit" value="删除" onclick="return confirm('删除这个配置？')">
    </form>
  </td>
</tr>
<?php endforeach; ?>
</table>
</body></html>
