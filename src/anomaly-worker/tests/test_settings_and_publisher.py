import asyncio
import json

import httpx
import pytest

from app.contracts import TransactionAnalyzedV1
from app.publisher import DaprPublisher, PublishError
from app.settings import Settings
from tests.support import load_contract

RESULT = TransactionAnalyzedV1.model_validate(load_contract("transaction-analyzed.v1.json"))


def test_settings_come_from_the_environment(monkeypatch):
    monkeypatch.setenv("DAPR_HTTP_ENDPOINT", "http://localhost:3600")
    monkeypatch.setenv("PUBSUB_NAME", "other-bus")
    monkeypatch.setenv("PUBLISH_TIMEOUT_SECONDS", "2.5")

    assert Settings.from_env() == Settings("http://localhost:3600", "other-bus", 2.5)


def test_unset_variables_keep_the_defaults(monkeypatch):
    for name in ("DAPR_HTTP_ENDPOINT", "PUBSUB_NAME", "PUBLISH_TIMEOUT_SECONDS"):
        monkeypatch.delenv(name, raising=False)

    assert Settings.from_env() == Settings()


@pytest.mark.parametrize(
    ("name", "value"),
    [
        ("DAPR_HTTP_ENDPOINT", "localhost:3500"),
        ("PUBSUB_NAME", " "),
        ("PUBLISH_TIMEOUT_SECONDS", "0"),
        ("PUBLISH_TIMEOUT_SECONDS", "nan"),
        ("PUBLISH_TIMEOUT_SECONDS", "inf"),
    ],
)
def test_invalid_setting_fails_at_startup(monkeypatch, name, value):
    monkeypatch.setenv(name, value)

    with pytest.raises(ValueError):
        Settings.from_env()


def test_invalid_setting_passed_in_code_fails_too():
    with pytest.raises(ValueError, match="PUBLISH_TIMEOUT_SECONDS"):
        Settings(publish_timeout_seconds=float("nan"))


def publish_with(handler) -> None:
    publisher = DaprPublisher(Settings(pubsub_name="configured-bus"), transport=httpx.MockTransport(handler))
    asyncio.run(publisher.publish(RESULT))


def test_publishes_json_to_the_configured_component_and_contract_topic():
    requests: list[httpx.Request] = []

    def sidecar(request: httpx.Request) -> httpx.Response:
        requests.append(request)
        return httpx.Response(204)

    publish_with(sidecar)

    [request] = requests
    assert request.method == "POST"
    assert str(request.url) == "http://localhost:3500/v1.0/publish/configured-bus/transaction.analyzed.v1"
    assert request.headers["content-type"] == "application/json"
    assert json.loads(request.content)["analysisId"] == "22222222-2222-4222-8222-222222222222"


def test_rejection_by_the_sidecar_is_reported():
    with pytest.raises(PublishError):
        publish_with(lambda request: httpx.Response(500, text="broker down"))


def test_unreachable_sidecar_is_reported():
    def refuse(request: httpx.Request) -> httpx.Response:
        raise httpx.ConnectError("Connection refused", request=request)

    with pytest.raises(PublishError):
        publish_with(refuse)
