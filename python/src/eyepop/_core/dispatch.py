from collections.abc import Sequence
from dataclasses import dataclass


@dataclass(frozen=True, slots=True)
class Registration:
    """A handler, by its identity and the wire type of the Message or Event it is called for."""

    handler_id: str
    type: str


@dataclass(frozen=True, slots=True)
class Notice:
    """A Message a reader pulled from one Run, or an Event of the Pipeline, which has no Run."""

    type: str
    run_id: str | None = None


@dataclass(frozen=True, slots=True)
class Call:
    handler_id: str
    run_id: str | None


def dispatch(registrations: Sequence[Registration], notice: Notice) -> tuple[Call, ...]:
    """The calls for the notice, in registration order."""
    return tuple(
        Call(registration.handler_id, notice.run_id)
        for registration in registrations
        if registration.type == notice.type
    )
