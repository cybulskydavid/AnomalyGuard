"""Exact JSON request bodies: numbers are read as Decimal, never as binary floats.

Python's json module, and with it Starlette's Request.json() and FastAPI's body parsing, reads 5400.10 as
a float. A float keeps only about 15 significant digits, so a larger amount would be rounded before any
validation could see it. Money travels as a decimal string ("5400.00"); this parser keeps the JSON
numbers that still arrive exact as well: messages written before the contract change (in the API's
outbox or in Redis) carry amounts as numbers.

Both transport adapters use it through `APIRouter(route_class=ExactJsonRoute)`.
"""

import json
from collections.abc import Callable, Coroutine
from decimal import Decimal, InvalidOperation
from typing import Any

from fastapi import Request, Response
from fastapi.routing import APIRoute


def _reject_constant(name: str) -> Any:
    # NaN and Infinity are accepted by Python's json module, but they are not JSON.
    raise json.JSONDecodeError(f"{name} is not valid JSON", name, 0)


def _decimal(token: str) -> Decimal:
    try:
        return Decimal(token)
    except InvalidOperation as error:
        # Valid JSON that Decimal cannot hold, e.g. 1e9999999999999999999. InvalidOperation is not a
        # ValueError, so it would escape the adapters' handling of unreadable bodies (a 500, which Dapr
        # retries). A JSONDecodeError is what they already treat as unreadable: DROP, or FastAPI's 422.
        raise json.JSONDecodeError(f"number {token[:40]} is out of range", token, 0) from error


def loads(body: bytes | str) -> Any:
    """Parses JSON with every non-integer number as an exact Decimal (integers are ints, also exact).

    Every failure is a ValueError (JSONDecodeError), which the adapters treat as an unreadable body.
    """
    try:
        return json.loads(body, parse_float=_decimal, parse_constant=_reject_constant)
    except RecursionError as error:
        # Nested too deeply for Python's parser; like InvalidOperation, not a ValueError on its own.
        raise json.JSONDecodeError("JSON is nested too deeply", "", 0) from error


class ExactJsonRequest(Request):
    async def json(self) -> Any:
        if not hasattr(self, "_json"):
            self._json = loads(await self.body())
        return self._json


class ExactJsonRoute(APIRoute):
    """Route whose body, for FastAPI's binding and for handlers calling request.json(), is read by `loads`."""

    def get_route_handler(self) -> Callable[[Request], Coroutine[Any, Any, Response]]:
        handler = super().get_route_handler()

        async def exact_json_handler(request: Request) -> Response:
            return await handler(ExactJsonRequest(request.scope, request.receive))

        return exact_json_handler
