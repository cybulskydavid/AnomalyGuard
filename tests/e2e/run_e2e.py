"""End-to-end test of the real stack: both apps, their Dapr sidecars, PostgreSQL, Redis and Jaeger.

Unlike the .NET and Python test suites, nothing is faked here: messages go through the sidecars and
Redis Streams, and the preview through Dapr Service Invocation. Run from the repository root (needs Docker; Python standard library only):

    python3 tests/e2e/run_e2e.py          # start, test, tear down
    python3 tests/e2e/run_e2e.py --keep   # leave the stack running afterwards, for inspection;
                                          # the next run removes it

The stack runs as a separate Compose project with fresh volumes and the API on port 5262, so it does
not touch the local demo stack (port 5261) or its data. Every wait polls for a condition and fails
after a time limit; there are no fixed sleeps.
"""

import json
import pathlib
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
JAEGER = "http://127.0.0.1:16687"
CONTRACTS = pathlib.Path(__file__).resolve().parents[1] / "contracts"
TENANT = "33333333-3333-4333-8333-333333333333"   # demo tenant A, seeded at startup
ACCOUNT = "55555555-5555-4555-8555-555555555555"  # its account, which has a behavioral profile


ROOT = pathlib.Path(__file__).resolve().parents[2]


def compose(*args: str) -> str:
    result = subprocess.run([*COMPOSE, *args], capture_output=True, text=True)
    if result.returncode != 0:
        raise RuntimeError(f"docker compose {' '.join(args)} failed:\n{result.stderr}")
    return result.stdout


def sidecar_image() -> str:
    """The image of the stack's own sidecars (compose.yaml), for those that a scenario starts itself."""
    return json.loads(compose("config", "--format", "json"))["services"]["anomaly-worker-dapr"]["image"]


def wait_until(description: str, condition, timeout_seconds: float):
    """Polls `condition` until it returns something truthy, which is returned; fails after the timeout."""
    deadline = time.monotonic() + timeout_seconds
    last_error = None
    while True:
        try:
            value = condition()
        except (urllib.error.URLError, ConnectionError, RuntimeError, subprocess.CalledProcessError) as error:
            value, last_error = None, error  # e.g. the API is not up yet, or a container not yet started
        if value:
            return value
        if time.monotonic() > deadline:
            raise AssertionError(f"timed out after {timeout_seconds:.0f} s waiting for {description}"
                                 + (f" (last error: {last_error})" if last_error else ""))
        time.sleep(0.5)


def request(method: str, path: str, body: dict | None = None, headers: dict | None = None) -> tuple[int, dict | None]:
    status, body, _ = timed_request(method, path, body, headers)
    return status, body


def timed_request(
    method: str, path: str, body: dict | None = None, headers: dict | None = None
) -> tuple[int, dict | None, float]:
    data = json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(
        API + path, data=data, method=method,
        headers={"X-Tenant-Id": TENANT, "Content-Type": "application/json", **(headers or {})},
    )
    started = time.monotonic()
    try:
        with urllib.request.urlopen(req, timeout=30) as response:
            content = response.read()
            status = response.status
    except urllib.error.HTTPError as error:
        return error.code, None, time.monotonic() - started
    try:
        return status, json.loads(content) if content else None, time.monotonic() - started
    except json.JSONDecodeError:  # e.g. /healthz answers plain text
        return status, None, time.monotonic() - started


def sql(query: str) -> str:
    return compose("exec", "-T", "postgres", "psql", "-U", "postgres", "-d", "anomaly_guard", "-tAc", query).strip()


def redis(*args: str) -> list[str]:
    return compose("exec", "-T", "redis", "redis-cli", "--raw", *args).splitlines()


