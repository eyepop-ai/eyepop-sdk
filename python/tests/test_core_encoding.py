"""A value of the caller that JSON cannot hold is refused when it is given, whatever the phase."""

from collections.abc import Callable
from decimal import Decimal
from io import BytesIO
from typing import Any

import pytest
from session import DROPPED, Session, refusal, upload, url

from eyepop import protocol
from eyepop._core import inputs, outputs, timers, wire
from eyepop._core.errors import ErrorKind, EyePopError
from eyepop._core.source import (
    BytesContent,
    Source,
    SourceOptions,
    StreamContent,
    Upload,
    UploadContent,
    Url,
)
from eyepop.protocol import ComponentParams


def with_threshold(value: Any) -> Source:
    params = (ComponentParams(1, {"threshold": value}),)
    return Source(Url("https://example.com/b.jpg"), SourceOptions(params=params))


def pop_with(value: Any) -> wire.Pop:
    return wire.Pop.from_json({"components": [{"type": "source", "threshold": value}]})


def cyclic() -> list[Any]:
    value: list[Any] = []
    value.append(value)
    return value


def before_the_socket_opens() -> Session:
    session = Session()
    session.run(url())
    return session


def behind_a_waiter() -> Session:
    session = Session.opened()
    session.hear(refusal("queue_full", session.run(url())))
    return session


NOT_JSON = [float("nan"), Decimal("Infinity"), Decimal("sNaN"), b"0.5", {1: "a"}, cyclic()]


@pytest.mark.parametrize("given_to", [Session.opened, before_the_socket_opens, behind_a_waiter])
@pytest.mark.parametrize("make", [with_threshold, pop_with], ids=["source", "pop"])
@pytest.mark.parametrize("value", NOT_JSON, ids=lambda value: type(value).__name__)
def test_a_value_that_is_not_json_is_refused_and_changes_nothing(
    given_to: Callable[[], Session], make: Callable[[Any], Source | wire.Pop], value: Any
):
    session = given_to()
    # The text, not the object: a refused step returns no state, so it could only change this one.
    before = repr(session.state)
    given = make(value)

    with pytest.raises(EyePopError) as refused:
        session.feed(inputs.SetSource(given) if isinstance(given, Source) else inputs.SetPop(given))

    assert refused.value.info.kind is ErrorKind.INVALID_CONFIG
    assert repr(session.state) == before


def test_a_source_given_before_a_refused_one_is_still_sent():
    session = Session()
    good = session.run(url())
    for refused in (
        inputs.SetSource(with_threshold(float("nan"))),
        inputs.SetPop(pop_with(float("nan"))),
    ):
        with pytest.raises(EyePopError):
            session.feed(refused)

    session.open()

    assert [command["id"] for command in session.sent()] == [good]


def test_a_waiting_source_given_before_a_refused_one_is_still_sent():
    session = behind_a_waiter()
    second = session.run(url())
    with pytest.raises(EyePopError):
        session.feed(inputs.SetSource(with_threshold(float("nan"))))
    session.elapse(timers.Waiting())

    session.hear(wire.Result(session.sent()[0]["id"]))

    assert [command["id"] for command in session.sent()] == [second]


@pytest.mark.parametrize("text", ["0.10", "1E+5", "-0", "0.30000000000000000000001", "1E-400"])
def test_a_decimal_is_sent_as_its_exact_number(text: str):
    session = Session.opened()

    for incoming in (
        inputs.SetSource(with_threshold(Decimal(text))),
        inputs.SetPop(pop_with([Decimal(text)])),
    ):
        session.feed(incoming)
        frame = session.one(outputs.Send).frame
        assert text in str(frame)


def test_a_source_or_pop_the_caller_changes_afterwards_is_sent_again_as_it_was_given():
    session = Session.opened()
    values = {"threshold": 0.5}
    session.run(Source(Url("https://a"), SourceOptions(params=(ComponentParams(1, values),))))
    pop = pop_with(0.5)
    session.hear(wire.Result(session.command(inputs.SetPop(pop))))
    session.fail(DROPPED)

    values["threshold"] = float("nan")
    pop.components.clear()
    session.open()

    restored, source = session.sent()
    assert restored["pop"] == {"components": [{"type": "source", "threshold": 0.5}]}
    assert source["params"][0]["values"] == {"threshold": 0.5}


def nested(levels: int, wrap: Callable[[Any], Any]) -> Any:
    value: Any = 1
    for _ in range(levels):
        value = wrap(value)
    return value


def in_list(value: Any) -> Any:
    return [value]


def in_tuple(value: Any) -> Any:
    return (value,)


# Four levels are around the value: the command, its params or pop, an element and its values.
DEEPEST = 60


@pytest.mark.parametrize("make", [with_threshold, pop_with], ids=["source", "pop"])
def test_a_value_as_deep_as_the_wire_allows_is_sent(make: Callable[[Any], Source | wire.Pop]):
    session = Session.opened()
    given = make(nested(DEEPEST, in_list))

    session.feed(inputs.SetSource(given) if isinstance(given, Source) else inputs.SetPop(given))

    (command,) = session.sent()
    assert not isinstance(protocol._decode_command(command), protocol._UnknownCommand)  # pyright: ignore[reportPrivateUsage]


@pytest.mark.parametrize("wrap", [in_list, in_tuple])
@pytest.mark.parametrize("make", [with_threshold, pop_with], ids=["source", "pop"])
def test_a_value_deeper_than_the_wire_allows_is_refused_when_it_is_given(
    make: Callable[[Any], Source | wire.Pop], wrap: Callable[[Any], Any]
):
    session = before_the_socket_opens()
    given = make(nested(DEEPEST + 1, wrap))

    with pytest.raises(EyePopError) as refused:
        session.feed(inputs.SetSource(given) if isinstance(given, Source) else inputs.SetPop(given))

    assert refused.value.info.kind is ErrorKind.INVALID_CONFIG


def test_a_tuple_is_sent_as_an_array():
    session = Session.opened()

    session.run(with_threshold((0.25, 0.5)))

    assert session.sent()[0]["params"][0]["values"] == {"threshold": [0.25, 0.5]}


class Camera:
    def open(self) -> BytesIO:
        return BytesIO()

    def __deepcopy__(self, memo: object) -> "Camera":
        raise AssertionError("the caller's stream was copied")


@pytest.mark.parametrize(
    "content", [BytesContent(bytes(10)), StreamContent(Camera().open)], ids=["bytes", "stream"]
)
def test_the_content_of_an_upload_is_not_copied(content: UploadContent):
    session = Session()
    run = session.run(upload(content))

    kept = session.state.source(run)

    assert kept is not None and isinstance(kept.source.media, Upload)
    assert kept.source.media.content is content
