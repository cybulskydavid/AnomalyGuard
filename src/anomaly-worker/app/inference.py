"""Scoring, independent of HTTP and messaging.

`rules-v0` is a handful of fixed rules standing in for a trained model, so the integration can be
shown without pretending to do machine learning. The score is the number of rules that fired: it
ranks transactions, but it is not a probability of fraud.
"""

from dataclasses import dataclass
from decimal import Decimal

from app.contracts import ContextData, ProfileData

MODEL_VERSION = "rules-v0"
FEATURE_SCHEMA_VERSION = 1

ANOMALY_THRESHOLD = 2  # at least this many rules must fire
VELOCITY_5_MINUTES = 3  # this many transactions in the 5 minutes before is a burst
SPIKE_FACTOR = Decimal(5)  # amount above 5x the profile's median
NEW_MERCHANT_FACTOR = Decimal(2)  # first payment to a merchant above 2x the median
DAILY_FACTOR = 3.0  # more than 3x the usual number of transactions in 24 hours


@dataclass(frozen=True)
class Features:
    """Model input, feature schema 1: the transaction, its context snapshot and the pinned profile."""

    amount: Decimal
    context: ContextData
    profile: ProfileData | None


@dataclass(frozen=True)
class Prediction:
    is_anomaly: bool
    score: float
    model_version: str
    reasons: tuple[str, ...]


def predict(features: Features) -> Prediction:
    """Applies the rules. Without a profile (cold start) only the rule that needs no baseline applies."""
    context, profile = features.context, features.profile
    reasons: list[str] = []

    if context.transactions_last5_minutes >= VELOCITY_5_MINUTES:
        reasons.append("velocity: burst of transactions in the last 5 minutes")

    if profile is not None:
        if features.amount > SPIKE_FACTOR * profile.median_amount:
            reasons.append("amount: far above the account's median")

        if context.is_new_merchant and features.amount > NEW_MERCHANT_FACTOR * profile.median_amount:
            reasons.append("merchant: large first payment to a new merchant")

        if context.transactions_last24_hours > DAILY_FACTOR * max(profile.average_daily_transactions, 1.0):
            reasons.append("frequency: many more transactions than usual in 24 hours")

    return Prediction(
        is_anomaly=len(reasons) >= ANOMALY_THRESHOLD,
        score=float(len(reasons)),
        model_version=MODEL_VERSION,
        reasons=tuple(reasons),
    )
