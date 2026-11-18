"""OpenTelemetry tracing, exported over OTLP/HTTP when OTEL_EXPORTER_OTLP_ENDPOINT is set.

Compose sets it, with OTEL_SERVICE_NAME; the SDK reads both itself. Without it nothing is collected, e.g.
in the tests. No trace context is handled by hand here: the FastAPI instrumentation continues the trace
the sidecar delivers in the traceparent header, and the httpx instrumentation passes it on when the
result is published, so the request and its result end up in one trace.
"""

import os

from fastapi import FastAPI
from opentelemetry import trace
from opentelemetry.exporter.otlp.proto.http.trace_exporter import OTLPSpanExporter
from opentelemetry.instrumentation.fastapi import FastAPIInstrumentor
from opentelemetry.instrumentation.httpx import HTTPXClientInstrumentor
from opentelemetry.sdk.trace import TracerProvider
from opentelemetry.sdk.trace.export import BatchSpanProcessor

# Not traced: the health check, and the sidecar's calls at startup to /dapr/config and /dapr/subscribe,
# which the worker does not have (404; the subscriptions are declared in YAML). Regular expressions,
# searched in the URL.
EXCLUDED_URLS = "/healthz,/dapr/"


def configure_tracing(app: FastAPI) -> None:
    if not os.environ.get("OTEL_EXPORTER_OTLP_ENDPOINT"):
        return

    provider = TracerProvider()  # service.name from OTEL_SERVICE_NAME
    provider.add_span_processor(BatchSpanProcessor(OTLPSpanExporter()))  # endpoint + /v1/traces
    trace.set_tracer_provider(provider)

    instrument_app(app, provider)
    HTTPXClientInstrumentor().instrument(tracer_provider=provider)


def instrument_app(app: FastAPI, provider: TracerProvider) -> None:
    """Traces the requests the app serves; separate so the tests can use their own provider."""
    # "send"/"receive" would add a span for every ASGI message of a request; the request span is enough.
    FastAPIInstrumentor.instrument_app(
        app, tracer_provider=provider, excluded_urls=EXCLUDED_URLS, exclude_spans=["send", "receive"]
    )
