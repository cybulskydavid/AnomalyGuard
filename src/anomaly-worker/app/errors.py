"""Answer to a request that breaks the contract: what is wrong and where, without the value itself.

FastAPI's own handler sends the rejected value back, and writing it can fail or take very long: a number beyond
a float or a lone surrogate ended in a 500, and 1e800000, a few bytes of input, blocked the worker for over half
a minute while it was written out digit by digit.
"""

from fastapi import FastAPI, Request
from fastapi.exceptions import RequestValidationError
from fastapi.responses import JSONResponse


async def _describe(request: Request, error: RequestValidationError) -> JSONResponse:
    problems = [{key: problem[key] for key in ("type", "loc", "msg")} for problem in error.errors()]
    return JSONResponse(status_code=422, content={"detail": problems})


def add_error_handlers(app: FastAPI) -> None:
    app.add_exception_handler(RequestValidationError, _describe)
