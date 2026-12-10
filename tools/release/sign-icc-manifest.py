#!/usr/bin/env python3
"""Sign the raw ICC manifest for the client.

The envelope carries the exact manifest bytes (base64) and an ECDSA P-256
signature over those bytes. The client verifies the signature and SHA-256 before
matching/downloading any ICC.
"""
from __future__ import annotations

import argparse
import base64
import hashlib
import json
import os
from datetime import datetime, timezone

from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec

DEFAULT_KEY = os.path.expanduser(r"~\.ssh\lm_release_ecdsa_private.pem")
DEFAULT_URL = "https://stats.l-mechrevo.cn/api/icc-manifest.php"
PUBLIC_KEY_ID = "lm-release-2026-12"


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--manifest", default="", help="local raw manifest JSON")
    ap.add_argument("--manifest-url", default=DEFAULT_URL)
    ap.add_argument("--out", default="server/api/data/icc-signed.json")
    ap.add_argument("--key", default=DEFAULT_KEY)
    args = ap.parse_args()

    if args.manifest:
        with open(args.manifest, "rb") as f:
            raw = f.read()
    else:
        import requests
        resp = requests.get(args.manifest_url, timeout=20)
        resp.raise_for_status()
        raw = resp.content
    if not raw or len(raw) > 1024 * 1024:
        raise SystemExit("manifest size invalid")

    with open(args.key, "rb") as f:
        key = serialization.load_pem_private_key(f.read(), password=None)
    sha = hashlib.sha256(raw).hexdigest().upper()
    sig = key.sign(raw, ec.ECDSA(hashes.SHA256()))
    envelope = {
        "schema": 1,
        "generated": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "manifest_b64": base64.b64encode(raw).decode("ascii"),
        "sha256": sha,
        "signature_alg": "ECDSA-P256-SHA256",
        "public_key_id": PUBLIC_KEY_ID,
        "signature": base64.b64encode(sig).decode("ascii"),
    }
    with open(args.out, "w", encoding="utf-8") as f:
        json.dump(envelope, f, ensure_ascii=False, indent=2)
    print(f"manifest bytes={len(raw)} sha256={sha}")
    print(f"signature={envelope['signature'][:32]}... out={args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
