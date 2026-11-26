#!/usr/bin/env python3
"""Live demo against the running Compose stack, one step at a time.

Start the stack first (docker compose -f infrastructure/compose.yaml up -d --build), then, from the
repository root:

    python3 scripts/demo.py                  # every step
    python3 scripts/demo.py outage hung      # only these steps, in this order
    python3 scripts/demo.py --auto           # no pauses, e.g. to rehearse or to check the stack

Steps: sidecars, async, sync, outage, hung, duplicate, deadletters, security. Each prints what it does and what came
back, then waits for Enter, so the talk sets the pace. Requests carry a fresh trace id, and the step
prints its link in Jaeger. Standard library only; needs Docker, and the curlimages/curl image for the
API sidecar's metadata (pull it before the talk: the API image has no HTTP client).
"""

import json
import subprocess
import sys
import time
import urllib.error
import urllib.request
import uuid
from datetime import UTC, datetime, timedelta

COMPOSE = ["docker", "compose", "-f", "infrastructure/compose.yaml"]
API = "http://127.0.0.1:5261"
JAEGER = "http://localhost:16686"
TENANT = "33333333-3333-4333-8333-333333333333"   # demo tenant A
ACCOUNT = "55555555-5555-4555-8555-555555555555"  # its account, which has a behavioral profile
CURL_IMAGE = "curlimages/curl:8.10.1"
PREVIEW = {
    "amount": "5400.00", "currency": "PLN", "transactionsLast5Minutes": 4, "transactionsLast24Hours": 30,
    "isNewMerchant": True, "profile": {"medianAmount": "120.00", "averageDailyTransactions": 3.2},
}
AUTO = "--auto" in sys.argv


# --- output -------------------------------------------------------------------------------------------

def title(text: str) -> None:
    print(f"\n\033[1m=== {text}\033[0m")


def say(text: str) -> None:
    print(f"  {text}")


def duration(seconds: float) -> str:
    return f"{seconds * 1000:.0f} ms" if seconds < 1 else f"{seconds:.1f} s"


def pause() -> None:
    if not AUTO:
        input("  \033[2m[Enter]\033[0m")


# --- plumbing -----------------------------------------------------------------------------------------

def compose(*args: str) -> str:
    result = subprocess.run([*COMPOSE, *args], capture_output=True, text=True)
    if result.returncode != 0:
        raise RuntimeError(f"docker compose {' '.join(args)} failed:\n{result.stderr}")
    return result.stdout


def http(method: str, url: str, body=None, headers: dict | None = None) -> tuple[int, dict | None, float]:
    request = urllib.request.Request(
        url, data=None if body is None else json.dumps(body).encode(), method=method,
        headers={"Content-Type": "application/json", **(headers or {})},
    )
    started = time.monotonic()
    try:
        with urllib.request.urlopen(request, timeout=30) as response:
            content = response.read()
            status = response.status
    except urllib.error.HTTPError as error:
        content, status = error.read(), error.code
    seconds = time.monotonic() - started
    try:
        return status, json.loads(content) if content else None, seconds
    except json.JSONDecodeError:
        return status, None, seconds


def api(method: str, path: str, body=None, headers: dict | None = None):
    return http(method, API + path, body, {"X-Tenant-Id": TENANT, **(headers or {})})


def new_trace() -> tuple[str, dict]:
    """A trace id of our own and the header that starts the request in it, so Jaeger can show it."""
    trace_id = uuid.uuid4().hex
    return trace_id, {"traceparent": f"00-{trace_id}-{uuid.uuid4().hex[:16]}-01"}


def wait_until(condition, timeout_seconds: float):
    deadline = time.monotonic() + timeout_seconds
    while True:
        value = condition()
        if value:
            return value
        if time.monotonic() > deadline:
            raise SystemExit(f"  gave up after {timeout_seconds:.0f} s")
        time.sleep(0.5)


