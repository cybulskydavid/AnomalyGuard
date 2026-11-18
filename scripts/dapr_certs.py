#!/usr/bin/env python3
"""Creates the certificate authority for mTLS between the Dapr sidecars, once.

Dapr's Sentry generates a self-signed root and issuer certificate when it first starts. This script lets
it do so before `docker compose up`, and writes the root certificate to infrastructure/.env: each sidecar
needs it in DAPR_TRUST_ANCHORS when it starts, and daprd can neither read it from a file nor, without a
shell in its image, be given it by a script. Run from the repository root (needs Docker):

    python3 scripts/dapr_certs.py      # does nothing when the certificates already exist

The keys stay in infrastructure/dapr/certs (git-ignored), readable only by you and by the Sentry container,
which runs with your user id (DAPR_CERTS_USER in .env). Demo only: in self-hosted mode Sentry signs a
certificate for whoever asks (its validator is 'insecure'), so any process that reaches it can get one.
"""

import os
import pathlib
import subprocess
import sys
import time

ROOT = pathlib.Path(__file__).resolve().parents[1]
CERTS = ROOT / "infrastructure" / "dapr" / "certs"
SENTRY_CONFIG = ROOT / "infrastructure" / "dapr" / "sentry"
ENV_FILE = ROOT / "infrastructure" / ".env"
SENTRY_IMAGE = "daprio/sentry:1.19.1"
FILES = ("ca.crt", "issuer.crt", "issuer.key")


def generate() -> None:
    CERTS.mkdir(parents=True, exist_ok=True)
    name = f"dapr-certs-{os.getpid()}"
    subprocess.run([
        "docker", "run", "-d", "--name", name, "--user", f"{os.getuid()}:{os.getgid()}",
        "-v", f"{CERTS}:/certs", "-v", f"{SENTRY_CONFIG}:/config:ro",
        SENTRY_IMAGE, "./sentry", "--issuer-credentials", "/certs", "--config", "/config/config.yaml",
    ], check=True, capture_output=True)
    try:
        deadline = time.monotonic() + 30
        while not all((CERTS / f).exists() for f in FILES):
            if time.monotonic() > deadline:
                logs = subprocess.run(["docker", "logs", name], capture_output=True, text=True)
                sys.exit(f"Sentry did not create the certificates:\n{logs.stdout}{logs.stderr}")
            time.sleep(0.5)
        time.sleep(1)  # let it finish writing the last file
    finally:
        subprocess.run(["docker", "rm", "-f", name], capture_output=True)


def write_env() -> None:
    """Sets DAPR_TRUST_ANCHORS and DAPR_CERTS_USER in infrastructure/.env, keeping any other lines."""
    anchors = (CERTS / "ca.crt").read_text().strip().replace("\n", "\\n")
    values = {"DAPR_TRUST_ANCHORS": f'"{anchors}\\n"', "DAPR_CERTS_USER": f'"{os.getuid()}:{os.getgid()}"'}
    lines = ENV_FILE.read_text().splitlines() if ENV_FILE.exists() else []
    kept = [line for line in lines if line.split("=", 1)[0] not in values]
    ENV_FILE.write_text("\n".join(kept + [f"{key}={value}" for key, value in values.items()]) + "\n")


def main() -> int:
    if all((CERTS / f).exists() for f in FILES):
        print(f"Certificates already in {CERTS.relative_to(ROOT)}.")
    else:
        generate()
        print(f"Created a self-signed CA in {CERTS.relative_to(ROOT)}.")
    write_env()
    print(f"Trust anchors written to {ENV_FILE.relative_to(ROOT)}.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
