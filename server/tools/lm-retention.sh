#!/bin/bash
set -euo pipefail
DB=/var/lib/lm/lm.sqlite
sqlite3 "$DB" "UPDATE logs SET crashed = 1 WHERE crashed = 0 AND body IS NOT NULL AND body LIKE '%--- crash ---%';"
sqlite3 "$DB" "DELETE FROM logs WHERE received_at < datetime('now','-7 days') AND crashed = 0;"
sqlite3 "$DB" "DELETE FROM logs WHERE received_at < datetime('now','-30 days') AND crashed = 1;"
sqlite3 "$DB" "DELETE FROM heartbeats WHERE received_at < datetime('now','-30 days');"
sqlite3 "$DB" "DELETE FROM rate_limits WHERE window_start < strftime('%s','now') - 86400;"
sqlite3 "$DB" "DELETE FROM log_quota WHERE day < date('now','-2 days');"
sqlite3 "$DB" "DELETE FROM feedback WHERE received_at < datetime('now','-90 days');"
for t in $(sqlite3 "$DB" "SELECT ticket FROM diagnostics WHERE received_at < datetime('now','-30 days');"); do
    rm -f "/var/lib/lm/uploads/$t.zip"
done
sqlite3 "$DB" "DELETE FROM diagnostics WHERE received_at < datetime('now','-30 days');"
for sha in $(sqlite3 "$DB" "SELECT sha256 FROM crash_dumps WHERE received_at < datetime('now','-90 days');"); do
    rm -f /var/lib/lm/crashdumps/*/"$sha".dmp
done
sqlite3 "$DB" "DELETE FROM crash_dumps WHERE received_at < datetime('now','-90 days');"
SIZE=$(stat -c%s "$DB")
if [ "$SIZE" -gt 2147483648 ]; then
  sqlite3 "$DB" "DELETE FROM logs WHERE id IN (SELECT id FROM logs ORDER BY id ASC LIMIT (SELECT COUNT(*)/2 FROM logs));"
fi
sqlite3 "$DB" "PRAGMA wal_checkpoint(TRUNCATE);"
echo "$(date -u +%FT%TZ) retention ok size=$(stat -c%s "$DB")"
