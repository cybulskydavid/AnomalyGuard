#!/usr/bin/env python3
"""Creates the certificate authority for mTLS between the Dapr sidecars, once.

Dapr's Sentry generates a self-signed root and issuer certificate when it first starts. This script lets
it do so before `docker compose up`, and writes the root certificate to infrastructure/.env: each sidecar
needs it in DAPR_TRUST_ANCHORS when it starts, and daprd can neither read it from a file nor, without a
shell in its image, be given it by a script. Run from the repository root (needs Docker):

    python3 scripts/dapr_certs.py      # creates them if there are none, checks them, writes .env

It checks the certificates before it writes .env, also ones that already exist: every file present and not
empty, the root readable as a certificate, the issuer's key belonging to the issuer's certificate, and
Sentry itself accepting the set. If one check fails, it stops (exit code 1) without touching .env and says
how to start over.

The keys stay in infrastructure/dapr/certs (git-ignored), readable only by you and by the Sentry container,
which runs with your user id (DAPR_CERTS_USER in .env). Demo only: in self-hosted mode Sentry signs a
certificate for whoever asks (its validator is 'insecure'), so any process that reaches it can get one.
"""

import json
import os
import pathlib
import ssl
import subprocess
import sys
import time

ROOT = pathlib.Path(__file__).resolve().parents[1]
CERTS = ROOT / "infrastructure" / "dapr" / "certs"
SENTRY_CONFIG = ROOT / "infrastructure" / "dapr" / "sentry"
ENV_FILE = ROOT / "infrastructure" / ".env"
COMPOSE_FILE = ROOT / "infrastructure" / "compose.yaml"
FILES = ("ca.crt", "issuer.crt", "issuer.key")
# Sentry runs as you, so it can read the key that only you may read. Windows has no user ids, and Docker
# Desktop's mounts do not check them; there it keeps the image's own user (nonroot in Dapr's images).
USER = f"{os.getuid()}:{os.getgid()}" if hasattr(os, "getuid") else "65532:65532"


def sentry_image() -> str:
    """The image of the stack's own Sentry: compose.yaml is the only place that names the Dapr version."""
    # Without --no-interpolate Compose refuses the file until .env has the values this script writes.
    result = subprocess.run(["docker", "compose", "-f", str(COMPOSE_FILE), "config", "--no-interpolate", "--format", "json"],
                            capture_output=True, encoding="utf-8")
    if result.returncode != 0:
        sys.exit(f"Docker Compose cannot read {COMPOSE_FILE.relative_to(ROOT)}:\n{result.stderr}")
    image = json.loads(result.stdout)["services"].get("sentry", {}).get("image")
    if not image:
        sys.exit(f"{COMPOSE_FILE.relative_to(ROOT)} names no image for the service 'sentry'.")
    return image


def generate() -> None:
    CERTS.mkdir(parents=True, exist_ok=True)
    name = f"dapr-certs-{os.getpid()}"
    subprocess.run([
        "docker", "run", "-d", "--name", name, "--user", USER,
        "-v", f"{CERTS}:/certs", "-v", f"{SENTRY_CONFIG}:/config:ro",
        sentry_image(), "./sentry", "--issuer-credentials", "/certs", "--config", "/config/config.yaml",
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


def sentry_accepts() -> str | None:
    """Starts Sentry on the certificates, read-only, and waits for it to be ready; why not, if it fails.

    Sentry is what uses them, and it checks what the ssl module cannot, e.g. that the issuer is signed
    by the root.
    """
    name = f"dapr-certs-check-{os.getpid()}"
    subprocess.run([
        "docker", "run", "-d", "--name", name, "--user", USER,
        "-v", f"{CERTS}:/certs:ro", "-v", f"{SENTRY_CONFIG}:/config:ro",
        sentry_image(), "./sentry", "--issuer-credentials", "/certs", "--config", "/config/config.yaml",
    ], check=True, capture_output=True)
    def logs() -> str:
        result = subprocess.run(["docker", "logs", name], capture_output=True, text=True)
        return result.stdout + result.stderr

    try:
        deadline = time.monotonic() + 30
        while time.monotonic() < deadline:
            running = subprocess.run(["docker", "inspect", "--format", "{{.State.Running}}", name],
                                     capture_output=True, text=True).stdout.strip() == "true"
            output = logs()  # read after the state, so an exit's last words are in it
            if "Security is initialized successfully" in output:
                return None
            failures = [line for line in output.splitlines() if "level=fatal" in line or "level=error" in line]
            if failures or not running:
                last = failures[-1] if failures else (output.strip().splitlines() or ["no output"])[-1]
                message = last.split('msg="', 1)[1].rsplit('"', 1)[0] if 'msg="' in last else last
                return f"Sentry rejected them: {message}"
            time.sleep(0.5)
        return "Sentry did not get ready with them within 30 s"
    finally:
        subprocess.run(["docker", "rm", "-f", name], capture_output=True)


def problem() -> str | None:
    """Why the certificates cannot be used, or None when they can."""
    for file in FILES:
        if not (CERTS / file).is_file() or (CERTS / file).stat().st_size == 0:
            return f"{file} is missing or empty"
    try:
        ssl.create_default_context(cafile=str(CERTS / "ca.crt"))
    except ssl.SSLError as error:
        return f"ca.crt is not a readable certificate ({error.reason or error})"
    try:
        # OpenSSL refuses a key that does not belong to the certificate.
        ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT).load_cert_chain(CERTS / "issuer.crt", CERTS / "issuer.key")
    except ssl.SSLError as error:
        return f"issuer.key does not belong to issuer.crt, or one of them is not readable ({error.reason or error})"
    return sentry_accepts()


def write_env() -> None:
    """Sets DAPR_TRUST_ANCHORS and DAPR_CERTS_USER in infrastructure/.env, keeping any other lines."""
    anchors = (CERTS / "ca.crt").read_text().strip().replace("\n", "\\n")
    values = {"DAPR_TRUST_ANCHORS": f'"{anchors}\\n"', "DAPR_CERTS_USER": f'"{USER}"'}
    lines = ENV_FILE.read_text().splitlines() if ENV_FILE.exists() else []
    kept = [line for line in lines if line.split("=", 1)[0] not in values]
    ENV_FILE.write_text("\n".join(kept + [f"{key}={value}" for key, value in values.items()]) + "\n")


def main() -> int:
    certs = CERTS.relative_to(ROOT)
    if not any((CERTS / f).exists() for f in FILES):
        generate()
        print(f"Created a self-signed CA in {certs}.")
    else:
        print(f"Certificates already in {certs}.")  # also a partial set: checked below, not overwritten

    if reason := problem():
        print(f"The certificates in {certs} cannot be used: {reason}.\n"
              f"To create new ones, delete them and run this script again:\n"
              f"    rm -rf {certs} && python3 scripts/dapr_certs.py\n"
              f"Then recreate the sidecars, which need the new root: docker compose -f infrastructure/compose.yaml up -d --force-recreate",
              file=sys.stderr)
        return 1

    write_env()
    print(f"Trust anchors written to {ENV_FILE.relative_to(ROOT)}.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
