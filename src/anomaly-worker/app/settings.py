"""Worker configuration, read from environment variables (set in infrastructure/compose.yaml).

Only what depends on the environment is configurable. The scoring thresholds are not: they define
`rules-v0`, so changing them means a new model version, not a new setting.
"""

import math
import os
from dataclasses import dataclass


@dataclass(frozen=True)
class Settings:
    # HTTP API of the worker's own sidecar; it shares the worker's network namespace.
    dapr_http_endpoint: str = "http://localhost:3500"
    # Name of the Dapr pub/sub component (metadata.name in infrastructure/dapr/components/pubsub.yaml).
    pubsub_name: str = "eventbus"
    publish_timeout_seconds: float = 5.0
    # The token the sidecar sends in the dapr-api-token header (its APP_API_TOKEN). None: nothing is checked,
    # e.g. in the tests.
    app_api_token: str | None = None

    @classmethod
    def from_env(cls) -> "Settings":
        """Values from the environment; a variable that is not set keeps the default above."""
        defaults = cls()
        settings = cls(
            dapr_http_endpoint=os.environ.get("DAPR_HTTP_ENDPOINT", defaults.dapr_http_endpoint),
            pubsub_name=os.environ.get("PUBSUB_NAME", defaults.pubsub_name),
            publish_timeout_seconds=float(os.environ.get("PUBLISH_TIMEOUT_SECONDS", defaults.publish_timeout_seconds)),
            app_api_token=os.environ.get("APP_API_TOKEN") or None,
        )
        settings.validate()
        return settings

    def validate(self) -> None:
        """Fails at startup instead of on the first message."""
        if not self.dapr_http_endpoint.startswith(("http://", "https://")):
            raise ValueError(f"DAPR_HTTP_ENDPOINT must be an http(s) URL, got {self.dapr_http_endpoint!r}")
        if not self.pubsub_name.strip():
            raise ValueError("PUBSUB_NAME must not be empty")
        # float() also reads "nan" and "inf", and nan <= 0 is False.
        if not math.isfinite(self.publish_timeout_seconds) or self.publish_timeout_seconds <= 0:
            raise ValueError(
                f"PUBLISH_TIMEOUT_SECONDS must be a finite positive number, got {self.publish_timeout_seconds!r}"
            )
