import json

import pytest

from tests.support import load_contract

ROUTE = "/analyze/preview"


def test_preview_of_the_contract_request_matches_the_contract_response(client):
    response = client.post(ROUTE, json=load_contract("analysis-preview.request.json"))

    assert response.status_code == 200
    assert response.json() == load_contract("analysis-preview.response.json")


def test_preview_scores_like_the_pub_sub_path(client):
    # Both contract examples describe the same transaction; the transports must not change the score.
    preview = client.post(ROUTE, json=load_contract("analysis-preview.request.json")).json()
    analyzed = load_contract("transaction-analyzed.v1.json")["result"]

    assert (preview["isAnomaly"], preview["score"]) == (analyzed["isAnomaly"], analyzed["anomalyScore"])


def test_preview_without_profile_is_scored_as_a_cold_start(client):
    request = load_contract("analysis-preview.request.json")
    del request["profile"]

    body = client.post(ROUTE, json=request).json()

    assert body["isAnomaly"] is False
    assert body["score"] == 1.0  # only the burst rule needs no baseline


def test_preview_stores_and_publishes_nothing(client, publisher):
    client.post(ROUTE, json=load_contract("analysis-preview.request.json"))

    assert publisher.published == []


@pytest.mark.parametrize(
    "change",
    [
        # Money as strings, as the API sends it: a JSON number is rejected before these constraints apply.
        pytest.param(lambda r: r.update(amount="-1.00"), id="negative amount"),
        pytest.param(lambda r: r.pop("currency"), id="missing currency"),
        pytest.param(lambda r: r.update(transactionsLast5Minutes=-1), id="negative count"),
        pytest.param(lambda r: r.update(transactionsLast5Minutes="3"), id="count as text"),
        pytest.param(lambda r: r.update(transactionsLast5Minutes=True), id="count as a boolean"),
        pytest.param(lambda r: r.update(transactionsLast24Hours=3), id="fewer in 24 hours than in 5 minutes"),
        pytest.param(lambda r: r["profile"].update(medianAmount="-1.00"), id="negative median"),
        pytest.param(lambda r: r["profile"].update(medianAmount="1.234"), id="median with 3 decimal places"),
    ],
)
def test_invalid_preview_request_is_rejected(client, change):
    request = load_contract("analysis-preview.request.json")
    change(request)

    assert client.post(ROUTE, json=request).status_code == 422


@pytest.mark.parametrize(
    ("field", "literal"),
    [
        # Each is valid JSON that cannot be written into an answer, or only very slowly.
        pytest.param("averageDailyTransactions", "1e5000", id="beyond a float"),
        pytest.param("averageDailyTransactions", "1" * 400 + ".5", id="beyond a float, without an exponent"),
        pytest.param("currency", r'"\ud800AB"', id="lone surrogate"),
    ],
)
def test_rejected_value_is_named_but_not_sent_back(client, field, literal):
    body = json.dumps(load_contract("analysis-preview.request.json"))
    original = {"averageDailyTransactions": "3.2", "currency": '"PLN"'}[field]
    assert body.count(f'"{field}": {original}') == 1
    body = body.replace(f'"{field}": {original}', f'"{field}": {literal}')

    response = client.post(ROUTE, content=body, headers={"Content-Type": "application/json"})

    assert response.status_code == 422
    (problem,) = response.json()["detail"]
    assert problem["loc"][-1] == field
    assert problem.keys() == {"type", "loc", "msg"}


@pytest.mark.parametrize(
    ("amount", "median"),
    [
        pytest.param("10000000000000000.00", "120.00", id="amount above the limit"),
        pytest.param("5400.00", "10000000000000000.00", id="median above the limit"),
        # Exactly 5x the median, but Decimal rounded the product down and the rule fired.
        pytest.param("5" + "0" * 26 + "10.05", "1" + "0" * 26 + "02.01", id="product rounded"),
        pytest.param("5400.00", "9" * 1_000_000 + ".00", id="product overflows Decimal"),
    ],
)
def test_amount_beyond_the_limit_of_the_api_is_rejected(client, amount, median):
    request = load_contract("analysis-preview.request.json")
    request["amount"], request["profile"]["medianAmount"] = amount, median

    assert client.post(ROUTE, json=request).status_code == 422


def test_rules_are_exact_at_the_largest_amounts(client):
    request = load_contract("analysis-preview.request.json")
    request.update(transactionsLast5Minutes=0, transactionsLast24Hours=0, isNewMerchant=False)
    request["amount"], request["profile"]["medianAmount"] = "9999999999999999.95", "1999999999999999.99"

    assert client.post(ROUTE, json=request).json()["score"] == 0  # exactly 5x the median

    request["amount"] = "9999999999999999.96"
    assert client.post(ROUTE, json=request).json()["score"] == 1
