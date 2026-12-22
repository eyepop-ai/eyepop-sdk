from datetime import timedelta
from enum import Enum, auto

from eyepop._core.settings import Settings

_MICROSECOND = timedelta(microseconds=1)
_LARGEST_DOUBLING = 30


class FirstRetry(Enum):
    """How the first retry of a series goes. Later ones always wait, to spare the server."""

    WAITS = auto()
    AT_ONCE = auto()


def backoff(
    attempt: int,
    random: float,
    settings: Settings,
    *,
    floor: timedelta | None = None,
    first_retry: FirstRetry = FirstRetry.WAITS,
) -> timedelta:
    """Exponential backoff with full jitter, or the floor when longer."""
    if first_retry is FirstRetry.AT_ONCE and attempt == 0:
        return timedelta(0)
    # Whole microseconds, because doubling a timedelta can overflow it before the cap applies.
    doubled = (settings.initial_delay // _MICROSECOND) << min(attempt, _LARGEST_DOUBLING)
    ceiling = timedelta(microseconds=min(doubled, settings.cap_delay // _MICROSECOND))
    jittered = ceiling * min(max(random, 0.0), 1.0)
    # Capped, so a mistaken or hostile Retry-After cannot stall a Pipeline.
    return max(jittered, min(floor or timedelta(0), settings.cap_delay))
