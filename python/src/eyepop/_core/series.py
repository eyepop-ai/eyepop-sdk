from dataclasses import dataclass, replace
from datetime import timedelta


@dataclass(frozen=True, slots=True)
class ReconnectSeries:
    """A run of failures. Only a healthy period ends it, not a socket that opens."""

    attempt: int = 0
    reconnecting_since: timedelta | None = None
    healthy_since: timedelta | None = None
    """None while a resend waits out its delay."""
    after_failure: bool = False
    upgrade_retried: bool = False

    def opened(self, now: timedelta) -> "ReconnectSeries":
        return replace(self, healthy_since=now, upgrade_retried=False)

    def healthy_from(self, now: timedelta) -> "ReconnectSeries":
        return replace(self, healthy_since=now)

    def resend_scheduled(self, attempt: int, since: timedelta) -> "ReconnectSeries":
        return replace(self, attempt=attempt + 1, reconnecting_since=since, healthy_since=None)

    def failed(self, attempt: int, since: timedelta) -> "ReconnectSeries":
        return replace(self, attempt=attempt + 1, reconnecting_since=since, after_failure=True)

    def with_upgrade_retried(self) -> "ReconnectSeries":
        return replace(self, upgrade_retried=True)

    def recovered(self) -> "ReconnectSeries":
        return replace(self, after_failure=False)