def register_transaction(amount: str = "5400.00", headers: dict | None = None) -> str:
    status, body = request("POST", "/transactions", {
        "accountId": ACCOUNT,
        "externalTransactionId": f"e2e-{uuid.uuid4()}",
        "amount": float(amount),
        "currency": "PLN",
        "merchantId": f"merchant-{uuid.uuid4()}",
        "occurredAt": datetime.now(UTC).isoformat(),
    }, headers)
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
    for name, value in zip(lines[::2], lines[1::2], strict=False):
        if name == "name" and current:
            groups.append(current)
            current = {}
        current[name] = value
    groups.append(current)
    group_info = next((g for g in groups if g.get("name") == group), None)
    return 0 if group_info is None else int(group_info.get("lag") or 0)  # no group (yet, or any more): nothing waits


def preview() -> tuple[int, dict | None, float]:
    return timed_request("POST", "/analysis/preview", json.loads((CONTRACTS / "analysis-preview.request.json").read_text()))


def row_counts() -> str:
    return sql("SELECT (SELECT count(*) FROM transactions)||'/'||(SELECT count(*) FROM analyses)"
               "||'/'||(SELECT count(*) FROM outbox_messages)")


# Adds 300 messages of one age and 200 of another, then moves the consumer group past them. One script, so the
# worker never receives them; ENTRIESREAD keeps the group's lag (consumer_lag) correct.
SEED_OLD_MESSAGES = """
for i = 1, 300 do redis.call('XADD', KEYS[1], ARGV[2] .. '-' .. i, 'data', 'expired') end
for i = 1, 200 do redis.call('XADD', KEYS[1], ARGV[3] .. '-' .. i, 'data', 'retained') end
return redis.call('XGROUP', 'SETID', KEYS[1], ARGV[1], '$', 'ENTRIESREAD', 500)
"""


def scenario_old_messages_are_trimmed() -> None:
    """Publishing removes messages older than 7 days (streamTTL in pubsub.yaml) and keeps newer ones.

    Must run first: Redis accepts no id older than the newest one in the stream. Several hundred messages,
    because Redis only removes whole blocks of 100; a single one would share its block with the new message
    and stay whatever the TTL.
    """
    topic, group = "transaction.analysis-requested.v1", "anomaly-worker"
    wait_until("the worker's consumer group", lambda: group in redis("XINFO", "GROUPS", topic), 60)
    day, now = 24 * 60 * 60 * 1000, int(time.time() * 1000)
    seeded = redis("EVAL", SEED_OLD_MESSAGES, "1", topic, group, str(now - 8 * day), str(now - 6 * day))
    assert seeded == ["OK"], f"seeding old messages answered {seeded}"
    assert redis("XLEN", topic) == ["500"]
    assert consumer_lag(topic, group) == 0

    transaction_id = register_transaction()
    wait_until("the analysis", lambda: analysis_of(transaction_id), 60)

    messages = redis("XRANGE", topic, "-", "+")
    expired, retained = messages.count("expired"), messages.count("retained")
    assert (expired, retained) == (0, 200), (
        f"{expired} of 300 messages from 8 days ago and {retained} of 200 from 6 days ago are left; expected 0 and 200")


def scenario_preview_answers_and_stores_nothing() -> None:
    before = row_counts()
    status, body, _ = wait_until("a preview answer", lambda: (r := preview())[0] == 200 and r, 30)
    expected = json.loads((CONTRACTS / "analysis-preview.response.json").read_text())
    assert body == expected, f"preview answered {body}"
    assert row_counts() == before, "the preview must not store anything"


def scenario_analysis_arrives() -> None:
    transaction_id = register_transaction()
    analysis = wait_until("the analysis", lambda: analysis_of(transaction_id), 60)
    assert analysis["modelVersion"] == "rules-v0"
    assert analysis["isAnomaly"] is True, "5400 PLN at a new merchant should be an anomaly for account A"
    assert count_analyses(transaction_id) == 1


