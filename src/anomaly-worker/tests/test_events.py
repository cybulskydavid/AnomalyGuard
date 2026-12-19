import pytest

from tests.support import cloud_event, load_contract

ROUTE = "/events/analysis-requested"


def assert_delivery(response, status: str) -> None:
    """Dapr reads both: the HTTP status (anything but 2xx means retry) and the status in the body."""
    assert response.status_code == 200
    assert response.json() == {"status": status}


def test_result_of_the_contract_request_matches_the_contract_result(client, publisher, request_message):
    assert_delivery(client.post(ROUTE, json=cloud_event(request_message)), "SUCCESS")

    [published] = publisher.published
    actual = published.model_dump(mode="json", by_alias=True)
    expected = load_contract("transaction-analyzed.v1.json")
    # eventId identifies one publication and is new every time.
    assert {**actual, "eventId": None} == {**expected, "eventId": None}


def test_cold_start_result_has_no_profile(client, publisher, request_message):
    request_message["behavioralProfile"] = None

    assert_delivery(client.post(ROUTE, json=cloud_event(request_message)), "SUCCESS")
    assert publisher.published[0].behavioral_profile_id is None


def test_redelivered_request_is_analysed_again_with_the_same_analysis_id(client, publisher, request_message):
    # The worker keeps no state; the API recognises the duplicate result by analysisId.
    for _ in range(2):
        assert_delivery(client.post(ROUTE, json=cloud_event(request_message)), "SUCCESS")

    assert {str(m.analysis_id) for m in publisher.published} == {request_message["analysisId"]}
    assert len(publisher.published) == 2


def test_failed_publish_asks_dapr_to_retry(client, publisher, request_message):
    publisher.fail = True

    assert_delivery(client.post(ROUTE, json=cloud_event(request_message)), "RETRY")


@pytest.mark.parametrize(
    "change",
    [
        pytest.param(lambda m: m.update(requestedModelVersion="rules-v9"), id="unknown model"),
        pytest.param(lambda m: m.update(featureSchemaVersion=2), id="unknown feature schema"),
        pytest.param(lambda m: m.update(schemaVersion=2), id="unknown message schema"),
        pytest.param(lambda m: m.pop("transactionContext"), id="missing field"),
        pytest.param(lambda m: m["transaction"].update(amount="lots"), id="wrong type"),
        # Values the API never sends: scoring them would publish a result built on impossible data.
        pytest.param(lambda m: m["transactionContext"].update(schemaVersion=2), id="unknown context schema"),
        # Money as strings, as the API sends it: a JSON number is rejected before these constraints apply.
        pytest.param(lambda m: m["transaction"].update(amount="-1.00"), id="negative amount"),
        pytest.param(lambda m: m["transaction"].update(amount="0.00"), id="zero amount"),
        pytest.param(lambda m: m["transaction"].update(amount="1.234"), id="amount with 3 decimal places"),
        pytest.param(lambda m: m["transaction"].update(currency="pln"), id="currency not an ISO code"),
        pytest.param(lambda m: m["transactionContext"].update(transactionsLast5Minutes=-1), id="negative count"),
        pytest.param(lambda m: m["transactionContext"].update(transactionsLast5Minutes="3"), id="count as text"),
        pytest.param(
            lambda m: m["transactionContext"].update(transactionsLastHour=0), id="fewer in an hour than in 5 minutes"
        ),
        pytest.param(
            lambda m: m["transactionContext"].update(transactionsLast24Hours=0), id="fewer in 24 hours than in an hour"
        ),
        pytest.param(
            lambda m: m["transactionContext"].update(amountSpentTodaySameCurrency="-5.00"), id="negative daily sum"
        ),
        pytest.param(
            lambda m: m["transactionContext"].update(minutesSinceLastTransaction=-1), id="negative time since last"
        ),
        pytest.param(lambda m: m["behavioralProfile"].update(medianAmount="-120.00"), id="negative profile median"),
        pytest.param(lambda m: m["behavioralProfile"].update(version=0), id="profile version 0"),
        pytest.param(
            lambda m: m["behavioralProfile"].update(medianAmount="120.001"), id="median with 3 decimal places"
        ),
        pytest.param(
            lambda m: m["transactionContext"].update(amountSpentTodaySameCurrency="1.234"),
            id="daily sum with 3 decimal places",
        ),
        # Beyond the limit of the API the rules are no longer exact, and further on the product overflows.
        pytest.param(lambda m: m["transaction"].update(amount="10000000000000000.00"), id="amount above the limit"),
        pytest.param(
            lambda m: m["behavioralProfile"].update(medianAmount="10000000000000000.00"), id="median above the limit"
        ),
        pytest.param(
            lambda m: m["behavioralProfile"].update(medianAmount="9" * 1_000_000 + ".00"),
            id="median too large to score",
        ),
    ],
)
def test_message_that_can_never_be_processed_is_dropped(client, publisher, request_message, change):
    change(request_message)

    assert_delivery(client.post(ROUTE, json=cloud_event(request_message)), "DROP")
    assert publisher.published == []


def test_daily_sum_may_exceed_the_limit_of_one_amount(client, request_message):
    request_message["transactionContext"]["amountSpentTodaySameCurrency"] = "19999999999999999.98"

    assert_delivery(client.post(ROUTE, json=cloud_event(request_message)), "SUCCESS")


@pytest.mark.parametrize("body", [b"not json", b"[]", b'{"id": "no data"}'])
def test_unreadable_body_is_dropped(client, publisher, body):
    response = client.post(ROUTE, content=body, headers={"Content-Type": "application/cloudevents+json"})

    assert_delivery(response, "DROP")
    assert publisher.published == []
