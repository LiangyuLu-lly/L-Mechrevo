# Release publishing

`publish-release.py` builds a signed release manifest and uploads the setup file
plus the manifest to `stats.l-mechrevo.cn`. The ECDSA private key stays on the
maintainer machine; only the public key (`lm-release-public.pem`) is published.

## One-time setup

- Private key: `%USERPROFILE%\.ssh\lm_release_ecdsa_private.pem`
- SSH key for `lmadmin@156.233.233.56`: `%USERPROFILE%\.ssh\lm_server_ed25519`
- Public key: `https://stats.l-mechrevo.cn/source/lm-release-public.pem`

## Publish

```powershell
python tools\release\publish-release.py `
  --version beta23.8.8 `
  --setup dist\LM-beta23.8.8-setup.exe `
  --notes-file dist\更新说明.txt `
  --min-version 0.289.0
```

Dry run (sign only, no upload):

```powershell
python tools\release\publish-release.py `
  --version beta23.8.8 `
  --setup dist\LM-beta23.8.8-setup.exe `
  --skip-upload
```

## What it does

1. Computes SHA-256 and size of the setup.
2. Builds the canonical payload and signs it with ECDSA P-256/SHA-256.
3. Writes `releases.signed.json` next to the setup (or `--out`).
4. Uploads the setup to `/var/www/usage/download/`.
5. Atomically installs the signed manifest to
   `/var/www/usage/api/data/releases.json`.
6. Prints the URL to verify the live update response.

The client must verify `signature` with the embedded public key before trusting
`download_url`/`sha256`. Without that client-side check the signature is only
defence in depth at the transport layer.

## Model registry

The model registry is signed separately because the client caches it and uses it
on the next startup. The envelope carries the exact registry bytes:

```powershell
python tools\release\sign-model-registry.py `
  --registry server\api\data\model-registry.json `
  --out server\api\data\model-registry-signed.json
```

Upload `model-registry-signed.json` to
`/var/www/usage/api/data/model-registry-signed.json`. The client fetches
`/api/model-registry-signed.php`, verifies the ECDSA signature and SHA-256, and
only then writes `%APPDATA%\MechrevoLite\model-registry.signed.json`. A bad cache
is rejected and the embedded registry is used.

## ICC manifest

Admin uploads ICC files at `/admin/icc.php`; this writes the raw manifest served
by `/api/icc-manifest.php`. Sign that exact manifest with the offline key:

```powershell
python tools\release\sign-icc-manifest.py `
  --manifest-url https://stats.l-mechrevo.cn/api/icc-manifest.php `
  --out server\api\data\icc-signed.json
```

Upload `icc-signed.json` to `/var/www/usage/api/data/icc-signed.json`. The client
verifies the envelope, matches only `auto_match` profiles by panel PnP /
friendly name / serial / MAC, downloads the ICC, checks its SHA-256/size, and
imports it. The public list is `https://l-mechrevo.cn/icc/`.

## Crash dumps

The installer enables WER LocalDumps for `L-Mechrevo.exe` into
`%LOCALAPPDATA%\MechrevoLite\CrashDumps`. Automatic upload is off by default;
enable "自动上传崩溃转储" in Settings (`crash_dump_upload=1`). The client uploads
at most two pending dumps per launch and records SHA-256s in
`%APPDATA%\MechrevoLite\crashdump-uploaded.json`.

Download a dump from `/admin/crash-dumps.php`, then symbolicate it on Windows:

```powershell
dotnet tool install -g dotnet-dump   # once
powershell -File tools\release\symbolize-dump.ps1 `
  -Dump C:\path\L-Mechrevo.exe.1234.dmp `
  -Upload
```

The script searches the build/publish PDB directories, runs `clrstack -a`, `pe`,
`clrmodules` and `threads`, writes a `.symbolized.txt` next to the dump, and with
`-Upload` prompts for the admin credential and stores the report in the database.