def spans_of_trace(trace_id: str) -> set[tuple[str, str]]:
    """(service, span name) of every span Jaeger has for the trace so far; empty while it has none."""
    try:
        with urllib.request.urlopen(f"{JAEGER}/api/v3/traces/{trace_id}", timeout=10) as response:
            body = json.load(response)
    except urllib.error.HTTPError as error:
        if error.code == 404:
            return set()
        raise
    spans = set()
    for resource_spans in body["result"]["resourceSpans"]:
        service = next(a["value"]["stringValue"] for a in resource_spans["resource"]["attributes"]
                       if a["key"] == "service.name")
        spans |= {(service, span["name"]) for scope in resource_spans["scopeSpans"] for span in scope["spans"]}
    return spans


def scenario_one_trace_end_to_end() -> None:
    """Registration, outbox, both sidecars, the worker and the stored result in one trace.

    Dapr carries the trace from sidecar to sidecar; the apps continue it, and the outbox carries it across
    the database, from the request to the background publish. Any missing link splits the trace.
    """
    trace_id = uuid.uuid4().hex
    transaction_id = register_transaction(headers={"traceparent": f"00-{trace_id}-{uuid.uuid4().hex[:16]}-01"})
    wait_until("the analysis", lambda: analysis_of(transaction_id), 60)

    expected = {
        ("anomaly-api", "POST /transactions/"),
        ("anomaly-api", "INSERT outbox_messages, transactions, analysis_requests"),
        ("anomaly-api", "publish transaction.analysis-requested.v1"),       # the outbox, outside the request
        ("anomaly-worker", "pubsub/transaction.analysis-requested.v1"),     # the worker's sidecar
        ("anomaly-worker", "POST /events/analysis-requested"),
        ("anomaly-api", "pubsub/transaction.analyzed.v1"),                  # the API's sidecar
        ("anomaly-api", "POST /events/transaction-analyzed"),
        ("anomaly-api", "INSERT analyses"),
    }
    # The apps export their spans in batches, every few seconds.
    wait_until("one trace from the registration to the stored analysis",
               lambda: expected <= spans_of_trace(trace_id), 60)


def scenario_forged_result_is_rejected() -> None:
    """The API's event endpoint is reachable on its port, but only calls carrying the sidecar's token count."""
    forged = {"data": json.loads((CONTRACTS / "transaction-analyzed.v1.json").read_text())}
    status, _ = request("POST", "/events/transaction-analyzed", forged)
    assert status == 401, f"a result posted without the sidecar's token got {status}"
    status, _ = request("POST", "/events/transaction-analyzed", forged, {"dapr-api-token": "a guess"})
    assert status == 401, f"a result posted with a wrong token got {status}"


def publish_from_worker_sidecar(topic: str) -> int:
    """Status of a publish through the worker's own sidecar, which only the worker can reach."""
    code = (
        "import urllib.request, urllib.error\n"
        f"r = urllib.request.Request('http://localhost:3500/v1.0/publish/eventbus/{topic}', data=b'{{}}', "
        "method='POST', headers={'Content-Type': 'application/json'})\n"
        "try: print(urllib.request.urlopen(r).status)\n"
        "except urllib.error.HTTPError as e: print(e.code)"
    )
    return int(compose("exec", "-T", "anomaly-worker", "python", "-c", code).strip())


def scenario_topic_scopes() -> None:
    """Each app may publish only its own topic, and a rejected message still reaches the dead-letter topic.

    The second part guards the scopes themselves: the subscriber's sidecar publishes to the dead-letter
    topic, so leaving that topic out of its scope makes the rejected message circle instead.
    """
    status = publish_from_worker_sidecar("transaction.analysis-requested.v1")
    assert status == 403, f"the worker's sidecar published an analysis request ({status}); only the API may"

    dead_letters = "transaction.analysis-requested.v1.deadletter"
    before = int(redis("XLEN", dead_letters)[0])
    probe = f"e2e-unreadable-{uuid.uuid4()}"
    redis("XADD", "transaction.analysis-requested.v1", "*", "data", json.dumps({
        "specversion": "1.0", "id": probe, "type": "com.dapr.event.sent", "source": "e2e",
        "topic": "transaction.analysis-requested.v1", "pubsubname": "eventbus",
        "datacontenttype": "application/json", "data": {"unreadable": True},
    }))
    wait_until("the rejected request in the dead-letter topic",
               lambda: int(redis("XLEN", dead_letters)[0]) > before
               and any(probe in line for line in redis("XRANGE", dead_letters, "-", "+")), 30)


