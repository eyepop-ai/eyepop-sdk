from session import ANOTHER_POP, DROPPED, EMPTY_POP, Session, refusal, url

from eyepop._core import inputs, outputs, wire
from eyepop._core.errors import ErrorKind
from eyepop._core.state import Issuer
from eyepop._core.supervision import SocketClosed
from eyepop.protocol import DroppedMessage


def first_pop_refused() -> Session:
    session = Session()
    pop = session.command(inputs.SetPop(ANOTHER_POP))
    session.open()
    session.hear(refusal("pop_invalid", pop))
    return session


def test_a_set_pop_changes_the_pop_only_when_the_server_answers():
    session = Session.opened()
    command = session.command(inputs.SetPop(ANOTHER_POP))
    assert session.state.pop == EMPTY_POP

    session.hear(wire.Result(command))

    assert session.state.pop == ANOTHER_POP


def test_a_command_completes_with_the_answer_of_the_server():
    session = Session.opened()
    ping, graph = session.command(inputs.Ping()), session.command(inputs.GetGraph("dot"))
    drawn = wire.Result.from_json({"type": "result", "id": graph, "graph": "digraph {}"})

    session.hear(wire.Pong(ping))
    assert session.out == (outputs.Completed(ping, wire.Pong(ping)),)
    session.hear(drawn)
    assert session.one(outputs.Completed).answer.to_json()["graph"] == "digraph {}"


def test_a_get_graph_carries_its_format_and_verbosity():
    session = Session.opened()

    session.feed(inputs.GetGraph("png", verbose=True))

    assert session.sent() == [{"type": "getGraph", "id": "2", "format": "png", "verbose": True}]


def test_messages_that_concern_nothing_open_change_nothing():
    session = Session.opened()
    session.command(inputs.Ping())
    before = session.state

    for message in (
        wire.Result("999"),
        wire.Pong("999"),
        wire.Credit("999", 1000),
        wire.Send("999", 1000),
        DroppedMessage("999", 1),
        wire.Done(),
        wire.UnknownMessage({"type": "from-the-future"}),
    ):
        session.hear(message)
        assert (session.out, session.state) == ((), before)


def test_a_refused_command_carries_the_reason_the_server_gave():
    session = Session.opened()
    ping = session.command(inputs.Ping())

    session.hear(wire.ErrorMessage("internal", "the graph is on fire", ping))

    assert "the graph is on fire" in session.one(outputs.CommandFailed).error.message


def test_an_error_about_nothing_is_only_the_last_error():
    session = Session.opened()
    session.run(url())

    session.hear(refusal("internal", None))

    last = session.state.diagnostics.last_error
    assert session.out == ()
    assert last is not None
    assert (last.kind, last.error_code) == (ErrorKind.COMMAND_REJECTED, "internal")


def test_when_the_first_pop_is_refused_other_commands_fail_with_that_error():
    session = first_pop_refused()

    session.feed(inputs.Ping())

    assert session.one(outputs.CommandFailed).error.error_code == "pop_invalid"
    assert session.sent() == []


def test_when_the_first_pop_is_refused_a_source_ends_with_that_error():
    session = first_pop_refused()

    session.run(url())

    assert session.run_error().error_code == "pop_invalid"
    assert session.state.sources == ()


def test_commands_go_out_again_as_soon_as_a_new_set_pop_is_issued():
    session = first_pop_refused()
    session.feed(inputs.SetPop(ANOTHER_POP))

    session.feed(inputs.Ping())

    assert session.sent_types() == ["ping"]


def test_a_first_set_pop_that_stops_the_pipeline_keeps_other_commands_failing():
    session = Session()
    session.feed(inputs.SetPop(ANOTHER_POP))
    session.open()
    session.fail(SocketClosed(1011, "pipeline_stopped"))

    session.feed(inputs.Ping())

    assert session.one(outputs.CommandFailed).error.kind is ErrorKind.CLOSED


def test_a_set_pop_that_stops_the_pipeline_leaves_the_commands_pending_with_it():
    session = Session.opened()
    ping = session.command(inputs.Ping())
    pop = session.command(inputs.SetPop(ANOTHER_POP))

    session.fail(SocketClosed(1011, "pipeline_stopped"))

    assert session.one(outputs.CommandFailed).command_id == pop
    assert [pending.id for pending in session.state.pending] == [ping]
    assert session.state.pop_error is None


def test_a_refused_ping_while_no_pop_is_held_does_not_block_the_next_command():
    session = Session()
    ping = session.command(inputs.Ping())
    session.open()
    session.hear(refusal("unsupported", ping))

    session.feed(inputs.Ping())

    assert session.sent_types() == ["ping"]


def test_the_answer_to_the_set_pop_of_a_reconnect_completes_no_command():
    session = Session.opened()
    session.fail(DROPPED)
    session.open()

    session.hear(wire.Result(session.sent()[0]["id"]))

    assert (session.out, session.state.pending, session.state.pop) == ((), (), EMPTY_POP)


def test_a_second_reconnect_does_not_repeat_the_set_pop_of_the_first():
    session = Session.opened()
    session.fail(DROPPED)
    session.open()
    session.fail(DROPPED)

    session.open()

    assert session.sent_types() == ["setPop"]


def test_a_close_does_not_report_the_set_pop_of_a_reconnect():
    session = Session.opened()
    session.fail(DROPPED)
    session.open()
    assert [pending.issuer for pending in session.state.pending] == [Issuer.RECONNECT]
    ping = session.command(inputs.Ping())

    session.feed(inputs.Quit())

    assert session.one(outputs.CommandFailed).command_id == ping


def test_a_terminal_failure_fails_the_pending_commands():
    session = Session.opened()
    ping = session.command(inputs.Ping())

    session.fail(SocketClosed(1009))

    assert session.one(outputs.CommandFailed).command_id == ping
