"""HTTP entry point of the worker. Dapr delivers Pub/Sub messages here as CloudEvents.

The subscription that routes `transaction.analysis-requested.v1` to this app is declared in
infrastructure/dapr/components/subscriptions.yaml. The response body tells Dapr what to do with the
message: SUCCESS removes it, RETRY redelivers it later, DROP discards it.
"""

import logging
from collections.abc import Callable
from contextlib import asynccontextmanager
from datetime import UTC, datetime
from uuid import uuid4

from fastapi import FastAPI, Request
from pydantic import ValidationError

from app.contracts import (
    ANALYSIS_REQUESTED_TOPIC,
    AnalysisRequestedV1,
    ResultData,
    TransactionAnalyzedV1,
)
from app.inference import FEATURE_SCHEMA_VERSION, MODEL_VERSION, Features, predict
from app.publisher import DaprPublisher, Publisher, PublishError
from app.settings import Settings

logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(name)s: %(message)s")
logger = logging.getLogger("anomaly_worker")

SUCCESS = {"status": "SUCCESS"}
RETRY = {"status": "RETRY"}
DROP = {"status": "DROP"}


def create_app(
    publisher: Publisher | None = None,
    clock: Callable[[], datetime] = lambda: datetime.now(UTC),
) -> FastAPI:
    """Builds the app; tests pass a fake publisher and a fixed clock."""

    @asynccontextmanager
    async def lifespan(app: FastAPI):
        owned = DaprPublisher(Settings.from_env()) if publisher is None else None
        app.state.publisher = publisher or owned
        yield
        if owned is not None:
            await owned.aclose()

    app = FastAPI(title="anomaly-worker", lifespan=lifespan)

    @app.get("/healthz")
    async def health() -> dict:
        return {"status": "ok"}

    @app.post("/events/analysis-requested")
    async def analysis_requested(request: Request) -> dict:
        # A message that cannot be read now will never be readable: drop it instead of letting Dapr
        # redeliver it forever.
        try:
            cloud_event = await request.json()
            data = cloud_event.get("data") if isinstance(cloud_event, dict) else None
            message = AnalysisRequestedV1.model_validate(data)
        except (ValueError, ValidationError) as error:  # invalid JSON is a ValueError too
            logger.warning("Dropping an unreadable %s message: %s", ANALYSIS_REQUESTED_TOPIC, error)
            return DROP

        if (
            message.requested_model_version != MODEL_VERSION
            or message.feature_schema_version != FEATURE_SCHEMA_VERSION
        ):
            logger.warning(
                "Dropping analysis %s: model %s with feature schema %s is not served here",
                message.analysis_id,
                message.requested_model_version,
                message.feature_schema_version,
            )
            return DROP

        prediction = predict(
            Features(
                amount=message.transaction.amount,
                context=message.transaction_context,
                profile=message.behavioral_profile,
            )
        )

        result = TransactionAnalyzedV1(
            event_id=uuid4(),
            analysis_id=message.analysis_id,  # the same id on every redelivery
            tenant_id=message.tenant_id,
            transaction_id=message.transaction_id,
            behavioral_profile_id=message.behavioral_profile.profile_id if message.behavioral_profile else None,
            result=ResultData(
                is_anomaly=prediction.is_anomaly,
                anomaly_score=prediction.score,
                model_version=prediction.model_version,
                feature_schema_version=message.feature_schema_version,
                analyzed_at=clock(),
            ),
        )

        # The request is acknowledged only after the result has been handed over. If the worker dies
        # in between, the request is redelivered and the result published again; the API deduplicates
        # it by analysisId.
        try:
            await request.app.state.publisher.publish(result)
        except PublishError as error:
            logger.error("Analysis %s not published, asking Dapr to retry: %s", message.analysis_id, error)
            return RETRY

        logger.info(
            "Analysis %s of transaction %s: anomaly=%s score=%s reasons=%s",
            message.analysis_id,
            message.transaction_id,
            prediction.is_anomaly,
            prediction.score,
            list(prediction.reasons) or "none",
        )
        return SUCCESS

    return app


app = create_app()
