# L-Mechrevo server

This directory is the public, reproducible server code for `l-mechrevo.cn` and
`stats.l-mechrevo.cn`. It contains no credentials, private keys or user data.

## Stack

- Ubuntu 22.04, Nginx 1.18, PHP 8.1-FPM, SQLite (WAL).
- Static site: `/var/www/site`.
- API + downloads: `/var/www/usage`.
- Database: `/var/lib/lm/lm.sqlite`.
- Diagnostic uploads: `/var/lib/lm/uploads` (outside the web root).
- Crash dumps: `/var/lib/lm/crashdumps` (outside the web root, 90 days).
- Backups: `/var/backups/lm` (daily, 14 days).

## Public endpoints

| Endpoint | Method | Purpose |
|---|---|---|
| `/api/update_check.php?version=&channel=` | GET | Signed release manifest + update availability |
| `/api/health.php` | GET | Service/database/disk health |
| `/api/heartbeat.php` | POST | Anonymous usage heartbeat |
| `/api/log.php` | POST | Error/log batch with receipt (`batch`/`bytes`/`sha256`) |
| `/api/feedback.php` | POST | Feedback ticket |
| `/api/diagnostic.php` | POST | Diagnostic zip upload (max 50 MB) |
| `/api/crash-dump.php` | POST | Opt-in minidump upload (max 128 MB, SHA-256 dedupe) |
| `/api/model-registry.php` | GET | Raw model/channel declaration table |
| `/api/model-registry-signed.php` | GET | Signed registry envelope (client cache) |
| `/api/icc-manifest.php` | GET | Raw ICC profile manifest |
| `/api/icc-signed.php` | GET | Signed ICC manifest envelope (client) |
| `/api/icc.php?download=<sha>` | GET | ICC profile download |
| `/api/profiles.php` | GET/POST | Approved community fan-curve profiles / submit |
| `/download/<file>` | GET | Setup downloads, Range supported |
| `/source/<file>` | GET | Release source archive and signing public key |
| `/compat/` | GET | Human-readable model compatibility table |
| `/status/` | GET | Public service status |
| `/admin/` | GET | Private dashboard (Nginx basic auth) |

## Release flow

Use `tools/release/publish-release.py` from the repository root. The private
ECDSA key stays at `%USERPROFILE%\.ssh\lm_release_ecdsa_private.pem`; the public
key is `tools/release/lm-release-public.pem` and is also served at
`/source/lm-release-public.pem`.

```powershell
python tools\release\publish-release.py `
  --version beta23.8.8 `
  --setup dist\LM-beta23.8.8-setup.exe `
  --notes-file dist\更新说明.txt `
  --min-version 0.289.0
```

The script:

1. hashes and signs the canonical release payload;
2. uploads the setup to `/var/www/usage/download/`;
3. atomically installs the signed manifest to `/var/www/usage/api/data/releases.json`.

The client verifies `signature` with the embedded public key before trusting
`download_url`/`sha256` (`ReleaseSignatureVerifier.cs`). GitHub releases have no
this signature and remain covered by the existing SHA-256/size checks.

## Install (fresh server)

```bash
sudo apt-get update
sudo apt-get install -y php8.1-fpm php8.1-sqlite3 php8.1-zip php8.1-mbstring php8.1-curl php8.1-xml sqlite3 apache2-utils fail2ban
sudo install -d -o www-data -g www-data -m 750 /var/lib/lm /var/lib/lm/uploads /var/lib/lm/logs
sudo install -d -m 755 /var/www/usage/api /var/www/usage/api/data /var/www/usage/api/admin /var/www/usage/admin /var/www/usage/download /var/www/usage/source /var/www/site
sudo cp -a server/site/. /var/www/site/
sudo install -m 644 server/api/*.php /var/www/usage/api/
sudo install -m 644 server/api/data/*.json /var/www/usage/api/data/
sudo install -m 644 server/api/admin/*.php /var/www/usage/admin/
sudo install -m 644 server/nginx/l-mechrevo.conf /etc/nginx/sites-available/l-mechrevo.conf
sudo ln -sf /etc/nginx/sites-available/l-mechrevo.conf /etc/nginx/sites-enabled/l-mechrevo.conf
sudo nginx -t && sudo systemctl reload nginx
sudo install -m 755 server/tools/lm-retention.sh /usr/local/bin/lm-retention.sh
sudo install -m 755 server/tools/lm-backup.sh /usr/local/bin/lm-backup.sh
sudo install -m 755 server/tools/lm-healthcheck.sh /usr/local/bin/lm-healthcheck.sh
```

