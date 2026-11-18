# Message contracts

Golden examples of the messages between the API and the worker. Both the .NET tests and the worker
tests read these files, so a field renamed on one side fails the build on that side.

- `analysis-requested.v1.json`: topic `transaction.analysis-requested.v1`, .NET API -> worker. The .NET
  test serialises a message and compares it with this file; the worker test parses it.
- `transaction-analyzed.v1.json`: topic `transaction.analyzed.v1`, worker -> .NET API. The worker test
  produces this message from the request above; the .NET test parses it.

Dapr wraps each Pub/Sub message in a CloudEvents 1.0 envelope; these files are the `data` part.

Money amounts are decimal strings (`"5400.00"`), never JSON numbers, so a reader that parses numbers as
binary floats cannot round them. Other numbers (counts, scores, averages) stay JSON numbers.

- `analysis-preview.request.json` / `analysis-preview.response.json`: synchronous `POST /analyze/preview`
  through Dapr Service Invocation, not an event. The request carries the same features as
  `analysis-requested.v1.json`, so the worker test can check that both transports score the same.
