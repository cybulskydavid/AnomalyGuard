# Message contracts

Golden examples of the two Pub/Sub messages. Both the .NET tests and the worker tests read these
files, so a field renamed on one side fails the build on that side.

- `analysis-requested.v1.json`: topic `transaction.analysis-requested.v1`, .NET API -> worker. The .NET
  test serialises a message and compares it with this file; the worker test parses it.
- `transaction-analyzed.v1.json`: topic `transaction.analyzed.v1`, worker -> .NET API. The worker test
  produces this message from the request above; the .NET test parses it.

Dapr wraps each message in a CloudEvents 1.0 envelope; these files are the `data` part.
