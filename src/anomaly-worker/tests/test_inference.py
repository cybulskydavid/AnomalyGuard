from decimal import Decimal

from app.contracts import ContextData, ProfileData
from app.inference import Features, predict


def context(*, last5=0, last24=1, new_merchant=False) -> ContextData:
    return ContextData(
        schema_version=1,
        transactions_last5_minutes=last5,
        transactions_last_hour=last5,
        transactions_last24_hours=last24,
        amount_spent_today_same_currency=Decimal("0"),
        minutes_since_last_transaction=60.0,
        is_new_merchant=new_merchant,
        calculated_at="2026-11-15T10:00:01Z",
    )


PROFILE = ProfileData(
    profile_id="77777777-7777-4777-8777-777777777777",
    version=1,
    median_amount=Decimal("120"),
    average_amount=Decimal("150"),
    average_daily_transactions=3.2,
)


def test_typical_transaction_is_normal():
    prediction = predict(Features(Decimal("100.00"), context(), PROFILE))

    assert not prediction.is_anomaly
    assert prediction.score == 0
    assert prediction.model_version == "rules-v0"


def test_one_rule_is_not_enough():
    prediction = predict(Features(Decimal("100.00"), context(last5=3), PROFILE))

    assert not prediction.is_anomaly
    assert prediction.score == 1


def test_large_first_payment_to_a_new_merchant_is_an_anomaly():
    prediction = predict(Features(Decimal("5400.00"), context(new_merchant=True), PROFILE))

    assert prediction.is_anomaly
    assert prediction.score == 2
    assert len(prediction.reasons) == 2


def test_cold_start_uses_only_rules_without_a_baseline():
    # Without a profile there is no "usual" amount, so even a large amount fires nothing on its own.
    prediction = predict(Features(Decimal("5400.00"), context(last5=3, last24=50, new_merchant=True), None))

    assert not prediction.is_anomaly
    assert prediction.score == 1


def test_rules_compare_with_the_profile_exactly():
    at_limit = predict(Features(Decimal("600.00"), context(), PROFILE))  # exactly 5x the median
    above = predict(Features(Decimal("600.01"), context(), PROFILE))

    assert at_limit.score == 0
    assert above.score == 1
