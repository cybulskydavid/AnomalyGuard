# Build context: src/anomaly-worker
FROM python:3.12-slim
COPY --from=ghcr.io/astral-sh/uv:0.13.1 /uv /bin/uv
WORKDIR /app

# Dependencies first, so their layer is reused while only the code changes.
# Only prebuilt wheels are installed (--no-build), so no package can run a setup script during the build.
COPY pyproject.toml uv.lock ./
RUN uv sync --frozen --no-dev --no-install-project --no-build

COPY app ./app

ENV PATH="/app/.venv/bin:$PATH" PYTHONUNBUFFERED=1
USER nobody
# Bound to localhost: the app shares its network namespace with its Dapr sidecar, so only the sidecar
# can call it; nothing else in the Compose network reaches the worker directly.
CMD ["uvicorn", "app.main:app", "--host", "127.0.0.1", "--port", "8000"]
