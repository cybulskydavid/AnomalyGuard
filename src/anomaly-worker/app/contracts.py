"""Message contracts shared with the .NET API (camelCase JSON).

Two kinds: the Pub/Sub messages (version 1) and the synchronous preview called through Dapr Service
Invocation. Golden examples live in tests/contracts at the repository root and are checked by the
tests on both sides.
"""

import re
from datetime import datetime
from decimal import Decimal
from typing import Annotated, Literal, Self
from uuid import UUID

from pydantic import BaseModel, BeforeValidator, ConfigDict, Field, model_validator
from pydantic.alias_generators import to_camel

ANALYSIS_REQUESTED_TOPIC = "transaction.analysis-requested.v1"
TRANSACTION_ANALYZED_TOPIC = "transaction.analyzed.v1"


class Contract(BaseModel):
    # Unknown fields are ignored, so the API can add optional fields without breaking the worker.
    model_config = ConfigDict(alias_generator=to_camel, populate_by_name=True, frozen=True, extra="ignore")


# The constraints repeat what the .NET API guarantees for the data it sends (see the domain model).
# A message that breaks them was not produced by that code, so it is rejected instead of scored.
# Strict: a count sent as text, as 3.0 or as true is a mistake of the sender, not a number.
Count = Annotated[int, Field(ge=0, strict=True)]

_DECIMAL_STRING = re.compile(r"-?[0-9]+(\.[0-9]+)?")


def _exact_money(value: object) -> object:
    """Money arrives as a decimal string, e.g. "5400.00", so no reader has to trust a binary float.

    A JSON number is rejected too, whatever it would be parsed into: the API writes strings, and the
    messages it wrote as numbers before the contract change are all gone (no unsent outbox message, no
    request waiting in Redis; checked when this was tightened).
    """
    if not isinstance(value, str) or not _DECIMAL_STRING.fullmatch(value):
        raise ValueError('money must be a plain decimal string such as "5400.00"')
    return value


Money = Annotated[Decimal, BeforeValidator(_exact_money)]
# Transaction.MaxAmount in the API; the profile statistics share it. The rules multiply these amounts, and up to
# this limit Decimal's 28 digits hold every product exactly; beyond it they round the limit of a rule.
MAX_AMOUNT = Decimal("9999999999999999.99")
# Every money value has at most two decimal places: payment amounts, sums and profile statistics alike.
PaymentAmount = Annotated[Money, Field(gt=0, le=MAX_AMOUNT, decimal_places=2)]
AmountStatistic = Annotated[Money, Field(ge=0, le=MAX_AMOUNT, decimal_places=2)]
AmountSum = Annotated[Money, Field(ge=0, decimal_places=2)]  # of several payments, so it may exceed the limit
CurrencyCode = Annotated[str, Field(pattern=r"^[A-Z]{3}$")]


def _check_windows(*counts: int) -> None:
    """Takes the counts from the shortest window to the longest: each window contains the ones before it."""
    if list(counts) != sorted(counts):
        raise ValueError("a transaction count cannot exceed the count of a longer window")


class TransactionData(Contract):
    amount: PaymentAmount
    currency: CurrencyCode
    merchant_id: str
    merchant_category: str | None = None
    occurred_at: datetime


class ContextData(Contract):
    schema_version: Literal[1]  # the snapshot fields below are version 1; a new version needs new code
    transactions_last5_minutes: Count
    transactions_last_hour: Count
    transactions_last24_hours: Count
    amount_spent_today_same_currency: AmountSum
    minutes_since_last_transaction: Annotated[float, Field(ge=0)] | None
    is_new_merchant: bool
    calculated_at: datetime

    @model_validator(mode="after")
    def check_windows(self) -> Self:
        _check_windows(self.transactions_last5_minutes, self.transactions_last_hour, self.transactions_last24_hours)
        return self


class ProfileData(Contract):
    profile_id: UUID
    version: Annotated[int, Field(ge=1)]
    median_amount: AmountStatistic
    average_amount: AmountStatistic
    average_daily_transactions: Annotated[float, Field(ge=0, allow_inf_nan=False)]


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


# Synchronous preview (POST /analyze/preview through Dapr Service Invocation). Not an event: nothing is
# stored or published; the caller gets the score of the features it sends.


class PreviewProfile(Contract):
    median_amount: AmountStatistic
    average_daily_transactions: Annotated[float, Field(ge=0, allow_inf_nan=False)]


class AnalysisPreviewRequest(Contract):
    """The features rules-v0 uses, supplied directly instead of being calculated from an account."""

    amount: PaymentAmount
    currency: CurrencyCode
    transactions_last5_minutes: Count
    transactions_last24_hours: Count
    is_new_merchant: bool
    profile: PreviewProfile | None = None  # None: score as a cold start

    @model_validator(mode="after")
    def check_windows(self) -> Self:
        _check_windows(self.transactions_last5_minutes, self.transactions_last24_hours)
        return self


class AnalysisPreviewResponse(Contract):
    is_anomaly: bool
    score: float
    model_version: str
    reasons: list[str]
