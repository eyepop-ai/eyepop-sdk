"""The failure table. The pipeline API does not mark its errors as retryable, so this decides."""

from dataclasses import dataclass
from datetime import timedelta
from enum import Enum, auto
from typing import assert_never

from eyepop._core.errors import ErrorInfo, ErrorKind


@dataclass(frozen=True, slots=True)
class ExchangeFailed:
    """No status: the auth service could not be reached."""

    status: int | None = None
    retry_after: timedelta | None = None


@dataclass(frozen=True, slots=True)
class UpgradeFailed:
    """No status: the pipeline could not be reached."""

    status: int | None = None
    retry_after: timedelta | None = None


@dataclass(frozen=True, slots=True)
class SocketClosed:
    """No code: the socket dropped without a close frame."""

    code: int | None = None
    reason: str | None = None


@dataclass(frozen=True, slots=True)
class SocketSilent:
    pass


@dataclass(frozen=True, slots=True)
class TransportBroke:
    """The transport raised something it should not."""


Failure = ExchangeFailed | UpgradeFailed | SocketClosed | SocketSilent | TransportBroke


class NewTokenReason(Enum):
    CREDENTIAL_EXPIRED = auto()
    UPGRADE_REFUSED = auto()
    """Allows one such retry until a socket opens."""


@dataclass(frozen=True, slots=True)
class Retry:
    cause: ErrorInfo
    floor: timedelta | None = None


@dataclass(frozen=True, slots=True)
class RetryWithNewToken:
    """Exchange again and retry, at once for the first failure of a series."""

    cause: ErrorInfo
    reason: NewTokenReason


@dataclass(frozen=True, slots=True)
class Terminal:
    cause: ErrorInfo


@dataclass(frozen=True, slots=True)
class PopStopped:
    cause: ErrorInfo


@dataclass(frozen=True, slots=True)
class RestIdle:
    """The server closed a socket nobody was using."""


Verdict = Retry | RetryWithNewToken | Terminal | PopStopped | RestIdle


@dataclass(frozen=True, slots=True, kw_only=True)
class Circumstances:
    pop_pending: bool
    upgrade_retried: bool
    has_work: bool


def classify(failure: Failure, circumstances: Circumstances) -> Verdict:
    match failure:
        case ExchangeFailed():
            return _exchange_failed(failure)
        case UpgradeFailed():
            return _upgrade_failed(failure, circumstances)
        case SocketClosed():
            return _socket_closed(failure, circumstances)
        case SocketSilent():
            return Retry(_unreachable("the socket went silent"))
        case TransportBroke():
            return Retry(_unreachable("the transport failed unexpectedly"))
        case _:
            assert_never(failure)


def _exchange_failed(failure: ExchangeFailed) -> Verdict:
    if failure.status is None:
        return Retry(_unreachable("the token exchange could not connect"))
    cause = ErrorInfo(ErrorKind.EXCHANGE_FAILED, "the token exchange failed", status=failure.status)
    return Retry(cause, failure.retry_after) if _is_passing(failure.status) else Terminal(cause)


def _upgrade_failed(failure: UpgradeFailed, circumstances: Circumstances) -> Verdict:
    if failure.status is None:
        return Retry(_unreachable("the socket could not connect"))
    cause = ErrorInfo(
        ErrorKind.UPGRADE_REFUSED, "the socket upgrade was refused", status=failure.status
    )
    if failure.status in (401, 403) and not circumstances.upgrade_retried:
        return RetryWithNewToken(cause, NewTokenReason.UPGRADE_REFUSED)
    return Retry(cause, failure.retry_after) if _is_passing(failure.status) else Terminal(cause)


def _socket_closed(failure: SocketClosed, circumstances: Circumstances) -> Verdict:
    if failure.code is None:
        return Retry(_unreachable("the socket dropped"))
    cause = ErrorInfo(
        ErrorKind.CLOSED, "the socket closed", close_code=failure.code, error_code=failure.reason
    )
    match failure.code, failure.reason:
        case 1011, "pipeline_stopped" if circumstances.pop_pending:
            return PopStopped(cause)
        case 1008, "credential_expired":
            return RetryWithNewToken(cause, NewTokenReason.CREDENTIAL_EXPIRED)
        # The SDK broke the upload protocol, and sending the upload again would break it again.
        case 1008, "unexpected_bytes" | "credit_exceeded":
            return Terminal(cause)
        case 1009, _:
            return Terminal(cause)
        case 1000, "idle" if not circumstances.has_work:
            return RestIdle()
        case _:
            return Retry(cause)


def _is_passing(status: int) -> bool:
    return status == 429 or status >= 500


def _unreachable(message: str) -> ErrorInfo:
    return ErrorInfo(ErrorKind.CONNECTION_FAILED, message)
