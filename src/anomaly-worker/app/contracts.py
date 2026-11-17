"""Pub/Sub message contracts, version 1.

These models are the wire format shared with the .NET API (camelCase JSON). Golden examples live in
tests/contracts at the repository root and are checked by the tests on both sides.
"""

from datetime import datetime
from decimal import Decimal
from typing import Literal
from uuid import UUID

from pydantic import BaseModel, ConfigDict
from pydantic.alias_generators import to_camel

ANALYSIS_REQUESTED_TOPIC = "transaction.analysis-requested.v1"
TRANSACTION_ANALYZED_TOPIC = "transaction.analyzed.v1"


class Contract(BaseModel):
    # Unknown fields are ignored, so the API can add optional fields without breaking the worker.
    model_config = ConfigDict(alias_generator=to_camel, populate_by_name=True, frozen=True, extra="ignore")


class TransactionData(Contract):
    amount: Decimal
    currency: str
    merchant_id: str
    merchant_category: str | None = None
    occurred_at: datetime


class ContextData(Contract):
    schema_version: int
    transactions_last5_minutes: int
    transactions_last_hour: int
    transactions_last24_hours: int
    amount_spent_today_same_currency: Decimal
    minutes_since_last_transaction: float | None
    is_new_merchant: bool
    calculated_at: datetime


class ProfileData(Contract):
    profile_id: UUID
    version: int
    median_amount: Decimal
    average_amount: Decimal
    average_daily_transactions: float


class AnalysisRequestedV1(Contract):
    """Everything needed for one analysis; the worker never reads a database or picks a profile."""

    event_id: UUID
    schema_version: Literal[1]
    analysis_id: UUID
    tenant_id: UUID
    customer_id: UUID
    account_id: UUID
    transaction_id: UUID
    transaction: TransactionData
    transaction_context: ContextData
    behavioral_profile: ProfileData | None  # None: cold start, the account has no profile yet
    profile_was_stale: bool
    feature_schema_version: int
    requested_model_version: str


class ResultData(Contract):
    is_anomaly: bool
    anomaly_score: float
    model_version: str
    feature_schema_version: int
    analyzed_at: datetime


class TransactionAnalyzedV1(Contract):
    event_id: UUID
    schema_version: Literal[1] = 1
    analysis_id: UUID
    tenant_id: UUID
    transaction_id: UUID
    behavioral_profile_id: UUID | None
    result: ResultData