def scenario_dead_letters_are_recorded() -> None:
    """A message rejected on either topic ends up in dead_letters: the API subscribes to both dead-letter topics."""
    probes = {}
    for topic in ("transaction.analysis-requested.v1", "transaction.analyzed.v1"):
        probes[topic] = f"e2e-dead-{uuid.uuid4()}"
        redis("XADD", topic, "*", "data", json.dumps({
            "specversion": "1.0", "id": probes[topic], "type": "com.dapr.event.sent", "source": "e2e",
            "topic": topic, "pubsubname": "eventbus", "datacontenttype": "application/json",
            "data": {"unreadable": True},
        }))
    for topic, event_id in probes.items():
        wait_until(f"the rejected {topic} message in dead_letters", lambda: sql(
            f"SELECT topic FROM dead_letters WHERE event_id = '{event_id}'") == topic, 30)


def invoke_worker_from(container: str, method: str) -> int:
    """Status of a Service Invocation of the worker through the sidecar in <container>'s network namespace.

    The caller runs in the worker's own image, which has Python; nothing else needs to be pulled.
    """
    image = subprocess.run(["docker", "inspect", "--format", "{{.Config.Image}}", compose("ps", "-q", "anomaly-worker").strip()],
                           capture_output=True, text=True, check=True).stdout.strip()
    code = (
        "import urllib.request, urllib.error\n"
        f"r = urllib.request.Request('http://localhost:3500/v1.0/invoke/anomaly-worker/method/{method}', data=b'{{}}', "
        "method='POST', headers={'Content-Type': 'application/json'})\n"
        "try: print(urllib.request.urlopen(r, timeout=20).status)\n"
        "except urllib.error.HTTPError as e: print(e.code)\n"
        "except Exception: print(0)"  # the sidecar is not up yet
    )
    result = subprocess.run(["docker", "run", "--rm", "--network", f"container:{container}", image, "python", "-c", code],
                            capture_output=True, text=True, check=True)
    output = result.stdout.strip()
    return int(output) if output.isdigit() else 0  # no answer at all: as if the sidecar were not up


def scenario_only_the_api_may_invoke_the_worker() -> None:
    """mTLS and access control (dapr/config/worker.yaml): the worker answers the API, and only for the preview.

    A sidecar with a valid certificate but another app id is refused, and so is the API's sidecar for any
    other method of the worker. Without the access control both calls would reach the worker.
    """
    api = compose("ps", "-q", "anomaly-api").strip()
    status = invoke_worker_from(api, "events/analysis-requested")
    assert status == 403, f"the API's sidecar invoked the worker's event endpoint ({status}); only the preview is allowed"

    intruder = f"e2e-intruder-{uuid.uuid4().hex[:8]}"
    subprocess.run([
        "docker", "run", "-d", "--name", intruder, "--network", "anomaly-guard-e2e_default",
        "-e", f"DAPR_TRUST_ANCHORS={(ROOT / 'infrastructure/dapr/certs/ca.crt').read_text()}",
        sidecar_image(), "./daprd", "--app-id", "intruder", "--dapr-http-port", "3500",
        "--enable-mtls", "--sentry-address", "sentry:50001",
    ], capture_output=True, check=True)
    try:
        # The sidecar first fetches its certificate from Sentry; until then the call fails differently.
        status = wait_until("the intruder's sidecar to be refused by the worker's",
                            lambda: (code := invoke_worker_from(intruder, "analyze/preview")) in (403, 200) and code, 60)
        assert status == 403, f"a sidecar with another app id invoked the worker ({status})"
    finally:
        subprocess.run(["docker", "rm", "-f", intruder], capture_output=True)


