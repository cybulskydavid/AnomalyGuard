# AnomalyGuard

A demo for a talk about [Dapr](https://dapr.io): a .NET service registers account transactions and requests an analysis of each one for unusual behaviour. The goal is to show what Dapr provides and what the application still has to do itself. It is a simulation and does not detect real fraud.

## Status

| Part | Status |
|---|---|
| .NET API storing transactions in PostgreSQL | working |
| Dapr Pub/Sub: analysis request and result | planned |
| Python worker with scoring | planned |
| Dapr Service Invocation: synchronous preview | planned |

## Running

Needs Docker and the .NET 10 SDK.

```bash
# API and database in containers
docker compose -f infrastructure/compose.yaml up -d --build

# or only the database, with the API run locally
docker compose -f infrastructure/compose.yaml up -d postgres
dotnet run --project src/AnomalyGuard.Api --launch-profile http
```

The API listens on `http://localhost:5261` in both cases, so run only one of them. PostgreSQL is on host port `5433` (user and password `postgres`). In the `Development` environment the API applies migrations and inserts demo data at startup.

API reference: <http://localhost:5261/swagger>.

## Try it

Every request needs an `X-Tenant-Id` header; another tenant's data returns `404`. Demo data:

| | Tenant A | Tenant B |
|---|---|---|
| `X-Tenant-Id` | `33333333-3333-4333-8333-333333333333` | `33333333-3333-4333-8333-3333333333bb` |
| `accountId` | `55555555-5555-4555-8555-555555555555` | `55555555-5555-4555-8555-5555555555bb` |
| Behavioral profile | yes | none (cold start) |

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

The `Location` header of the `201` response points to `GET /transactions/{id}`.

## Design notes

- **Context snapshot.** A transaction is stored with a snapshot of the account's earlier history (counts over 5 minutes, 1 hour and 24 hours, amount spent that UTC day in the same currency, time since the last transaction, whether the merchant is new). It is calculated once, never changes, and is meant as the model's input.
- **Amounts** are never rounded: at most two decimal places for every currency, so `1.234` returns `400`. The `TransactionAmountTwoDecimalPlaces` migration refuses to run, and so stops the API at startup, if existing rows would need rounding.
- **Concurrency.** Registrations for one account run one at a time (a database transaction locking the account row), so each context includes everything registered before it.

## Known limitations

- The tenant comes from a plain header that any client can set: a demo simplification, not security.
- A transaction arriving late with an earlier `occurredAt` does not change contexts already stored. One with an identical `occurredAt` is not part of the history.
- Amounts in different currencies are not converted or summed.

## Tests

```bash
dotnet test
```

Integration tests run the real API against throwaway PostgreSQL containers (Testcontainers), so they need Docker but not the compose stack.