def register(amount: float, headers: dict | None = None) -> str:
    status, body, seconds = api("POST", "/transactions", {
        "accountId": ACCOUNT, "externalTransactionId": f"demo-{uuid.uuid4()}", "amount": amount,
        "currency": "PLN", "merchantId": f"merchant-{uuid.uuid4().hex[:6]}",
        "occurredAt": datetime.now(UTC).isoformat(),
    }, headers)
    say(f"POST /transactions -> {status} in {duration(seconds)} (the analysis is not waited for)")
    return body["transactionId"]


def analysis_of(transaction_id: str) -> dict | None:
    return api("GET", f"/transactions/{transaction_id}")[1]["analysis"]


def failure_reason(body: dict | None) -> str:
    """The cause the sidecar reported, e.g. "circuit breaker is open", from the API's problem details."""
    detail = (body or {}).get("detail") or (body or {}).get("title") or ""
    if "err: " in detail:  # "... failed with 500: {..."message":"failed to invoke, id: ..., err: <cause>"}"
        detail = detail.split("err: ", 1)[1].rsplit(": ", 1)[-1]
    return detail.strip('\\"{} ')


def preview(headers: dict | None = None) -> None:
    status, body, seconds = http("POST", API + "/analysis/preview", PREVIEW, headers)
    outcome = f"isAnomaly={body['isAnomaly']} score={body['score']}" if status == 200 else failure_reason(body)
    say(f"POST /analysis/preview -> {status} in {duration(seconds)}   {outcome}")


def sidecar_get(app: str, path: str) -> dict:
    """GET on an app's own sidecar, which only listens inside that app's network namespace."""
    url = f"http://localhost:3500{path}"
    if app == "anomaly-worker":  # the worker image has Python
        code = f"import urllib.request; print(urllib.request.urlopen('{url}').read().decode())"
        return json.loads(compose("exec", "-T", "anomaly-worker", "python", "-c", code))
    container = compose("ps", "-q", app).strip()
    output = subprocess.run(["docker", "run", "--rm", "--network", f"container:{container}", CURL_IMAGE, "-s", url],
                            capture_output=True, text=True, check=True).stdout
    return json.loads(output)


def api_sidecar_invokes_worker(method: str) -> tuple[int, str]:
    """POST through the API's sidecar to a method of the worker; the reason Dapr gives when it refuses."""
    container = compose("ps", "-q", "anomaly-api").strip()
    output = subprocess.run(["docker", "run", "--rm", "--network", f"container:{container}", CURL_IMAGE, "-s",
                             "-w", "\n%{http_code}", "-X", "POST", "-H", "Content-Type: application/json", "-d", "{}",
                             f"http://localhost:3500/v1.0/invoke/anomaly-worker/method/{method}"],
                            capture_output=True, text=True, check=True).stdout
    body, _, status = output.rpartition("\n")
    try:
        message = json.loads(body).get("message", "")  # Dapr's error: {"errorCode": ..., "message": ...}
    except (json.JSONDecodeError, AttributeError):
        message = body
    # The gRPC status the worker's sidecar answered with: "rpc error: code = PermissionDenied desc = <reason>".
    reason = (message.split("desc = ", 1)[1] if "desc = " in message
              else "circuit breaker is open" if "circuit breaker is open" in message else "")
    return int(status), reason


def worker_sidecar_publish(topic: str) -> tuple[int, str]:
    code = (
        "import urllib.request, urllib.error\n"
        f"r = urllib.request.Request('http://localhost:3500/v1.0/publish/eventbus/{topic}', data=b'{{}}', "
        "method='POST', headers={'Content-Type': 'application/json'})\n"
        "try: print(urllib.request.urlopen(r).status, '')\n"
        "except urllib.error.HTTPError as e: print(e.code, e.read().decode())"
    )
    status, _, text = compose("exec", "-T", "anomaly-worker", "python", "-c", code).strip().partition(" ")
    return int(status), text


def redis(*args: str) -> list[str]:
    return compose("exec", "-T", "redis", "redis-cli", "--raw", *args).splitlines()


def sql(query: str) -> str:
    return compose("exec", "-T", "postgres", "psql", "-U", "postgres", "-d", "anomaly_guard", "-tAc", query).strip()


