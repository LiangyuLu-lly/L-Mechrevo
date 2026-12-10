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
