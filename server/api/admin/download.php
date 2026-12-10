<?php
declare(strict_types=1);
require '/var/www/usage/api/lib.php';

$ticket = (string)($_GET['ticket'] ?? '');
if (!preg_match('/^LM-\d{8}-[A-F0-9]{6}$/', $ticket)) {
    http_response_code(400);
    exit('bad ticket');
}
$file = LM_UPLOAD_DIR . '/' . $ticket . '.zip';
if (!is_file($file)) {
    http_response_code(404);
    exit('not found');
}
header('Content-Type: application/zip');
header('Content-Disposition: attachment; filename="' . $ticket . '.zip"');
header('Content-Length: ' . (string)filesize($file));
header('X-Content-Type-Options: nosniff');
readfile($file);