# --- steps --------------------------------------------------------------------------------------------

def step_sidecars() -> None:
    title("What each sidecar knows: GET /v1.0/metadata")
    for app in ("anomaly-api", "anomaly-worker"):
        meta = sidecar_get(app, "/v1.0/metadata")
        say(f"{meta['id']} (Dapr {meta.get('runtimeVersion', '?')})")
        for component in meta.get("components", []):
            say(f"  component    {component['name']}: {component['type']}")
        for subscription in meta.get("subscriptions", []):
            routes = ", ".join(rule.get("path", "?") for rule in subscription.get("rules", []))
            dead_letters = f" (dead letters: {subscription['deadLetterTopic']})" if subscription.get("deadLetterTopic") else ""
            say(f"  subscription {subscription['topic']} -> {routes}{dead_letters}")
        for resiliency in meta.get("resiliencies", []):
            say(f"  resiliency   {resiliency.get('name', resiliency)}")
    say("The apps know none of this: they only call localhost:3500.")
    pause()


def step_async() -> None:
    title("Asynchronous: register a transaction, the analysis follows through Pub/Sub")
    trace_id, headers = new_trace()
    started = time.monotonic()
    transaction_id = register(5400.00, headers)
    analysis = wait_until(lambda: analysis_of(transaction_id), 30)
    say(f"analysis after {time.monotonic() - started:.1f} s: isAnomaly={analysis['isAnomaly']} score={analysis['anomalyScore']}")
    say(f"one trace, from the request through the outbox, Redis and the worker: {JAEGER}/trace/{trace_id}")
    pause()


def step_sync() -> None:
    title("Synchronous: preview through Service Invocation, by app id")
    trace_id, headers = new_trace()
    preview(headers)
    say("nothing stored, nothing queued; the API only knows the app id 'anomaly-worker'")
    say(f"trace through both sidecars: {JAEGER}/trace/{trace_id}")
    pause()


def step_outage() -> None:
    title("The same outage, both styles: the worker and its sidecar are stopped")
    compose("stop", "anomaly-worker-dapr", "anomaly-worker")
    say("$ docker compose stop anomaly-worker-dapr anomaly-worker")
    try:
        preview()
        trace_id, headers = new_trace()
        transaction_id = register(5400.00, headers)
        wait_until(lambda: sql("SELECT count(*) FROM outbox_messages WHERE published_at IS NOT NULL "
                               f"AND payload->>'transactionId' = '{transaction_id}'") == "1", 30)
        say("the outbox published the request; it waits in Redis for the worker's consumer group")
        pause()
    finally:  # also when the step is interrupted: the worker must not stay down
        compose("start", "anomaly-worker", "anomaly-worker-dapr")
        say("$ docker compose start anomaly-worker anomaly-worker-dapr")
    started = time.monotonic()
    analysis = wait_until(lambda: analysis_of(transaction_id), 120)
    say(f"analysis {time.monotonic() - started:.1f} s after the restart: isAnomaly={analysis['isAnomaly']}")
    say(f"the same trace, with a gap while the message waited: {JAEGER}/trace/{trace_id}")
    say("(for up to 10 s the preview may still fail: the circuit breaker of the API's sidecar)")
    pause()


def step_hung() -> None:
    title("A hung worker: the API's sidecar ends the call, then stops trying (worker-invocation.yaml)")
    compose("pause", "anomaly-worker")
    say("$ docker compose pause anomaly-worker")
    try:
        for _ in range(4):
            preview()
    finally:
        compose("unpause", "anomaly-worker")
        say("$ docker compose unpause anomaly-worker")
    started = time.monotonic()
    wait_until(lambda: http("POST", API + "/analysis/preview", PREVIEW)[0] == 200, 30)
    say(f"preview answers again {time.monotonic() - started:.1f} s later (the breaker lets one call through)")
    pause()