def scenario_unreadable_envelopes_are_recorded() -> None:
    """A message whose envelope is not even JSON still ends up in dead_letters, from either topic.

    Its sidecar cannot read it and moves it to the dead-letter topic; without rawPayload on the dead-letter
    subscriptions, the API's sidecar failed to read it there too and never delivered it (measured).
    """
    probes = {}
    for topic in ("transaction.analysis-requested.v1", "transaction.analyzed.v1"):
        probes[topic] = f"e2e-broken-{uuid.uuid4()}"
        redis("XADD", topic, "*", "data", f'{{"specversion":"1.0","id":"{probes[topic]}","data":{{oops')
    for topic, probe in probes.items():
        # Recorded under the topic it was published to, without an id: its identity could not be read.
        wait_until(f"the unreadable {topic} message in dead_letters", lambda: sql(
            f"SELECT topic || '|' || event_id FROM dead_letters WHERE body LIKE '%{probe}%'") == f"{topic}|", 90)


def scenario_worker_offline() -> None:
    """The same outage seen by both paths: the synchronous preview fails at once, the request waits."""
    compose("stop", "anomaly-worker-dapr", "anomaly-worker")

    status, _, seconds = preview()
    assert status in (503, 504), f"preview with the worker down answered {status}"
    assert seconds < 5, f"preview with the worker down took {seconds:.1f} s; the limit is 3 s"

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
    # The API's sidecar may still know the worker's old address for a few seconds.
    wait_until("the preview to work again", lambda: preview()[0] == 200, 60)


# A worker that fails every other call with 503, starting with the first: after a call it answered,
# the next one fails. Not by time: the circuit breaker's half-open test after a pause must be able to
# succeed, or the breaker would never close again.
FLAKY_WORKER = """
import http.server
answer = open('/contracts/analysis-preview.response.json', 'rb').read()
calls = 0
class Handler(http.server.BaseHTTPRequestHandler):
    def do_POST(self):
        global calls
        self.rfile.read(int(self.headers.get('Content-Length') or 0))
        status = 503 if calls % 2 == 0 else 200
        calls += 1
        print(status, flush=True)
        self.send_response(status)
        self.send_header('Content-Type', 'application/json')
        self.send_header('Content-Length', str(len(answer) if status == 200 else 0))
        self.end_headers()
        if status == 200:
            self.wfile.write(answer)
    def log_message(self, *args):
        pass
http.server.HTTPServer(('0.0.0.0', 8001), Handler).serve_forever()
"""


