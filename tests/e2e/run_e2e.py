"""End-to-end test of the real stack: both apps, their Dapr sidecars, PostgreSQL and Redis.

Unlike the .NET and Python test suites, nothing is faked here: messages go through the sidecars and
Redis Streams. Run from the repository root (needs Docker; Python standard library only):

    python3 tests/e2e/run_e2e.py          # start, test, tear down
    python3 tests/e2e/run_e2e.py --keep   # leave the stack running afterwards, for inspection

The stack runs as a separate Compose project with fresh volumes and the API on port 5262, so it does
not touch the local demo stack (port 5261) or its data. Every wait polls for a condition and fails
after a time limit; there are no fixed sleeps.
"""

import json
import subprocess
import sys
import time
import urllib.error
import urllib.request
import uuid
from datetime import UTC, datetime

COMPOSE = [
    "docker", "compose", "-p", "anomaly-guard-e2e",
    "-f", "infrastructure/compose.yaml", "-f", "infrastructure/compose.e2e.yaml",
]
API = "http://127.0.0.1:5262"
TENANT = "33333333-3333-4333-8333-333333333333"   # demo tenant A, seeded at startup
ACCOUNT = "55555555-5555-4555-8555-555555555555"  # its account, which has a behavioral profile


def compose(*args: str) -> str:
    result = subprocess.run([*COMPOSE, *args], capture_output=True, text=True)
    if result.returncode != 0:
        raise RuntimeError(f"docker compose {' '.join(args)} failed:\n{result.stderr}")
    return result.stdout


def wait_until(description: str, condition, timeout_seconds: float):
    """Polls `condition` until it returns something truthy, which is returned; fails after the timeout."""
    deadline = time.monotonic() + timeout_seconds
    while True:
        try:
            value = condition()
        except (urllib.error.URLError, ConnectionError, RuntimeError):
            value = None  # e.g. the API is not up yet
        if value:
            return value
        if time.monotonic() > deadline:
            raise AssertionError(f"timed out after {timeout_seconds:.0f} s waiting for {description}")
        time.sleep(0.5)


def request(method: str, path: str, body: dict | None = None) -> tuple[int, dict | None]:
    data = json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(
        API + path, data=data, method=method,
        headers={"X-Tenant-Id": TENANT, "Content-Type": "application/json"},
    )
    try:
        with urllib.request.urlopen(req, timeout=10) as response:
            content = response.read()
            return response.status, json.loads(content) if content else None
    except urllib.error.HTTPError as error:
        return error.code, None


def sql(query: str) -> str:
    return compose("exec", "-T", "postgres", "psql", "-U", "postgres", "-d", "anomaly_guard", "-tAc", query).strip()


def redis(*args: str) -> list[str]:
    return compose("exec", "-T", "redis", "redis-cli", "--raw", *args).splitlines()


def register_transaction(amount: str = "5400.00") -> str:
    status, body = request("POST", "/transactions", {
        "accountId": ACCOUNT,
        "externalTransactionId": f"e2e-{uuid.uuid4()}",
        "amount": float(amount),
        "currency": "PLN",
        "merchantId": f"merchant-{uuid.uuid4()}",
        "occurredAt": datetime.now(UTC).isoformat(),
    })
    assert status == 201, f"POST /transactions returned {status}"
    return body["transactionId"]


def analysis_of(transaction_id: str) -> dict | None:
    status, body = request("GET", f"/transactions/{transaction_id}")
    assert status == 200, f"GET /transactions/{transaction_id} returned {status}"
    return body["analysis"]


def count_analyses(transaction_id: str) -> int:
    return int(sql(f"SELECT count(*) FROM analyses WHERE transaction_id = '{transaction_id}'"))


def consumer_lag(topic: str, group: str) -> int:
    """Messages in the stream that the consumer group has not read yet."""
    lines = redis("XINFO", "GROUPS", topic)
    groups, current = [], {}
    for name, value in zip(lines[::2], lines[1::2]):
        if name == "name" and current:
            groups.append(current)
            current = {}
        current[name] = value
    groups.append(current)
    group_info = next(g for g in groups if g.get("name") == group)
    return int(group_info.get("lag") or 0)


def scenario_analysis_arrives() -> None:
    transaction_id = register_transaction()
    analysis = wait_until("the analysis", lambda: analysis_of(transaction_id), 60)
    assert analysis["modelVersion"] == "rules-v0"
    assert analysis["isAnomaly"] is True, "5400 PLN at a new merchant should be an anomaly for account A"
    assert count_analyses(transaction_id) == 1


def scenario_worker_offline() -> None:
    compose("stop", "anomaly-worker-dapr", "anomaly-worker")
    transaction_id = register_transaction("100.00")

    # The request has left the outbox and is waiting in Redis for the worker's consumer group.
    wait_until("the outbox to publish the request", lambda: sql(
        "SELECT count(*) FROM outbox_messages WHERE published_at IS NOT NULL "
        f"AND payload->>'transactionId' = '{transaction_id}'") == "1", 60)
    wait_until("the request to wait in Redis", lambda: consumer_lag(
        "transaction.analysis-requested.v1", "anomaly-worker") >= 1, 30)
    assert analysis_of(transaction_id) is None

    compose("start", "anomaly-worker", "anomaly-worker-dapr")
    wait_until("the analysis after the worker is back", lambda: analysis_of(transaction_id), 120)
    assert count_analyses(transaction_id) == 1


def scenario_duplicate_result() -> None:
    transaction_id = register_transaction()
    analysis = wait_until("the analysis", lambda: analysis_of(transaction_id), 60)

    # Append a copy of the worker's result to its stream: Dapr delivers it to the API a second time.
    lines = redis("XRANGE", "transaction.analyzed.v1", "-", "+")
    result = next(line for line in lines if transaction_id in line)
    redis("XADD", "transaction.analyzed.v1", "*", "data", result)

    wait_until("the API to acknowledge the duplicate", lambda:
               f"Analysis {analysis['analysisId']} was already stored" in compose("logs", "anomaly-api"), 30)
    assert count_analyses(transaction_id) == 1


def main() -> int:
    keep = "--keep" in sys.argv
    scenarios = [scenario_analysis_arrives, scenario_worker_offline, scenario_duplicate_result]
    failed = False
    try:
        print("Starting the stack (project anomaly-guard-e2e, API on port 5262)...", flush=True)
        compose("up", "-d", "--build")
        wait_until("the API", lambda: request("GET", f"/transactions/{uuid.uuid4()}")[0] == 404, 180)

        for scenario in scenarios:
            started = time.monotonic()
            try:
                scenario()
                print(f"PASS {scenario.__name__} ({time.monotonic() - started:.1f} s)", flush=True)
            except AssertionError as error:
                failed = True
                print(f"FAIL {scenario.__name__}: {error}", flush=True)
    except Exception as error:  # the stack did not come up
        failed = True
        print(f"ERROR {error}", flush=True)
    finally:
        if failed:
            print(compose("logs", "--tail", "40"), flush=True)
        if keep:
            print("Stack left running; remove it with: docker compose -p anomaly-guard-e2e down -v")
        else:
            compose("down", "-v", "--remove-orphans")

    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