Create the admin basic-auth file out of band:

```bash
sudo htpasswd -bc /etc/nginx/.htpasswd-lm lmadmin
sudo chown root:www-data /etc/nginx/.htpasswd-lm
sudo chmod 640 /etc/nginx/.htpasswd-lm
```

Add cron entries:

```cron
30 3 * * * root /usr/local/bin/lm-backup.sh >> /var/log/lm-backup.log 2>&1
30 4 * * * root /usr/local/bin/lm-retention.sh >> /var/log/lm-retention.log 2>&1
*/5 * * * * root /usr/local/bin/lm-healthcheck.sh || logger -t lm-health "health check failed"
```

## Security / operations

- SSH: key-only, root login disabled, UFW 22/80/443, fail2ban.
- TLS: Let's Encrypt certificate for `l-mechrevo.cn`, `www`, `stats`.
- API rate limits are in the Nginx config; per-install log quota is in `log.php`.
- Logs are compressed (tail 16 KiB) and kept 7 days; crash-marked batches are kept
  30 days; heartbeats 30 days. The admin dashboard lists recent crash batches.
- Backups are `sqlite3 .backup` + config tarball; copy them offsite regularly.
- The database and uploads are never inside the web root.

## Client integration notes

- `UpdateChecker` already calls `/api/update_check.php`.
- `UsageTelemetry` already calls `/api/heartbeat.php` and `/api/log.php`.
- `FeedbackWindow` in `main` now exports a pack and can POST it to
  `/api/diagnostic.php`, showing the returned ticket. The published `beta23.8.7`
  binary still only exports; the button ships in the next build.
- `ModelRegistryData` prefers a verified local cache of
  `/api/model-registry-signed.php`; the embedded registry remains the fallback.
  The client refreshes in the background and uses the new table on the next
  startup. `/compat/` continues to read the raw endpoint.
- `CloudIccFetcher` first queries the signed `/api/icc-signed.php` manifest
  (6-second budget), then the vendor servers, then local ICC files. Only
  `auto_match` profiles matching the local panel PnP / friendly name / serial /
  MAC are downloaded; the public `/icc/` page lists manual profiles too. Admin
  upload is at `/admin/icc.php`; after upload run
  `tools/release/sign-icc-manifest.py` and upload `icc-signed.json`.
- Community profiles are restricted to `fan-curve` (16 CPU/GPU points,
  255/255 = disabled). Submissions enter `pending`; `/admin/profiles.php`
  approves or deletes them. `/api/profiles.php` only exposes approved entries;
  the public page is `/profiles/`. The fan-curve window lists approved entries,
  re-validates the SHA-256, previews both channels, and only loads the curve
  into the editor; applying still requires the user to press Apply.
- Crash dumps: the installer enables WER LocalDumps for `L-Mechrevo.exe` under
  `%LOCALAPPDATA%\MechrevoLite\CrashDumps` (mini dump, 5 files). The client
  uploads at most 2 pending dumps per launch only when the user enables
  "自动上传崩溃转储" (`crash_dump_upload=1`, default off). The server dedupes by
  SHA-256 and stores dumps outside the web root for 90 days; `/admin/crash-dumps.php`
  lists and deletes them. Symbolicate on Windows with
  `tools/release/symbolize-dump.ps1` (uses `dotnet-dump`, matching PDBs, and can
  upload the text report back to the admin page).