def scenario_preview_retries_a_transient_failure() -> None:
    """A preview that the worker fails once with 503 succeeds: the API's sidecar retries it (worker-invocation.yaml).

    Dapr retries a call after a 5xx only if it knows the length of the request body; a body sent without
    Content-Length it treats as a stream and passes the 503 on (measured with Dapr 1.19.1). The worker's
    sidecar is replaced for this scenario by one with the same app id, in front of a flaky worker.
    """
    worker = compose("ps", "-q", "anomaly-worker").strip()
    image = subprocess.run(["docker", "inspect", "--format", "{{.Config.Image}}", worker],
                           capture_output=True, text=True, check=True).stdout.strip()
    suffix = uuid.uuid4().hex[:8]
    flaky, sidecar = f"e2e-flaky-worker-{suffix}", f"e2e-flaky-worker-dapr-{suffix}"
    compose("stop", "anomaly-worker-dapr")
    try:
        # In the worker's network namespace, like its own sidecar, so the API's sidecar finds it at the same
        # address; the flaky worker listens on 8001, since the real one keeps 8000.
        subprocess.run(["docker", "run", "-d", "--name", flaky, "--network", f"container:{worker}",
                        "-v", f"{CONTRACTS}:/contracts:ro", image, "python", "-c", FLAKY_WORKER],
                       capture_output=True, check=True)
        subprocess.run([
            "docker", "run", "-d", "--name", sidecar, "--network", f"container:{worker}",
            "-e", f"DAPR_TRUST_ANCHORS={(ROOT / 'infrastructure/dapr/certs/ca.crt').read_text()}",
            "-v", f"{ROOT / 'infrastructure/dapr/config'}:/config:ro",
            sidecar_image(), "./daprd", "--app-id", "anomaly-worker", "--app-port", "8001",
            "--dapr-http-port", "3500", "--enable-mtls", "--sentry-address", "sentry:50001", "--config", "/config/worker.yaml",
        ], capture_output=True, check=True)

        def attempts() -> list[str]:
            return subprocess.run(["docker", "logs", flaky], capture_output=True, text=True, check=True).stdout.split()

        # Calls fail while the sidecars are switched and open the circuit breaker; a success closes it again.
        # The flaky worker answers every other call, so this passes without a retry too. Its last call was
        # then answered, so the next one fails: each preview below starts with a 503.
        wait_until("a preview answered through the flaky worker", lambda: preview()[0] == 200 and attempts(), 60)
        for _ in range(3):
            before = len(attempts())
            status, _, _ = preview()
            seen = attempts()[before:]
            assert status == 200 and seen == ["503", "200"], (
                f"a preview the worker failed once answered {status}; the worker saw {seen}, a retry would be 503 then 200")
    finally:
        subprocess.run(["docker", "rm", "-f", flaky, sidecar], capture_output=True)
        compose("start", "anomaly-worker-dapr")
    wait_until("the preview through the worker's own sidecar again", lambda: preview()[0] == 200, 60)


def scenario_worker_hangs() -> None:
    """The API's sidecar ends calls to a hung worker itself (worker-invocation.yaml), then stops trying.

    Without that policy Dapr waits for a hung worker indefinitely, and only the API's own 3 s limit ends
    the call with 504. A Resiliency that Dapr silently skips (e.g. a second one in the same file) shows
    up here as that 504.
    """
    compose("pause", "anomaly-worker")
    try:
        status, _, seconds = preview()
        # About 2.2 s: two attempts of 1 s and the 200 ms between them. Below 1.8 s the timeout was not retried.
        assert status == 503 and 1.8 < seconds < 2.8, (
            f"preview of a hung worker answered {status} after {seconds:.1f} s; the sidecar's policy should end it at about 2.2 s")
        for _ in range(3):  # three failures in a row open the circuit breaker
            preview()
        status, _, seconds = preview()
        assert status == 503 and seconds < 0.5, (
            f"with the circuit breaker open the preview answered {status} after {seconds:.1f} s instead of at once")
    finally:
        compose("unpause", "anomaly-worker")
    wait_until("the preview after the circuit breaker closes again", lambda: preview()[0] == 200, 30)


def scenario_unhealthy_api_gets_no_deliveries() -> None:
    """With the database down the API reports itself unhealthy, and its sidecar stops delivering to it.

    Measured by hand, since it takes over a minute: a result arriving while the database is down then
    waits in Redis and is stored once the database is back; without the health check it went to the
    dead-letter topic after the minute of retries. The first message after the API recovers is delayed
    by the processingTimeout (60 s), which is why this scenario runs last.
    """
    since = datetime.now(UTC).strftime("%Y-%m-%dT%H:%M:%SZ")
    compose("stop", "postgres")
    try:
        wait_until("the API to report itself unhealthy", lambda: request("GET", "/healthz")[0] == 503, 30)
        wait_until("the API's sidecar to stop delivering", lambda:
                   "App entered un-healthy status" in compose("logs", "--since", since, "anomaly-api-dapr"), 30)
    finally:
        compose("start", "postgres")
    wait_until("the API to be healthy again", lambda: request("GET", "/healthz")[0] == 200, 60)
    wait_until("the API's sidecar to deliver again", lambda:
               "App entered healthy status" in compose("logs", "--since", since, "anomaly-api-dapr"), 30)


