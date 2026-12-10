#!/bin/bash
set -euo pipefail
umask 077
DIR=/var/backups/lm
mkdir -p "$DIR"
STAMP=$(date -u +%Y%m%d-%H%M%S)
sqlite3 /var/lib/lm/lm.sqlite ".backup '$DIR/lm-$STAMP.sqlite'"
tar czf "$DIR/config-$STAMP.tar.gz" \
    /etc/nginx/sites-available/l-mechrevo.conf \
    /etc/nginx/.htpasswd-lm \
    /etc/php/8.1/fpm/conf.d/99-lm.ini \
    /var/www/usage/api
find "$DIR" -type f -mtime +14 -delete
echo "$(date -u +%FT%TZ) backup ok: $(ls -1 "$DIR" | tail -2 | tr '\n' ' ')"
