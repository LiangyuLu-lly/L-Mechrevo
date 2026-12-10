<?php
declare(strict_types=1);
require '/var/www/usage/api/lib.php';

function h(?string $v): string
{
    return htmlspecialchars((string)$v, ENT_QUOTES | ENT_SUBSTITUTE, 'UTF-8');
}

$pdo = lm_db();
$rows = $pdo->query('SELECT id, sha256, filename, name, pnp, friendly, serial, mac, auto_match, size, created_at, status FROM icc_profiles ORDER BY created_at DESC')->fetchAll();
?>
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>ICC 校色库 · L-Mechrevo 后台</title>
<style>
body{font:14px/1.6 system-ui,"Segoe UI","Microsoft YaHei",sans-serif;background:#0b1220;color:#e4ecf7;margin:0;padding:24px}
h1{font-size:20px;margin:0 0 6px}h2{font-size:16px;margin:26px 0 10px}p{color:#8fa3bf}a{color:#5ce1ff}
form{background:#111a2b;border:1px solid #24344f;border-radius:10px;padding:14px;max-width:760px}
label{display:block;margin:8px 0 3px;color:#8fa3bf;font-size:12px}
input[type=text],input[type=file]{width:100%;padding:8px 10px;border:1px solid #24344f;border-radius:8px;background:#0d1526;color:#e4ecf7;font:inherit}
button{margin-top:12px;padding:8px 14px;border:1px solid #24344f;border-radius:8px;background:#16223a;color:#e4ecf7;cursor:pointer}
table{width:100%;border-collapse:collapse;background:#111a2b;border:1px solid #24344f;border-radius:10px;overflow:hidden;margin-top:12px}
th,td{padding:7px 9px;border-bottom:1px solid #24344f;text-align:left;font-size:12px;vertical-align:top}
th{background:#16223a;color:#8fa3bf;font-weight:500}code{color:#9bd8ff;word-break:break-all}
.muted{color:#6f829e}.tag{display:inline-block;padding:1px 7px;border:1px solid #24344f;border-radius:999px;font-size:11px}
</style>
</head>
<body>
<h1>ICC 校色库</h1>
<p>上传后先更新数据库；运行 <code>python tools/release/sign-icc-manifest.py</code> 生成签名 envelope 并上传，客户端才会自动匹配。未签名的条目只出现在公开页。</p>
<p><a href="index.php">← 返回后台</a> · <a href="https://l-mechrevo.cn/icc/" target="_blank" rel="noopener">公开 ICC 页</a></p>

<h2>上传 ICC</h2>
<form action="icc-upload.php" method="post" enctype="multipart/form-data">
  <label>ICC / ICM 文件（≤4 MB）</label>
  <input type="file" name="file" accept=".icc,.icm" required>
  <label>显示名</label>
  <input type="text" name="name" placeholder="例如 耀世16 Ultra · BOE0CBE 校色">
  <label>面板 PnP（逗号/空格分隔，精确或前缀匹配）</label>
  <input type="text" name="pnp" placeholder="BOE0CBE, BOE0CB">
  <label>友好名关键字（包含匹配）</label>
  <input type="text" name="friendly" placeholder="BOE 0x0CBE">
  <label>面板序列号（精确或前缀）</label>
  <input type="text" name="serial">
  <label>MAC（精确或前缀，自动去 :/-）</label>
  <input type="text" name="mac">
  <label><input type="checkbox" name="auto_match" value="1"> 允许客户端自动匹配（只对确认过的面板勾选）</label>
  <button type="submit">上传并入库</button>
</form>

<h2>已入库</h2>
<table>
<tr><th>名称</th><th>Pnp</th><th>友好名</th><th>自动</th><th>SHA-256</th><th>大小</th><th>操作</th></tr>
<?php foreach ($rows as $row): ?>
<tr>
  <td><?= h($row['name']) ?><br><span class="muted"><?= h($row['filename']) ?></span></td>
  <td><?= h((string)$row['pnp']) ?></td>
  <td><?= h((string)$row['friendly']) ?></td>
  <td><span class="tag"><?= ((int)$row['auto_match'] === 1) ? '是' : '否' ?></span></td>
  <td><code><?= h($row['sha256']) ?></code></td>
  <td><?= h((string)$row['size']) ?></td>
  <td>
    <a href="/api/icc.php?download=<?= h(urlencode($row['sha256'])) ?>">下载</a>
    <form action="icc-delete.php" method="post" style="display:inline;padding:0;border:0;background:none">
      <input type="hidden" name="id" value="<?= h($row['id']) ?>">
      <button type="submit" onclick="return confirm('删除这个 ICC 条目？')">删除</button>
    </form>
  </td>
</tr>
<?php endforeach; ?>
</table>
</body>
</html>
