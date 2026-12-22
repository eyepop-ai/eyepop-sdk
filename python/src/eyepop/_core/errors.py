from dataclasses import dataclass
from enum import StrEnum

from eyepop.protocol import Cause


class ErrorKind(StrEnum):
    INVALID_CONFIG = "invalid_config"
    EXCHANGE_FAILED = "exchange_failed"
    CONNECTION_FAILED = "connection_failed"
    UPGRADE_REFUSED = "upgrade_refused"
    COMMAND_REJECTED = "command_rejected"
    CLOSED = "closed"


@dataclass(frozen=True, slots=True)
class ErrorInfo:
    """What failed, as a value: one cause can end many Runs, and a shared exception would share
    its traceback between them."""

    kind: ErrorKind
    message: str
    status: int | None = None
    close_code: int | None = None
    error_code: str | None = None

    def to_cause(self) -> Cause:
        return Cause(self.kind.value, self.status, self.close_code, self.error_code)


class EyePopError(Exception):
    def __init__(self, info: ErrorInfo) -> None:
        super().__init__(info.message)
        self.info = info


def invalid_config(message: str) -> EyePopError:
    return EyePopError(ErrorInfo(ErrorKind.INVALID_CONFIG, message))
