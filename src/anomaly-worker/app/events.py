"""Pub/Sub adapter: Dapr delivers transaction.analysis-requested.v1 here as a CloudEvent.

The subscription that routes the topic to this app is declared in
infrastructure/dapr/components/subscriptions.yaml. The response body tells Dapr what to do with the
message: SUCCESS removes it, RETRY redelivers it later, DROP discards it (to the dead-letter topic).
"""

import logging
from decimal import DecimalException
from uuid import uuid4

from fastapi import APIRouter, Depends, Request
from pydantic import ValidationError

from app.contracts import (
    ANALYSIS_REQUESTED_TOPIC,
    AnalysisRequestedV1,
    ResultData,
    TransactionAnalyzedV1,
)
from app.inference import (
    FEATURE_SCHEMA_VERSION,
    MODEL_VERSION,
    Baseline,
    Features,
    predict,
)
from app.json_body import ExactJsonRoute
from app.publisher import PublishError
from app.sidecar_auth import require_sidecar

logger = logging.getLogger("anomaly_worker.events")
# Numbers read exactly (app.json_body); only the sidecar may call (app.sidecar_auth).
router = APIRouter(route_class=ExactJsonRoute, dependencies=[Depends(require_sidecar)])

SUCCESS = {"status": "SUCCESS"}
RETRY = {"status": "RETRY"}
DROP = {"status": "DROP"}


def features_of(message: AnalysisRequestedV1) -> Features:
    context, profile = message.transaction_context, message.behavioral_profile
    return Features(
        amount=message.transaction.amount,
        transactions_last5_minutes=context.transactions_last5_minutes,
        transactions_last24_hours=context.transactions_last24_hours,
        is_new_merchant=context.is_new_merchant,
        baseline=None if profile is None else Baseline(profile.median_amount, profile.average_daily_transactions),
    )


@router.post("/events/analysis-requested")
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

    if message.requested_model_version != MODEL_VERSION or message.feature_schema_version != FEATURE_SCHEMA_VERSION:
        logger.warning(
            "Dropping analysis %s: model %s with feature schema %s is not served here",
            message.analysis_id,
            message.requested_model_version,
            message.feature_schema_version,
        )
        return DROP

    try:
        prediction = predict(features_of(message))
    except DecimalException as error:
        # Valid by the contract, but beyond what Decimal arithmetic can hold (a median with a million digits
        # overflows when the rules multiply it). Like an unreadable body, it would fail with a 500 on every
        # redelivery.
        logger.warning(
            "Dropping analysis %s: its amounts cannot be scored (%s)", message.analysis_id, type(error).__name__
        )
        return DROP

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
            analyzed_at=request.app.state.clock(),
        ),
    )

    # The request is acknowledged only after the result has been handed over. If the worker dies in
    # between, the request is redelivered and the result published again; the API deduplicates it by
    # analysisId.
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
