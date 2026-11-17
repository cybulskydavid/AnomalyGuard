"""Publishing through the local Dapr sidecar's HTTP API; the worker knows nothing about the broker."""

from typing import Protocol

import httpx

from app.contracts import TRANSACTION_ANALYZED_TOPIC, TransactionAnalyzedV1
from app.settings import Settings


class PublishError(Exception):
    """The sidecar could not be reached or did not accept the message."""


class Publisher(Protocol):
    async def publish(self, message: TransactionAnalyzedV1) -> None: ...


class DaprPublisher:
    def __init__(self, settings: Settings, transport: httpx.AsyncBaseTransport | None = None) -> None:
        self._pubsub_name = settings.pubsub_name
        self._client = httpx.AsyncClient(
            base_url=settings.dapr_http_endpoint,
            timeout=settings.publish_timeout_seconds,
            transport=transport,
        )

    async def publish(self, message: TransactionAnalyzedV1) -> None:
        try:
            # POST /v1.0/publish/{pubsub}/{topic}. The topic belongs to the versioned contract and stays in
            # code; the component name is configuration. Content-Type application/json makes the sidecar
            # store the payload as JSON in the CloudEvent.
            response = await self._client.post(
                f"/v1.0/publish/{self._pubsub_name}/{TRANSACTION_ANALYZED_TOPIC}",
                json=message.model_dump(mode="json", by_alias=True),
            )
        except httpx.HTTPError as error:
            raise PublishError(f"Dapr sidecar not reachable: {error}") from error

        # 204 means the broker accepted the message, not that the API has stored it.
        if response.status_code >= 300:
            raise PublishError(f"Dapr sidecar rejected the message: {response.status_code} {response.text}")

    async def aclose(self) -> None:
        await self._client.aclose()
