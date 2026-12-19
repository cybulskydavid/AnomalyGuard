"""Worker entry point: wires the two transport adapters to the shared scoring.

- app.events: Pub/Sub, Dapr delivers transaction.analysis-requested.v1 (asynchronous, durable).
- app.preview: Service Invocation, the API calls /analyze/preview and waits (synchronous, not stored).
"""

import logging
from collections.abc import Callable
from contextlib import asynccontextmanager
from datetime import UTC, datetime

from fastapi import FastAPI

from app import events, preview
from app.errors import add_error_handlers
from app.publisher import DaprPublisher, Publisher
from app.settings import Settings
from app.tracing import configure_tracing

logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(name)s: %(message)s")


def create_app(
    publisher: Publisher | None = None,
    clock: Callable[[], datetime] = lambda: datetime.now(UTC),
    settings: Settings | None = None,
) -> FastAPI:
    """Builds the app; tests pass a fake publisher, a fixed clock and, if they need them, settings."""
    settings = settings or Settings.from_env()

    @asynccontextmanager
    async def lifespan(app: FastAPI):
        owned = DaprPublisher(settings) if publisher is None else None
        app.state.publisher = publisher or owned
        try:
            yield
        finally:
            # Also runs when the server stops with an error or the task is cancelled.
            if owned is not None:
                await owned.aclose()

    app = FastAPI(title="anomaly-worker", lifespan=lifespan)
    app.state.clock = clock
    app.state.settings = settings
    app.include_router(events.router)
    app.include_router(preview.router)
    add_error_handlers(app)
    configure_tracing(app)

    @app.get("/healthz")
    async def health() -> dict:
        return {"status": "ok"}

    return app


app = create_app()
