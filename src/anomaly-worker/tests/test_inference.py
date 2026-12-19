from decimal import Decimal

from app.inference import Baseline, Features, Prediction, predict

BASELINE = Baseline(median_amount=Decimal("120"), average_daily_transactions=3.2)


def features(amount="100.00", *, last5=0, last24=1, new_merchant=False, baseline=BASELINE) -> Features:
    return Features(Decimal(amount), last5, last24, new_merchant, baseline)


def fired(prediction: Prediction) -> list[str]:
    """Names of the rules that fired: the part of each reason before the colon."""
    return [reason.split(":")[0] for reason in prediction.reasons]


def test_typical_transaction_is_normal():
    prediction = predict(features())

    assert not prediction.is_anomaly
    assert prediction.score == 0
    assert prediction.model_version == "rules-v0"


def test_one_rule_is_not_enough():
    prediction = predict(features(last5=3))

    assert not prediction.is_anomaly
    assert prediction.score == 1


def test_large_first_payment_to_a_new_merchant_is_an_anomaly():
    prediction = predict(features("5400.00", new_merchant=True))

    assert prediction.is_anomaly
    assert prediction.score == 2
    assert len(prediction.reasons) == 2


def test_cold_start_uses_only_rules_without_a_baseline():
    # Without a profile there is no "usual" amount, so even a large amount fires nothing on its own.
    prediction = predict(features("5400.00", last5=3, last24=50, new_merchant=True, baseline=None))

    assert not prediction.is_anomaly
    assert prediction.score == 1


def test_rules_compare_with_the_profile_exactly():
    at_limit = predict(features("600.00"))  # exactly 5x the median
    above = predict(features("600.01"))

    assert at_limit.score == 0
    assert above.score == 1


def test_velocity_fires_from_three_transactions_in_5_minutes():
    assert fired(predict(features(last5=2))) == []
    assert fired(predict(features(last5=3))) == ["velocity"]


def test_first_payment_to_a_merchant_fires_above_twice_the_median():
    assert fired(predict(features("240.00", new_merchant=True))) == []
    assert fired(predict(features("240.01", new_merchant=True))) == ["merchant"]


def test_frequency_fires_above_three_times_the_daily_average():
    # 3 x 3.2 = 9.6
    assert fired(predict(features(last24=9))) == []
    assert fired(predict(features(last24=10))) == ["frequency"]


def test_daily_average_below_one_counts_as_one():
    # Otherwise a rarely used account would fire on its second transaction in 24 hours.
    rarely_used = Baseline(median_amount=Decimal("120"), average_daily_transactions=0.1)

    assert fired(predict(features(last24=3, baseline=rarely_used))) == []
    assert fired(predict(features(last24=4, baseline=rarely_used))) == ["frequency"]
