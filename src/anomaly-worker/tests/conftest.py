import pytest
from fastapi.testclient import TestClient

from app.main import create_app
from tests.support import ANALYZED_AT, RecordingPublisher, load_contract


@pytest.fixture
def publisher() -> RecordingPublisher:
    return RecordingPublisher()


@pytest.fixture
def client(publisher: RecordingPublisher):
    with TestClient(create_app(publisher, clock=lambda: ANALYZED_AT)) as test_client:
        yield test_client


@pytest.fixture
def request_message() -> dict:
    return load_contract("analysis-requested.v1.json")
