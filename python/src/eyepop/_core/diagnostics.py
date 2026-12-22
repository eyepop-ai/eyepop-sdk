from collections.abc import Iterable
from dataclasses import dataclass, replace

from eyepop._core.errors import ErrorInfo
from eyepop._core.outputs import CloseRun, CommandFailed, Errored, Output


@dataclass(frozen=True, slots=True)
class Diagnostics:
    """What the status of a Pipeline reports beside its phase."""

    reconnects: int = 0
    malformed: int = 0
    last_malformed: str | None = None
    last_error: ErrorInfo | None = None

    def frame_skipped(self, reason: str) -> "Diagnostics":
        return replace(self, malformed=self.malformed + 1, last_malformed=reason)

    def reconnecting(self, cause: ErrorInfo) -> "Diagnostics":
        return replace(self, reconnects=self.reconnects + 1, last_error=cause)

    def failed(self, error: ErrorInfo) -> "Diagnostics":
        return replace(self, last_error=error)

    def reported(self, outputs: Iterable[Output]) -> "Diagnostics":
        """The last error the caller is told of in these outputs becomes the last error."""
        latest = self
        for output in outputs:
            match output:
                case CommandFailed(error=error) | CloseRun(outcome=Errored(error)):
                    latest = latest.failed(error)
                case _:
                    pass
        return latest
