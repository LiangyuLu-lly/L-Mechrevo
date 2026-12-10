#!/usr/bin/env python3
"""Publish a signed L-Mechrevo release.

The private signing key never leaves the maintainer machine. The server only
receives the setup file and the signed JSON manifest.

Example:
  python tools/release/publish-release.py \
    --version beta23.8.8 \
    --setup dist/LM-beta23.8.8-setup.exe \
    --notes-file dist/更新说明.txt \
    --min-version 0.289.0
"""
from __future__ import annotations

import argparse
import base64
import hashlib
import json
import os
import sys
from datetime import datetime, timezone

from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec

DEFAULT_KEY = os.path.expanduser(r"~\.ssh\lm_release_ecdsa_private.pem")
DEFAULT_SERVER = "156.233.233.56"
DEFAULT_USER = "lmadmin"
DEFAULT_SSH_KEY = os.path.expanduser(r"~\.ssh\lm_server_ed25519")
PUBLIC_KEY_ID = "lm-release-2026-12"
SIGNATURE_ALG = "ECDSA-P256-SHA256"
BASE_URL = "https://stats.l-mechrevo.cn"


def canonical(channel: str, release: dict) -> bytes:
    payload = {
        "schema": 1,
        "channel": channel,
        "latest": release["latest"],
        "release_date": release["release_date"],
        "filename": release["filename"],
        "size": int(release["size"]),
        "sha256": release["sha256"].upper(),
        "download_url": release["download_url"],
        "min_version": release.get("min_version", ""),
        "rollout": int(release.get("rollout", 100)),
        "force": bool(release.get("force", False)),
    }
    return json.dumps(payload, sort_keys=True, separators=(",", ":"), ensure_ascii=False).encode("utf-8")


def load_private_key(path: str):
    with open(path, "rb") as f:
        return serialization.load_pem_private_key(f.read(), password=None)


def sign_release(channel: str, release: dict, key_path: str) -> dict:
    key = load_private_key(key_path)
    signature = key.sign(canonical(channel, release), ec.ECDSA(hashes.SHA256()))
    out = dict(release)
    out["signature_alg"] = SIGNATURE_ALG
    out["public_key_id"] = PUBLIC_KEY_ID
    out["signature"] = base64.b64encode(signature).decode("ascii")
    return out


def sha256_file(path: str) -> tuple[str, int]:
    h = hashlib.sha256()
    size = 0
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
            size += len(chunk)
    return h.hexdigest().upper(), size


def atomic_remote_write(ssh, sftp, remote_path: str, local_path: str) -> None:
    tmp = "/tmp/lm-release-" + os.path.basename(local_path)
    sftp.put(local_path, tmp)
    cmd = f"sudo -n install -m 644 '{tmp}' '{remote_path}' && sudo -n chown root:root '{remote_path}'"
    stdin, stdout, stderr = ssh.exec_command(cmd, timeout=60)
    rc = stdout.channel.recv_exit_status()
    if rc != 0:
        raise RuntimeError(stderr.read().decode("utf-8", "replace"))


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--version", required=True, help="e.g. beta23.8.8")
    ap.add_argument("--setup", required=True, help="local setup .exe")
    ap.add_argument("--notes", default="", help="release notes text")
    ap.add_argument("--notes-file", default="", help="read release notes from a UTF-8 file")
    ap.add_argument("--channel", default="beta", choices=["beta", "stable"])
    ap.add_argument("--min-version", default="0.289.0")
    ap.add_argument("--rollout", type=int, default=100)
    ap.add_argument("--force", action="store_true")
    ap.add_argument("--release-date", default="")
    ap.add_argument("--signing-key", default=DEFAULT_KEY)
    ap.add_argument("--server", default=DEFAULT_SERVER)
    ap.add_argument("--user", default=DEFAULT_USER)
    ap.add_argument("--ssh-key", default=DEFAULT_SSH_KEY)
    ap.add_argument("--skip-upload", action="store_true")
    ap.add_argument("--out", default="", help="write signed manifest JSON here")
    args = ap.parse_args()

    if args.notes_file:
        with open(args.notes_file, "r", encoding="utf-8") as f:
            notes = f.read().strip()
    else:
        notes = args.notes.strip()

    sha, size = sha256_file(args.setup)
    filename = os.path.basename(args.setup)
    release_date = args.release_date or datetime.now(timezone.utc).strftime("%Y-%m-%d")
    release = {
        "latest": args.version,
        "release_date": release_date,
        "notes": notes,
        "filename": filename,
        "size": size,
        "sha256": sha,
        "download_url": f"{BASE_URL}/download/{filename}",
        "download_page": "https://l-mechrevo.cn",
        "min_version": args.min_version,
        "rollout": max(0, min(100, args.rollout)),
        "force": bool(args.force),
    }
    signed = sign_release(args.channel, release, args.signing_key)

    out_path = args.out or os.path.join(os.path.dirname(os.path.abspath(args.setup)), "releases.signed.json")
    print(f"version={args.version} size={size} sha256={sha}")
    print(f"signature={signed['signature'][:32]}...")

    if args.skip_upload:
        manifest = {"schema": 1, "updated": release_date, "channels": {args.channel: signed}}
        with open(out_path, "w", encoding="utf-8") as f:
            json.dump(manifest, f, ensure_ascii=False, indent=2)
        print(f"signed manifest: {out_path}")
        return 0

    try:
        import paramiko
    except ImportError:
        print("paramiko is required for upload: pip install paramiko", file=sys.stderr)
        return 2

    key = paramiko.Ed25519Key.from_private_key_file(args.ssh_key)
    ssh = paramiko.SSHClient()
    ssh.set_missing_host_key_policy(paramiko.AutoAddPolicy())
    ssh.connect(args.server, username=args.user, pkey=key, timeout=25, banner_timeout=25, auth_timeout=25)
    sftp = ssh.open_sftp()
    try:
        # Preserve the other release channels (stable/beta) when publishing one.
        manifest = None
        try:
            with sftp.open("/var/www/usage/api/data/releases.json", "r") as f:
                existing = json.loads(f.read().decode("utf-8"))
            if isinstance(existing, dict) and isinstance(existing.get("channels"), dict):
                manifest = existing
        except Exception:
            manifest = None
        if manifest is None:
            manifest = {"schema": 1, "channels": {}}
        manifest["schema"] = 1
        manifest["updated"] = release_date
        manifest.setdefault("channels", {})[args.channel] = signed
        with open(out_path, "w", encoding="utf-8") as f:
            json.dump(manifest, f, ensure_ascii=False, indent=2)
        print(f"signed manifest: {out_path} (channels: {', '.join(sorted(manifest['channels']))})")

        remote_setup = f"/var/www/usage/download/{filename}"
        tmp_setup = f"/tmp/{filename}"
        print(f"uploading {filename} ({size} bytes)...")
        sftp.put(args.setup, tmp_setup)
        cmd = f"sudo -n install -m 644 '{tmp_setup}' '{remote_setup}' && sudo -n chown root:root '{remote_setup}'"
        stdin, stdout, stderr = ssh.exec_command(cmd, timeout=300)
        if stdout.channel.recv_exit_status() != 0:
            raise RuntimeError(stderr.read().decode("utf-8", "replace"))
        atomic_remote_write(ssh, sftp, "/var/www/usage/api/data/releases.json", out_path)
        print("uploaded setup and signed manifest")
    finally:
        sftp.close()
        ssh.close()

    print("verify: " + BASE_URL + "/api/update_check.php?version=0.289.0&channel=" + args.channel)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
