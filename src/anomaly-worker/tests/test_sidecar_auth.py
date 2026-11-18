"""With APP_API_TOKEN set, the worker serves only calls that carry it: the ones from its own sidecar."""

import pytest
from fastapi.testclient import TestClient

from app.main import create_app
from app.settings import Settings
from tests.support import ANALYZED_AT, cloud_event, load_contract

TOKEN = "token-of-the-sidecar"


@pytest.fixture
def secured_client(publisher):
    app = create_app(publisher, clock=lambda: ANALYZED_AT, settings=Settings(app_api_token=TOKEN))
    with TestClient(app) as client:
        yield client


def post_both(client: TestClient, request_message: dict, headers: dict) -> tuple:
    delivery = client.post("/events/analysis-requested", json=cloud_event(request_message), headers=headers)
    preview = client.post("/analyze/preview", json=load_contract("analysis-preview.request.json"), headers=headers)
    return delivery, preview


@pytest.mark.parametrize("headers", [{}, {"dapr-api-token": "a guess"}], ids=["no token", "wrong token"])
def test_calls_without_the_sidecars_token_are_rejected(secured_client, publisher, request_message, headers):
    delivery, preview = post_both(secured_client, request_message, headers)

    assert (delivery.status_code, preview.status_code) == (401, 401)
    assert publisher.published == []


def test_calls_from_the_sidecar_are_served(secured_client, publisher, request_message):
    delivery, preview = post_both(secured_client, request_message, {"dapr-api-token": TOKEN})

    assert delivery.json() == {"status": "SUCCESS"}
    assert preview.status_code == 200
    assert len(publisher.published) == 1


def test_health_check_needs_no_token(secured_client):
    assert secured_client.get("/healthz").status_code == 200
