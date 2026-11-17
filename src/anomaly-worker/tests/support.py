"""Helpers shared by the tests; fixtures built on them live in conftest.py."""

import json
from datetime import UTC, datetime
from pathlib import Path

from app.contracts import TransactionAnalyzedV1
from app.publisher import PublishError

# Golden message examples shared with the .NET tests.
CONTRACTS = Path(__file__).resolve().parents[3] / "tests" / "contracts"
ANALYZED_AT = datetime(2026, 11, 15, 10, 0, 3, tzinfo=UTC)


def load_contract(name: str) -> dict:
    return json.loads((CONTRACTS / name).read_text())


def cloud_event(data) -> dict:
    """The envelope Dapr wraps a published message in."""
    return {
        "specversion": "1.0",
        "id": "c0ffee00-0000-4000-8000-000000000000",
        "type": "com.dapr.event.sent",
        "source": "anomaly-api",
        "topic": "transaction.analysis-requested.v1",
        "pubsubname": "eventbus",
        "datacontenttype": "application/json",
        "data": data,
    }


class RecordingPublisher:
    """Stands in for the Dapr sidecar."""

    def __init__(self) -> None:
        self.published: list[TransactionAnalyzedV1] = []
        self.fail = False

    async def publish(self, message: TransactionAnalyzedV1) -> None:
        if self.fail:
            raise PublishError("simulated sidecar outage")
        self.published.append(message)
