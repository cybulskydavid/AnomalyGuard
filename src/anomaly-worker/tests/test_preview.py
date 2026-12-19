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


def test_median_too_large_to_score_is_rejected(client):
    # Contract-valid, but 5x the median overflows Decimal: a 500 would make Dapr retry the call.
    request = load_contract("analysis-preview.request.json")
    request["profile"]["medianAmount"] = "9" * 1_000_000 + ".00"

    response = client.post(ROUTE, json=request)

    assert response.status_code == 422
    assert response.json() == {"detail": "The amounts are too large to be scored."}
