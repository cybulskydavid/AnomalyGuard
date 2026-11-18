"""Money travels as a decimal string; during the transition a JSON number is still read, and read exactly.

The bodies are posted as raw text: a Python float, which the test client would otherwise write, would
already have lost the digits these tests are about.
"""

import json
from decimal import Decimal

import pytest
from pydantic import ValidationError

from app.contracts import AnalysisRequestedV1, PreviewProfile
from app.json_body import loads
from tests.support import cloud_event, load_contract

EVENTS = "/events/analysis-requested"
PREVIEW = "/analyze/preview"
JSON = {"content-type": "application/json"}

LARGEST = "9999999999999999.99"  # Transaction.MaxAmount in the API; a float reads it as 1e16
TOO_PRECISE = "1234567890123456.789"  # three decimal places; a float reads it as ...456.8, which would pass
HUGE_EXPONENT = "1e9999999999999999999"  # valid JSON, but beyond what Decimal can hold
PLACEHOLDER = "@@literal@@"


def with_literal(document: dict, set_value, literal: str) -> str:
    """The document as JSON text, with the value set by set_value written as the raw JSON literal."""
    set_value(document, PLACEHOLDER)
    text = json.dumps(document)
    assert text.count(f'"{PLACEHOLDER}"') == 1
    return text.replace(f'"{PLACEHOLDER}"', literal)


def set_amount(message: dict, value) -> None:
    message["transaction"]["amount"] = value


def test_contract_examples_carry_money_as_strings():
    request = load_contract("analysis-requested.v1.json")
    preview = load_contract("analysis-preview.request.json")
    money = [
        request["transaction"]["amount"],
        request["transactionContext"]["amountSpentTodaySameCurrency"],
        request["behavioralProfile"]["medianAmount"],
        request["behavioralProfile"]["averageAmount"],
        preview["amount"],
        preview["profile"]["medianAmount"],
    ]

    assert all(isinstance(value, str) for value in money), money


@pytest.mark.parametrize("literal", [f'"{LARGEST}"', LARGEST], ids=["string", "number written before the change"])
def test_largest_amount_is_read_exactly(request_message, literal):
    message = AnalysisRequestedV1.model_validate(loads(with_literal(request_message, set_amount, literal)))

    assert message.transaction.amount == Decimal(LARGEST)


@pytest.mark.parametrize(
    ("literal", "status"),
    [
        pytest.param(f'"{LARGEST}"', "SUCCESS", id="string at the largest amount"),
        pytest.param("5400.00", "SUCCESS", id="number written before the change"),
        pytest.param(LARGEST, "SUCCESS", id="number at the largest amount"),
        pytest.param(TOO_PRECISE, "DROP", id="number with 3 decimal places beyond float precision"),
        pytest.param(f'"{TOO_PRECISE}"', "DROP", id="string with 3 decimal places"),
        pytest.param('"5.4E+3"', "DROP", id="exponent"),
        pytest.param('"5,400.00"', "DROP", id="thousands separator"),
        pytest.param('" 5400.00"', "DROP", id="whitespace"),
        pytest.param('"NaN"', "DROP", id="NaN as a string"),
        pytest.param("true", "DROP", id="boolean"),
        pytest.param("Infinity", "DROP", id="JSON constant that is not JSON"),
        pytest.param(HUGE_EXPONENT, "DROP", id="number too large for Decimal"),
    ],
)
def test_amount_in_a_pub_sub_message(client, request_message, literal, status):
    body = with_literal(cloud_event(request_message), lambda event, value: set_amount(event["data"], value), literal)

    response = client.post(EVENTS, content=body, headers=JSON)

    assert response.status_code == 200
    assert response.json() == {"status": status}


@pytest.mark.parametrize(
    ("literal", "status_code"),
    [
        pytest.param("120.00", 200, id="number"),
        pytest.param(TOO_PRECISE, 422, id="number with 3 decimal places beyond float precision"),
        pytest.param('"120,00"', 422, id="decimal comma"),
        pytest.param("Infinity", 422, id="JSON constant that is not JSON"),
        pytest.param(HUGE_EXPONENT, 422, id="number too large for Decimal"),
    ],
)
def test_median_in_a_preview_request(client, literal, status_code):
    request = load_contract("analysis-preview.request.json")
    body = with_literal(request, lambda r, value: r["profile"].update(medianAmount=value), literal)

    assert client.post(PREVIEW, content=body, headers=JSON).status_code == status_code


def test_float_is_never_accepted_as_money():
    # Whatever parsed the JSON, a float has already lost digits.
    with pytest.raises(ValidationError, match="not a binary float"):
        PreviewProfile.model_validate({"medianAmount": 120.0, "averageDailyTransactions": 3.2})


def test_body_nested_too_deeply_is_dropped_instead_of_failing(client):
    # Python's parser gives up with a RecursionError, which is not a ValueError: without handling it the
    # delivery would fail with a 500, and Dapr would retry a message that can never be read.
    body = '{"data": ' + "[" * 100_000 + "]" * 100_000 + "}"

    response = client.post(EVENTS, content=body, headers=JSON)

    assert response.status_code == 200
    assert response.json() == {"status": "DROP"}