def step_duplicate() -> None:
    title("At least once: the same result delivered twice")
    latest = redis("XREVRANGE", "transaction.analyzed.v1", "+", "-", "COUNT", "1")
    if len(latest) < 3:
        raise SystemExit("  no result in Redis yet; run the 'async' step first")
    result = latest[2]  # entry id, field name "data", the CloudEvent
    data = json.loads(result)["data"]
    transaction_id, analysis_id = data["transactionId"], data["analysisId"]
    # Taken before the copy is added, a second early: --since has whole seconds, and the API may log the
    # duplicate within the same second.
    since = (datetime.now(UTC) - timedelta(seconds=1)).strftime("%Y-%m-%dT%H:%M:%SZ")
    redis("XADD", "transaction.analyzed.v1", "*", "data", result)
    say(f"$ redis-cli XADD transaction.analyzed.v1 * data <copy of the latest result for {transaction_id[:8]}...>")
    acknowledged = f"Analysis {analysis_id} was already stored"  # this analysis, not any duplicate
    wait_until(lambda: acknowledged in compose("logs", "--since", since, "anomaly-api"), 30)
    say(f"API: '{acknowledged}; acknowledging the duplicate'")
    say(f"analyses of the transaction: {sql(f'SELECT count(*) FROM analyses WHERE transaction_id = {chr(39)}{transaction_id}{chr(39)}')}")
    pause()


def step_deadletters() -> None:
    title("Dead letters: Dapr moves what cannot be processed, the API records it")
    event_id = f"demo-unreadable-{uuid.uuid4().hex[:8]}"
    redis("XADD", "transaction.analyzed.v1", "*", "data", json.dumps({
        "specversion": "1.0", "id": event_id, "type": "com.dapr.event.sent", "source": "demo",
        "topic": "transaction.analyzed.v1", "pubsubname": "eventbus",
        "datacontenttype": "application/json", "data": {"unreadable": True},
    }))
    say(f"$ redis-cli XADD transaction.analyzed.v1 * data <an unreadable result, id {event_id}>")
    say("the API answers DROP; its sidecar moves the message to transaction.analyzed.v1.deadletter,")
    say("delivers it to the API again, and the API records it")
    # Up to 90 s: the first message after the API recovers can wait out the 60 s processingTimeout.
    row = wait_until(lambda: sql(f"SELECT topic || ' | ' || received_at FROM dead_letters WHERE event_id = '{event_id}'"), 90)
    say(f"dead_letters: {row}")
    pause()


def step_security() -> None:
    title("Only the sidecar may call the apps, each app publishes only its own topic, only the API invokes the worker")
    forged = {"data": {"analysisId": str(uuid.uuid4())}}
    status, _, _ = http("POST", API + "/events/transaction-analyzed", forged)
    say(f"a forged result posted straight to the API -> {status} (no dapr-api-token)")
    status, text = worker_sidecar_publish("transaction.analysis-requested.v1")
    say(f"the worker's sidecar asked to publish an analysis request -> {status} {json.loads(text).get('errorCode', '') if text else ''}")
    status, reason = api_sidecar_invokes_worker("events/analysis-requested")
    if "circuit breaker" in reason or (status == 500 and not reason):
        # Refused before (e.g. at a rehearsal): Dapr's own retries opened the breaker of this method, which
        # now answers for it for a while. The preview has a breaker of its own and is not affected.
        reason = "(refused earlier; the circuit breaker of this method answers now)"
    say(f"the API's sidecar asked to invoke the worker's event endpoint -> {status} {reason}")
    say("(mTLS between the sidecars; the worker's sidecar allows the API only POST /analyze/preview)")
    pause()


STEPS = {
    "sidecars": step_sidecars, "async": step_async, "sync": step_sync, "outage": step_outage,
    "hung": step_hung, "duplicate": step_duplicate, "deadletters": step_deadletters, "security": step_security,
}


def main() -> int:
    names = [arg for arg in sys.argv[1:] if not arg.startswith("--")] or list(STEPS)
    unknown = [name for name in names if name not in STEPS]
    if unknown:
        print(f"unknown step(s) {unknown}; choose from {list(STEPS)}")
        return 2
    for name in names:
        STEPS[name]()
    return 0


if __name__ == "__main__":
    sys.exit(main())
