"""Takes a value from the caller, which the core keeps and may send again much later."""

from collections.abc import Callable
from copy import deepcopy

from eyepop._core import frames, wire
from eyepop._core.errors import invalid_config


def owned[Given](given: Given, command: Callable[[Given], wire.Command]) -> Given:
    """The core's own copy, checked by encoding its command. A value that cannot be sent is
    refused here, in the caller's own step: in a later one it would fail every other Run."""
    try:
        kept = deepcopy(given)
        frames.encode(command(kept))
    except (TypeError, ValueError, RecursionError) as error:
        raise invalid_config(
            "the source or Pop holds a value that is not JSON or nests too deep"
        ) from error
    return kept
