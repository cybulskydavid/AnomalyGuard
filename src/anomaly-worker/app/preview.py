"""Service Invocation adapter: the API calls POST /analyze/preview through the Dapr sidecars.

Plain request/response: the caller waits for the answer. Nothing is stored or published, so calling it
twice is harmless. It uses the same scoring as the Pub/Sub adapter; only the transport differs. An
invalid body gets a 422 (app.errors).
"""

import logging
from decimal import DecimalException

from fastapi import APIRouter, Depends, HTTPException

from app.contracts import AnalysisPreviewRequest, AnalysisPreviewResponse
from app.inference import Baseline, Features, predict
from app.json_body import ExactJsonRoute
from app.sidecar_auth import require_sidecar

logger = logging.getLogger("anomaly_worker.preview")
# Numbers read exactly (app.json_body); only the sidecar may call (app.sidecar_auth).
router = APIRouter(route_class=ExactJsonRoute, dependencies=[Depends(require_sidecar)])


def features_of(request: AnalysisPreviewRequest) -> Features:
    profile = request.profile
    return Features(
        amount=request.amount,
        transactions_last5_minutes=request.transactions_last5_minutes,
        transactions_last24_hours=request.transactions_last24_hours,
        is_new_merchant=request.is_new_merchant,
        baseline=None if profile is None else Baseline(profile.median_amount, profile.average_daily_transactions),
    )


@router.post("/analyze/preview", response_model=AnalysisPreviewResponse)
async def analyze_preview(request: AnalysisPreviewRequest) -> AnalysisPreviewResponse:
    try:
        prediction = predict(features_of(request))
    except DecimalException as error:
        # Valid by the contract, but beyond what Decimal arithmetic can hold (see app.events). Sending it again
        # cannot help, and Dapr retries a 5xx but not a 4xx.
        logger.warning("Rejecting a preview: its amounts cannot be scored (%s)", type(error).__name__)
        raise HTTPException(status_code=422, detail="The amounts are too large to be scored.") from error

    logger.info("Preview: anomaly=%s score=%s", prediction.is_anomaly, prediction.score)
    return AnalysisPreviewResponse(
        is_anomaly=prediction.is_anomaly,
        score=prediction.score,
        model_version=prediction.model_version,
        reasons=list(prediction.reasons),
    )
