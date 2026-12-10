<?php
declare(strict_types=1);
require __DIR__ . '/lib.php';

lm_cors();
lm_method('GET');

$file = __DIR__ . '/data/model-registry-signed.json';
if (!is_file($file)) {
    lm_error(404, 'not found');
}
$body = file_get_contents($file);
if ($body === false) {
    lm_error(500, 'read failed');
}
$etag = '"' . hash('sha256', $body) . '"';
header('ETag: ' . $etag);
header('Cache-Control: public, max-age=300');
if (trim((string)($_SERVER['HTTP_IF_NONE_MATCH'] ?? '')) === $etag) {
    http_response_code(304);
    exit;
}
header('Content-Type: application/json; charset=utf-8');
echo $body;
