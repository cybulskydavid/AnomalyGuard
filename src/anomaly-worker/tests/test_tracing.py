"""Which requests the worker traces, with spans recorded in memory instead of exported."""

from fastapi.testclient import TestClient
from opentelemetry.sdk.trace import TracerProvider
from opentelemetry.sdk.trace.export import SimpleSpanProcessor
from opentelemetry.sdk.trace.export.in_memory_span_exporter import InMemorySpanExporter

from app.main import create_app
from app.tracing import instrument_app
from tests.support import ANALYZED_AT, RecordingPublisher, load_contract


def test_only_real_requests_are_traced():
    exporter = InMemorySpanExporter()
    provider = TracerProvider()
    provider.add_span_processor(SimpleSpanProcessor(exporter))
    app = create_app(RecordingPublisher(), clock=lambda: ANALYZED_AT)
    instrument_app(app, provider)

    with TestClient(app) as client:
        # What the sidecar asks at startup, and the health check: not worth a trace each.
        assert client.get("/dapr/config").status_code == 404
        assert client.get("/dapr/subscribe").status_code == 404
        assert client.get("/healthz").status_code == 200
        assert client.post("/analyze/preview", json=load_contract("analysis-preview.request.json")).status_code == 200

    assert [span.name for span in exporter.get_finished_spans()] == ["POST /analyze/preview"]
