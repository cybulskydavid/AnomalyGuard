# AnomalyGuard

A demo for a talk about [Dapr](https://dapr.io). A .NET API registers account transactions, and a Python worker checks each one for unusual behaviour. The point is to show what Dapr does and what the application still has to do itself. It is a simulation, not real fraud detection.

## Status

| Part | Status |
|---|---|
| .NET API storing transactions in PostgreSQL | working |
| Dapr Pub/Sub: analysis request and result, with retries and dead-letter topics | working |
| Transactional outbox for the analysis request | working |
| Python worker | working, with fixed rules (`rules-v0`) instead of a trained model |
| End-to-end test against the real stack | working (`tests/e2e`) |
| Dapr Service Invocation: synchronous preview | working |

Next, in [ROADMAP.md](ROADMAP.md): version 2.0 replaces `rules-v0` with a model trained on public data and tracked in MLflow.

## How it works

1. `POST /transactions` stores the transaction, an analysis request and an outbox message in one PostgreSQL transaction.
2. A background dispatcher in the API publishes the outbox message (`transaction.analysis-requested.v1`) through its Dapr sidecar to Redis Streams.
3. The worker gets it from its sidecar, scores it and publishes `transaction.analyzed.v1`.
4. The API gets the result and stores one `Analysis`.

The apps never talk to Redis. Each talks only to its own sidecar on `localhost:3500`; the broker is configured in `infrastructure/dapr/components`.

**Synchronous preview (Dapr Service Invocation).** `POST /analysis/preview` sends features to the worker's `/analyze/preview` through both sidecars, addressed only by the app id `anomaly-worker`, and returns its answer directly. No broker, nothing stored, nothing published. The worker scores it with the same rules as the Pub/Sub path.

## Running

Needs Docker. Run from the repository root:

```bash
c="docker compose -f infrastructure/compose.yaml"

python3 scripts/dapr_certs.py   # once: the sidecars' certificate authority (mTLS)
$c up -d --build     # start everything (also after every code change)
$c ps                # 8 services "Up"
$c down              # stop; add -v to also delete the database
```

The API is at <http://localhost:5261> (reference: `/swagger`). On startup it migrates the database and adds demo data.

**Keep each app and its sidecar together.** A sidecar shares its app's network, so it breaks when its app gets a new container:

- Rebuild the whole stack (`$c up -d --build`), not a single service.
- Stop and start an app together with its sidecar, app first:
  `$c stop anomaly-worker-dapr anomaly-worker`, then `$c start anomaly-worker anomaly-worker-dapr`.
- If analyses stop arriving, `$c up -d` recreates a broken sidecar.

**Upgrading a stack that ran a version before the Redis volume.** Redis now keeps its data on the `redis-data` volume; before, it lived in an anonymous volume the new container does not see. A message waiting in Redis at that moment is lost, and the outbox, which has it marked as sent, does not send it again. So stop sending transactions, leave the old stack running, and empty it in this order before upgrading:

```bash
# 1. The outbox: until this is 0. Empty queues alone say nothing about requests not yet published.
$c exec postgres psql -U postgres -d anomaly_guard -c "SELECT count(*) FROM outbox_messages WHERE published_at IS NULL"
# 2. The requests, then 3. the results: lag and pending 0 for every group.
$c exec redis redis-cli XINFO GROUPS transaction.analysis-requested.v1
$c exec redis redis-cli XINFO GROUPS transaction.analyzed.v1
# 4. The dead letters: the old version did not record them, so keep a copy of both streams.
$c exec -T redis redis-cli --raw XRANGE transaction.analysis-requested.v1.deadletter - + > analysis-requested-dead-letters.txt
$c exec -T redis redis-cli --raw XRANGE transaction.analyzed.v1.deadletter - + > transaction-analyzed-dead-letters.txt
$c up -d --build
```

Emptying the outbox on the old version also sends any request written with a number as its amount, which the new worker rejects.

A fresh stack, or one already on the volume, needs none of this.

**Upgrading a stack that ran a version without the 7-day retention.** The first message published after the upgrade can remove older ones nobody has read yet. So stop sending transactions and wait on the old version until the outbox is empty (step 1 above) and lag and pending are 0 for every group of all four streams:

```bash
for topic in transaction.analysis-requested.v1 transaction.analyzed.v1; do
  $c exec redis redis-cli XINFO GROUPS $topic
  $c exec redis redis-cli XINFO GROUPS $topic.deadletter
done
```

To debug the API in an IDE without Dapr, start only the database (`docker compose -f infrastructure/postgres.yaml up -d`, which needs no certificates) and run `dotnet run --project src/AnomalyGuard.Api --launch-profile http`. Transactions are stored, but no analyses arrive. Don't run both ways at once; they use the same port.

## Try it

Every request needs an `X-Tenant-Id` header. Demo data:

| | Tenant A | Tenant B |
|---|---|---|
| `X-Tenant-Id` | `33333333-3333-4333-8333-333333333333` | `33333333-3333-4333-8333-3333333333bb` |
| `accountId` | `55555555-5555-4555-8555-555555555555` | `55555555-5555-4555-8555-5555555555bb` |
| Behavioral profile | yes | none |

```bash
curl -i -X POST http://localhost:5261/transactions \
  -H "X-Tenant-Id: 33333333-3333-4333-8333-333333333333" \
  -H "Content-Type: application/json" \
  -d '{
    "accountId": "55555555-5555-4555-8555-555555555555",
    "externalTransactionId": "ext-1",
    "amount": 5400.00,
    "currency": "PLN",
    "merchantId": "merchant-17",
    "occurredAt": "2026-11-16T10:00:00Z"
  }'
```

Then `GET` the URL from the `Location` header with the same `X-Tenant-Id`. Its `analysis` is `null` for about a second, then filled in. This example is an anomaly: the amount is far above the account's usual one and the merchant is new.

A suspended tenant can only read: it still gets its own transactions and their analyses, but registering one returns 403. A registration already under way when the tenant is suspended may still finish. There is no endpoint for suspending; the status is the `status` column of `tenants` (`Active` or `Suspended`).

Preview, without registering anything (no tenant header needed, the features are given directly):

```bash
curl -s -X POST http://localhost:5261/analysis/preview \
  -H "Content-Type: application/json" \
  -d @tests/contracts/analysis-preview.request.json
```

## Demo

`python3 scripts/demo.py` walks through the demo against the running stack, one step per Enter:

1. what each sidecar knows (`/v1.0/metadata`);
2. a transaction and its analysis;
3. the preview;
4. the same outage seen by both;
5. a hung worker;
6. a duplicate result;
7. a rejected message recorded as a dead letter;
8. the security checks: token, topic scopes, access control.

Each step prints its link in Jaeger. `--auto` runs without pauses, and step names run single steps (`python3 scripts/demo.py outage hung`). Pull `curlimages/curl:8.10.1` beforehand: the API's sidecar is reached through it, because the API image has no HTTP client.

## Tracing

Jaeger shows the traces at <http://localhost:16686> (kept in memory only). The sidecars and the apps send their spans there over OTLP: the sidecars as set in `infrastructure/dapr/config` (every trace sampled), the apps through OpenTelemetry (`OTEL_*` variables in `compose.yaml`; without them the apps collect nothing). A registered transaction is one trace: the request with its SQL statements, the publish from the outbox, both sidecars, the worker and the stored analysis. A preview is one trace through both sidecars into the worker. Left out as noise: health probes, the sidecar's startup calls, and the API reference (`/swagger`, `/openapi`).

Dapr passes the trace context (`traceparent`) on, in a header for Service Invocation and in the CloudEvent for Pub/Sub, and records the sidecar hops. The rest is the apps' work:

- **Continue the context:** read it from each incoming request and send it with every call to the sidecar. The OpenTelemetry instrumentation of ASP.NET Core, `HttpClient`, FastAPI and `httpx` does this.
- **Carry it across the outbox:** the message is published later, by a background loop that does not know the request. The outbox row stores the request's `traceparent`, and the publish continues it; without that, the analysis would start a trace of its own. The loop's polling is not traced, only the publishing.
- **Decide the sampling:** Dapr follows the caller. Before the apps were instrumented, .NET sent a `traceparent` marked as not sampled from inside a request, and the preview was not traced at all.

## Failure scenarios

```bash
# Worker down: the preview fails at once with 503 (nothing is queued), while transactions are still
# accepted and their requests wait in Redis until the worker is back.
$c stop anomaly-worker-dapr anomaly-worker
# ...POST /analysis/preview: 503; POST a transaction: 201...
$c exec redis redis-cli XINFO GROUPS transaction.analysis-requested.v1   # "lag" = waiting messages
$c start anomaly-worker anomaly-worker-dapr
# (for a few seconds the preview may still get 503: the API's sidecar knows the worker's old address,
# or its circuit breaker is still open, for up to 10 s)

# Worker hangs: the API's sidecar ends the call after 1 s, tries once more, and the preview gets 503 after
# about 2 s. After 3 failures in a row its circuit breaker opens: 503 at once, for 10 s (worker-invocation.yaml).
$c pause anomaly-worker      # ...POST /analysis/preview, several times...
$c unpause anomaly-worker

# API sidecar down: the request waits in the outbox and is sent when the sidecar is back
# (at its next attempt: retries are 5, 10, 20, 40 s apart, then every minute).
$c stop anomaly-api-dapr
# ...POST a transaction: 201; the API log shows the failed attempts...
$c exec postgres psql -U postgres -d anomaly_guard -c \
  "SELECT topic, failed_attempts, last_error FROM outbox_messages WHERE published_at IS NULL"
$c start anomaly-api-dapr

# Database down when a result arrives: the API's /healthz fails, and its sidecar stops delivering to it
# (app health check). The result waits in Redis while the database is down (safe for 7 days, see Known
# limitations), and is stored once it is back. The first message after that arrives only after 60 s (see Design notes).
$c stop anomaly-worker-dapr anomaly-worker
# ...POST a transaction...
$c stop postgres && $c start anomaly-worker anomaly-worker-dapr
$c start postgres

# Duplicate result: copy the latest result in Redis. The API logs "already stored" and keeps one analysis.
$c exec redis sh -c 'redis-cli --raw XREVRANGE transaction.analyzed.v1 + - COUNT 1 | sed -n 3p | tr -d "\n" | xargs -0 redis-cli XADD transaction.analyzed.v1 "*" data'

# The Redis process is killed (kill -9) while a request waits: in the test the request survived. Redis appends
# every write to a file on a volume (compose.yaml), which the operating system keeps when the process dies.
# Without it, Redis came back from its last snapshot, and the request, already marked as published in the
# outbox, was gone. With everysec there is still a window of about 2 s in which a killed process can lose
# what it has acknowledged: see Design notes.
$c stop anomaly-worker-dapr anomaly-worker
# ...POST a transaction...
$c kill -s SIGKILL redis && $c start redis
$c start anomaly-worker anomaly-worker-dapr   # the analysis arrives

# Dead letters: messages that failed every retry or were rejected. The API records both dead-letter topics:
$c exec postgres psql -U postgres -d anomaly_guard -c \
  "SELECT topic, event_id, received_at, left(body, 80) FROM dead_letters ORDER BY received_at DESC LIMIT 10"

# Transactions that never got an analysis:
$c exec postgres psql -U postgres -d anomaly_guard -c \
  "SELECT r.transaction_id FROM analysis_requests r LEFT JOIN analyses a USING (transaction_id) WHERE a.transaction_id IS NULL"
```

## Configuration

- **API:** `src/AnomalyGuard.Api/appsettings.json`, sections `Dapr`, `Analysis`, `Outbox` and `Preview` (worker app id, time limit). Override with environment variables, e.g. `Dapr__PubSubName`.
- **Worker:** environment variables in `infrastructure/compose.yaml` (`DAPR_HTTP_ENDPOINT`, `PUBSUB_NAME`, `PUBLISH_TIMEOUT_SECONDS`).
- **Dapr:** `infrastructure/dapr/components`: the broker (`pubsub.yaml`), subscriptions, retries of deliveries (`resiliency.yaml`) and of calls to the worker (`worker-invocation.yaml`); `infrastructure/dapr/config`, one file per sidecar (`api.yaml`, `worker.yaml`): where it sends its spans, and who may invoke its app; `infrastructure/dapr/sentry`: the sidecars' certificate authority, whose certificates `scripts/dapr_certs.py` creates in `infrastructure/dapr/certs` (git-ignored).
- **Tracing in the apps:** the standard OpenTelemetry variables in `infrastructure/compose.yaml` (`OTEL_SERVICE_NAME`, `OTEL_EXPORTER_OTLP_ENDPOINT`). Without them, e.g. in the tests or with `dotnet run`, nothing is collected.

Invalid settings stop the app at startup. The pub/sub name `eventbus` must be the same everywhere.

## Design notes

- **Context snapshot.** Each transaction stores a snapshot of the account's earlier activity (counts over 5 minutes, 1 hour and 24 hours, today's spending, time since the last transaction, new merchant or not). It never changes and is the model's input.
- **Outbox.** The analysis request is saved as an outbox message in the same database transaction as the transaction itself, so a registered transaction can no longer lose its request, whatever happens to the sidecar. A background dispatcher publishes it (every second; `FOR UPDATE SKIP LOCKED`, so several API instances can run it). A message that fails waits 5 s, then twice as long after each further failure (up to 1 minute), and moves behind the other messages, so it cannot block them. Dapr's own outbox only works with its state store API, not with EF Core, so this one is written by hand. Published messages are kept for 7 days (`Outbox:Cleanup:RetainPublishedFor`), to look up what was sent, then deleted by a cleanup that runs every hour, 1,000 at a time (`Outbox:Cleanup:BatchSize`), so a large backlog never becomes one long statement; the request itself stays in `analysis_requests`. Unsent messages are never deleted.
- **Pinned request.** The profile version and model are chosen when the transaction is registered and stored with it. A repeated request is analysed the same way, even if a newer profile version or a different model setting has taken over in the meantime.
- **Delivered at least once**, within the 7 days Redis keeps a message (see Known limitations). Messages can arrive twice. The API stores the first result and acknowledges the rest, so each transaction has at most one analysis. Messages that can never be processed are rejected (`DROP`) instead of retried: unreadable ones, results that do not match their request, and requests with values the API never sends (e.g. a negative amount or an unknown context version).
- **Retries and dead letters.** A failed delivery is retried every 5 s, up to 10 times or 60 s in total, whichever comes first (`resiliency.yaml`). After that, or when rejected, the message goes to `<topic>.deadletter`. Dapr does none of this by default: without the policy, a failed delivery was simply lost. The API subscribes to both dead-letter topics and records each message in `dead_letters`, as delivered; the CloudEvent still names the original topic. Those subscriptions take the raw payload (`rawPayload`), since a dead letter is often a message whose envelope could not be read: without it, the sidecar failed to read such a message again and never delivered it. The API unwraps the sidecar's own envelope (`data_base64`) and stores a NUL character, which PostgreSQL's text cannot hold, as U+FFFD. A dead letter whose identity cannot be read is recorded under the topic it was published to, without an id, and told apart by its bytes. Without that, Dapr moved them there and nothing read them. Dead letters are kept for 30 days (`DeadLetters:RetainFor`), then deleted by an hourly cleanup, 1,000 at a time, like the sent outbox messages.
- **Preview.** Request/response through Dapr Service Invocation: the caller waits, and a failure is the caller's problem right away. Nothing is stored or queued, so a preview the worker could not answer is simply gone (unlike a transaction's request, which waits in the outbox or in Redis). Dapr limits the call (`worker-invocation.yaml`: 1 s per attempt, one retry for a timeout, no connection or a 5xx, then a circuit breaker, one per method; the API sends the request with its `Content-Length`, since Dapr 1.19 did not retry a body without one after a 5xx); without that policy it waited for a hung worker indefinitely (still nothing after 90 s). The API's own limit (3 s, then 504) stays as a safety net. The policy has a file of its own: Dapr 1.19 silently ignored a second Resiliency in the same file. A missing feature is a 400, not a `false` or `0` (only `profile` may be left out: cold start), and an answer the API cannot use, e.g. a score that is not a finite number, is a 503.
- **Amounts** have at most two decimal places and are never rounded; `1.234` returns `400`. The profile's median and average follow the same rule and range. Between the services they travel as decimal strings (`"5400.00"`): Python reads a JSON number as a float, which keeps only about 15 digits (`9999999999999999.99` would arrive as `10000000000000000`). The worker accepts money only as such a string.
- **Timestamps** in requests must be a complete RFC 3339 date-time with an offset (`Z` or e.g. `+01:00`); without one, `occurredAt` returns `400`. Read in the server's time zone, the same request would mean another moment on another machine. They are cut to whole microseconds, as PostgreSQL stores them. Two transactions of an account in the same microsecond count as simultaneous, so neither is in the other's history.
- **Scoring.** `rules-v0` counts how many of four rules fire; two or more mean an anomaly. The score is a count, not a probability.
- **Topic scopes.** Through the `eventbus` component each app may publish only its own topic: the API the requests, the worker the results (`publishingScopes` and `subscriptionScopes` in `pubsub.yaml`). The sidecar refuses anything else with 403; e.g. the `anomaly-api` sidecar rejects a publish to `transaction.analyzed.v1`. That is all the scopes enforce: code that reaches Redis without the sidecar is not stopped by them. A subscriber's sidecar publishes rejected messages to the dead-letter topic itself, so that topic belongs to the subscriber's scope too: left out, the rejected message was redelivered over and over instead of being moved.
- **App health check.** The API's sidecar probes `/healthz` every 3 s, and the API checks its database there. After 2 failures in a row Dapr stops delivering messages to the API until a probe succeeds again, so results wait in Redis while the database is down. Measured with the database down for over a minute: with the check, the result was stored once the database was back; without it, it went to the dead-letter topic after the minute of retries. The cost, also measured: the first message after the API recovers is delayed by the `processingTimeout` (60 s), the ones after it are not. Once, a message right after the API's sidecar had started was delayed the same way; it did not recur in later tries. The worker has no health check: nothing it depends on can be down without it, and the same delay would follow every pause of the worker.
- **Broker durability.** Once the outbox has handed a message to Dapr, keeping it is the broker's job. Redis appends every write to a file on a volume. Measured: in the test, a request waiting in Redis survived a killed Redis process, and a new container; without the file, `kill -9` rolled Redis back to its last snapshot. That is no guarantee: with `appendfsync everysec`, while a flush to disk is still running Redis may hold new writes in its own memory for up to about 2 s and acknowledge them meanwhile, so a killed process can lose them, a request the outbox has already marked as sent among them, and more readily on a slow disk. A crash of the host or a power cut can lose about the last second as well. `appendfsync always` closes both at a cost in throughput; this demo keeps `everysec`. Redis Streams remove messages by age, not when they are acknowledged (see Known limitations). The sidecars restart by themselves (`restart: unless-stopped`): one that starts while Redis is down exits with a fatal error.
- **mTLS and access control.** Sentry, Dapr's certificate authority, gives each sidecar a certificate for its app id, and Service Invocation between the sidecars uses mTLS. On top of it, each sidecar refuses every invocation of its app unless allowed: the worker's (`worker.yaml`) answers the API, and only for `POST /analyze/preview`; the API's (`api.yaml`) answers nobody. Each sidecar has a file of its own because Dapr checks the rules on the receiving side: with one shared file, the exception for the worker held for the API's sidecar too. Measured: a sidecar without mTLS cannot connect to the worker's at all; one with a certificate but another app id gets 403, and so does the API's sidecar for any other method of the worker. A refusal is not retried, but Dapr's own retries between the sidecars make repeated refusals open the circuit breaker of that method, which then answers 500 for a while; the preview keeps working. mTLS alone authorizes nothing: before the access control, a sidecar with any app id got the worker's answer. In Compose this is wired by hand (Sentry, its certificates, flags on the sidecars); on Kubernetes, installing Dapr does it.
- **Calls from the sidecar.** The API's event endpoint is reachable on the API's port like any other, so anyone could post a forged result there. Each sidecar sends a shared token (`APP_API_TOKEN` in `compose.yaml`) in the `dapr-api-token` header with every call to its app, and the apps reject calls without it (401). Dapr only sends the token; checking it is the app's job. The public endpoints need no token.