def scenario_request_survives_a_redis_crash() -> None:
    """A request waiting in Redis survives kill -9 of Redis: the append-only file (compose.yaml).

    Without it Redis came back from its last snapshot, and the request, already marked as published in
    the outbox, was gone.
    """
    compose("stop", "anomaly-worker-dapr", "anomaly-worker")
    try:
        transaction_id = register_transaction("100.00")
        wait_until("the request to wait in Redis", lambda: consumer_lag(
            "transaction.analysis-requested.v1", "anomaly-worker") >= 1, 30)
        compose("kill", "-s", "SIGKILL", "redis")
        compose("start", "redis")
        wait_until("Redis to answer again", lambda: redis("PING") == ["PONG"], 30)
        try:
            waiting = consumer_lag("transaction.analysis-requested.v1", "anomaly-worker")
        except RuntimeError:  # the stream itself is gone and redis-cli failed
            waiting = 0
        assert waiting >= 1, "the waiting request was lost with the crash of Redis"
    finally:
        compose("start", "anomaly-worker", "anomaly-worker-dapr")
    wait_until("the analysis after the crash", lambda: analysis_of(transaction_id), 120)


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
    scenarios = [
        scenario_old_messages_are_trimmed,  # first: it adds messages with old ids
        scenario_preview_answers_and_stores_nothing,
        scenario_analysis_arrives,
        scenario_one_trace_end_to_end,
        scenario_forged_result_is_rejected,
        scenario_topic_scopes,
        scenario_dead_letters_are_recorded,
        scenario_only_the_api_may_invoke_the_worker,
        scenario_unreadable_envelopes_are_recorded,
        scenario_worker_offline,
        scenario_preview_retries_a_transient_failure,
        scenario_worker_hangs,
        scenario_request_survives_a_redis_crash,
        scenario_duplicate_result,
        # Last: the first message after the API recovers arrives only after the 60 s processingTimeout.
        scenario_unhealthy_api_gets_no_deliveries,
    ]
    failed = stack_started = False
    try:
        print("Starting the stack (project anomaly-guard-e2e, API on port 5262)...", flush=True)
        # The certificate authority of the sidecars (mTLS); does nothing when it already exists.
        certs = subprocess.run([sys.executable, str(ROOT / "scripts" / "dapr_certs.py")], capture_output=True, text=True)
        if certs.returncode != 0:
            raise RuntimeError(f"scripts/dapr_certs.py failed: {certs.stdout}{certs.stderr}".strip())
        stack_started = True
        compose("down", "-v", "--remove-orphans")  # what --keep or an interrupted run left behind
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
            except Exception as error:  # e.g. a docker command that failed; the other scenarios still run
                failed = True
                print(f"FAIL {scenario.__name__}: {type(error).__name__}: {error}", flush=True)
    except Exception as error:  # the stack did not come up
        failed = True
        print(f"ERROR {error}", flush=True)
    finally:
        # Nothing to show or remove when the stack was never started, e.g. without the certificates
        # (Compose cannot even read its file then). Each may still fail on its own.
        try:
            if failed and stack_started:
                print(compose("logs", "--tail", "40"), flush=True)
        except RuntimeError as error:
            print(f"No logs: {error}", flush=True)
        if stack_started and keep:
            print("Stack left running; remove it with: docker compose -p anomaly-guard-e2e down -v")
        elif stack_started:
            try:
                compose("down", "-v", "--remove-orphans")
            except RuntimeError as error:
                print(f"Not removed: {error}", flush=True)

    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
