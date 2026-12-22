from dataclasses import dataclass, replace
from datetime import timedelta


@dataclass(frozen=True, slots=True)
class Listening:
    """The wait for the next frame. Time the shell spends not reading does not count."""

    since: timedelta | None = None
    pinged: bool = False

    def with_ping_sent(self) -> "Listening":
        return replace(self, pinged=True)