## Known limitations

- The outbox publishes at least once: if the API dies between publishing and marking a message as sent, it is sent again (harmless, consumers are idempotent). There is no ordering guarantee.
- The tenant comes from a plain header, and the public endpoints have no authentication. Not secure; demo only.
- Retries stop after about a minute. Dead letters are recorded, but nothing processes them again, and they are deleted from `dead_letters` after 30 days.
- Messages stay in Redis Streams for 7 days (`streamTTL` in `pubsub.yaml`), the dead-letter streams included. Only their age counts, not whether they were read, so an outage longer than that, or a stack stopped for longer, can lose what was waiting: requests while the worker is down, results and dead letters not yet recorded while the API or its database is. Nothing retries or records such a loss, and nothing sends the request again. The transaction stays, but its `analysis` remains `null`, as if it were still on its way. 7 days is when a message may go, not when it will: old ones are removed when the next one is published to the same stream, and in whole blocks, so a quiet stream keeps them for longer.
- A transaction arriving late does not update contexts already stored.
- An account without a profile can never be flagged as an anomaly: only the velocity rule works without one, and an anomaly needs two rules.
- In self-hosted mode Sentry signs a certificate for any app id it is asked for. The access control therefore stops callers without a certificate or with another app id, not one that claims to be `anomaly-api` (measured: it got the worker's answer). On Kubernetes, Sentry checks the pod's service account.
- **One currency per account is assumed.** Profile statistics have no currency, so an account paying in several currencies would be compared with a mixed baseline. Amounts are not converted; normalising them (e.g. to USD) or keeping statistics per currency is left for later.

## Tests

```bash
dotnet test                                  # needs Docker (Testcontainers), not the compose stack
cd src/anomaly-worker && uv run pytest       # needs uv
```

Message examples shared by both test suites are in `tests/contracts`. Both suites replace the Dapr sidecar with fakes, so they do not prove that the services talk to each other. That is what the end-to-end test does, against the real stack:

```bash
python3 tests/e2e/run_e2e.py           # needs Docker; add --keep to leave the stack running
```

It starts its own Compose project (`anomaly-guard-e2e`, fresh database, API on port 5262), so a running demo and its data are not touched. Scenarios: messages older than the retention are removed from Redis and newer ones are kept; the preview answers and stores nothing; a transaction gets exactly one analysis; its registration, the outbox, both sidecars, the worker and the stored result form one trace in Jaeger; a result posted to the API without the sidecar's token is rejected; the worker's sidecar refuses to publish a request, and a request the worker rejects still reaches the dead-letter topic; with the worker and its sidecar stopped the preview fails within its time limit while the request waits in Redis and is analysed once they are back; a preview the worker fails once with 503 is retried by the API's sidecar and succeeds; with the worker hung, the API's sidecar ends the preview in about 2 s and then fails it at once (circuit breaker); with the database down the API reports itself unhealthy and its sidecar stops delivering; a request waiting in Redis survives `kill -9` of Redis; messages rejected on both topics are recorded in `dead_letters`, also when their envelope is not even JSON; only the API may invoke the worker, and only for the preview; a duplicated result is acknowledged and still leaves one analysis. CI runs it in its own job.

## License

[MIT](LICENSE).
