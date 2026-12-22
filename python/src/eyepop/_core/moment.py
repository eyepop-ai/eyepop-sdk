from dataclasses import dataclass
from datetime import datetime, timedelta


@dataclass(frozen=True, slots=True)
class Moment:
    """When a step happens, and its random value in [0, 1]."""

    now: datetime
    """The wall clock, only for the expiry of a token."""
    elapsed: timedelta
    """A monotonic clock, for every duration, so a jump of the wall clock ends no window early."""
    random: float
