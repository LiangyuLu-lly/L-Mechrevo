#!/usr/bin/env python3
"""Sign the model registry for the client.

The envelope carries the exact registry bytes (base64) and an ECDSA P-256
signature over those bytes. The client verifies the signature and SHA-256 before
using or caching the registry.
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
PUBLIC_KEY_ID = "lm-release-2026-12"


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--registry", default="server/api/data/model-registry.json")
    ap.add_argument("--out", default="server/api/data/model-registry-signed.json")
    ap.add_argument("--key", default=DEFAULT_KEY)
    ap.add_argument("--baseline", default="beta23.8.7")
    args = ap.parse_args()

    with open(args.registry, "rb") as f:
        registry = f.read()
    with open(args.key, "rb") as f:
        key = serialization.load_pem_private_key(f.read(), password=None)
    sha = hashlib.sha256(registry).hexdigest().upper()
    sig = key.sign(registry, ec.ECDSA(hashes.SHA256()))
    envelope = {
        "schema": 2,
        "generated": datetime.now(timezone.utc).strftime("%Y-%m-%d"),
        "baseline": args.baseline,
        "sha256": sha,
        "registry_b64": base64.b64encode(registry).decode("ascii"),
        "signature_alg": "ECDSA-P256-SHA256",
        "public_key_id": PUBLIC_KEY_ID,
        "signature": base64.b64encode(sig).decode("ascii"),
    }
    with open(args.out, "w", encoding="utf-8") as f:
        json.dump(envelope, f, ensure_ascii=False, indent=2)
    print(f"registry={args.registry} bytes={len(registry)} sha256={sha}")
    print(f"signature={envelope['signature'][:32]}... out={args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
