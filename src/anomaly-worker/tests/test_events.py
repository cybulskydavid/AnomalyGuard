import pytest

from tests.support import cloud_event, load_contract

ROUTE = "/events/analysis-requested"


def test_result_of_the_contract_request_matches_the_contract_result(client, publisher, request_message):
    response = client.post(ROUTE, json=cloud_event(request_message))

    assert response.json() == {"status": "SUCCESS"}
    [published] = publisher.published
    actual = published.model_dump(mode="json", by_alias=True)
    expected = load_contract("transaction-analyzed.v1.json")
    # eventId identifies one publication and is new every time.
    assert {**actual, "eventId": None} == {**expected, "eventId": None}


def test_cold_start_result_has_no_profile(client, publisher, request_message):
    request_message["behavioralProfile"] = None

    assert client.post(ROUTE, json=cloud_event(request_message)).json() == {"status": "SUCCESS"}
    assert publisher.published[0].behavioral_profile_id is None


def test_redelivered_request_is_analysed_again_with_the_same_analysis_id(client, publisher, request_message):
    # The worker keeps no state; the API recognises the duplicate result by analysisId.
    for _ in range(2):
        assert client.post(ROUTE, json=cloud_event(request_message)).json() == {"status": "SUCCESS"}

    assert {str(m.analysis_id) for m in publisher.published} == {request_message["analysisId"]}
    assert len(publisher.published) == 2


def test_failed_publish_asks_dapr_to_retry(client, publisher, request_message):
    publisher.fail = True

    assert client.post(ROUTE, json=cloud_event(request_message)).json() == {"status": "RETRY"}


@pytest.mark.parametrize(
    "change",
    [
        pytest.param(lambda m: m.update(requestedModelVersion="rules-v9"), id="unknown model"),
        pytest.param(lambda m: m.update(featureSchemaVersion=2), id="unknown feature schema"),
        pytest.param(lambda m: m.update(schemaVersion=2), id="unknown message schema"),
        pytest.param(lambda m: m.pop("transactionContext"), id="missing field"),
        pytest.param(lambda m: m["transaction"].update(amount="lots"), id="wrong type"),
    ],
)
def test_message_that_can_never_be_processed_is_dropped(client, publisher, request_message, change):
    change(request_message)

    assert client.post(ROUTE, json=cloud_event(request_message)).json() == {"status": "DROP"}
    assert publisher.published == []


@pytest.mark.parametrize("body", [b"not json", b"[]", b'{"id": "no data"}'])
def test_unreadable_body_is_dropped(client, publisher, body):
    response = client.post(ROUTE, content=body, headers={"Content-Type": "application/cloudevents+json"})

    assert response.json() == {"status": "DROP"}
    assert publisher.published == []
