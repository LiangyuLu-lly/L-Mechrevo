#!/bin/bash
set -euo pipefail
curl -fsS --max-time 10 https://stats.l-mechrevo.cn/api/health.php >/dev/null
curl -fsS --max-time 10 https://l-mechrevo.cn/ >/dev/null
