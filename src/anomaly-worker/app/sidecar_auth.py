"""Admits only calls from the worker's own Dapr sidecar.

The sidecar adds the dapr-api-token header, with the token set as its APP_API_TOKEN, to every call it makes
to the app: deliveries and invocations alike. Dapr only sends the token; the app has to check it. The
worker already listens on localhost only, inside its sidecar's network namespace, so here the check is
defence in depth; on a shared network it is what keeps other callers out.
"""

import hmac

from fastapi import HTTPException, Request

HEADER = "dapr-api-token"


async def require_sidecar(request: Request) -> None:
    expected: str | None = request.app.state.settings.app_api_token
    if expected is None:
        return
    # Constant-time comparison, so the response time does not reveal how much of a guess matched.
    if not hmac.compare_digest(request.headers.get(HEADER, "").encode(), expected.encode()):
        raise HTTPException(status_code=401, detail="Only the Dapr sidecar may call this endpoint.")
