from dataclasses import dataclass, replace
from datetime import datetime, timedelta

from eyepop._core.outputs import TokenUse


@dataclass(frozen=True, slots=True)
class Credential:
    """What the core knows of the token, which stays in the shell."""

    expires_at: datetime | None = None
    exchange_owed: bool = False
    """A failure demanded a new token, so every connect exchanges until one arrives."""

    def token_use(self, now: datetime, margin: timedelta) -> TokenUse:
        if self.exchange_owed or self.expires_at is None or self.expires_at - now < margin:
            return TokenUse.EXCHANGE
        return TokenUse.HELD

    def owing_exchange(self) -> "Credential":
        return replace(self, exchange_owed=True)
