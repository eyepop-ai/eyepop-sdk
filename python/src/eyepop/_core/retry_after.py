import re
from datetime import UTC, datetime, timedelta

_WEEKDAYS = ("Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun")
_MONTHS = ("Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec")
_SECONDS = re.compile(r"0*([0-9]+)")
# Not strptime: it reads the locale and accepts more than RFC 9110 writes.
_IMF_FIXDATE = re.compile(
    rf"({'|'.join(_WEEKDAYS)}), ([0-9]{{2}}) ({'|'.join(_MONTHS)}) ([0-9]{{4}})"
    r" ([0-9]{2}):([0-9]{2}):([0-9]{2}) GMT"
)

# Half the range, so a caller can still add to it.
LONGEST = timedelta.max / 2
_LONGEST_SECONDS = LONGEST // timedelta(seconds=1)


def parse_retry_after(value: str | None, now: datetime) -> timedelta | None:
    """The wait a Retry-After header asks for, or None when it gives no hint."""
    text = (value or "").strip(" \t")
    if seconds := _SECONDS.fullmatch(text):
        return _duration(seconds[1])
    if date := _IMF_FIXDATE.fullmatch(text):
        return _time_until(date, now)
    return None


def _duration(digits: str) -> timedelta:
    # The length comes first: int() raises on thousands of digits.
    if len(digits) > len(str(_LONGEST_SECONDS)) or int(digits) > _LONGEST_SECONDS:
        return LONGEST
    return timedelta(seconds=int(digits))


def _time_until(date: re.Match[str], now: datetime) -> timedelta | None:
    weekday, day, month, year, hour, minute, second = date.groups()
    try:
        then = datetime(
            int(year),
            _MONTHS.index(month) + 1,
            int(day),
            int(hour),
            int(minute),
            int(second),
            tzinfo=UTC,
        )
    except ValueError:
        return None
    if _WEEKDAYS[then.weekday()] != weekday:
        return None
    return max(then - now, timedelta(0))
