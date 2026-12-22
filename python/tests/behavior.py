"""Loads the shared behaviour fixtures and replays their cases."""

import json
from collections.abc import Callable
from datetime import timedelta
from pathlib import Path
from typing import Any

import pytest

from eyepop._core.errors import ErrorInfo
from eyepop._core.supervision import (
    ExchangeFailed,
    Failure,
    SocketClosed,
    SocketSilent,
    TransportBroke,
    UpgradeFailed,
)

EXAMPLES = Path(__file__).resolve().parents[2] / "protocol" / "examples"

type Case = dict[str, Any]


def load(file: str) -> list[Case]:
    return json.loads((EXAMPLES / file).read_text(encoding="utf-8"))


def cases(file: str) -> pytest.MarkDecorator:
    found = load(file)
    assert found
    return pytest.mark.parametrize("case", found, ids=[case["name"] for case in found])


def replay(case: Case, problem: Callable[[Case], str | None]) -> None:
    """Fails when the case does not hold, and also when it holds but is marked as a divergence."""
    found = problem(case)
    reason = case.get("diverges", {}).get("python")
    if reason is None:
        assert found is None, found
    else:
        assert found is not None, f"passes but is marked as a divergence ({reason}); remove it"


def ms(milliseconds: int) -> timedelta:
    return timedelta(milliseconds=milliseconds)


def in_ms(duration: timedelta) -> int:
    return duration // timedelta(milliseconds=1)


def failure_of(failure: Case) -> Failure:
    after = ms(failure["retryAfterMs"]) if "retryAfterMs" in failure else None
    match failure["kind"]:
        case "exchange":
            return ExchangeFailed(failure.get("status"), after)
        case "upgrade":
            return UpgradeFailed(failure.get("status"), after)
        case "closed":
            return SocketClosed(failure.get("code"), failure.get("reason"))
        case "silent":
            return SocketSilent()
        case "unexpected":
            return TransportBroke()
        case other:
            raise ValueError(f"unknown failure kind {other}")


def cause_of(error: ErrorInfo) -> Case:
    """The message text is not part of the contract."""
    return error.to_cause().to_json()
