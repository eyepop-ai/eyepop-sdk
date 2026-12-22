from dataclasses import dataclass
from datetime import timedelta


@dataclass(frozen=True, slots=True, kw_only=True)
class Settings:
    initial_delay: timedelta = timedelta(seconds=1)
    cap_delay: timedelta = timedelta(seconds=60)
    healthy_duration: timedelta = timedelta(seconds=30)
    give_up_duration: timedelta = timedelta(minutes=15)
    token_margin: timedelta = timedelta(seconds=60)
    liveness: timedelta = timedelta(seconds=60)
    """Silence before the socket counts as dead."""
    waiting_limit: int = 256
    """The server's own limit on open sources."""
    wait_bound: timedelta = timedelta(minutes=15)
