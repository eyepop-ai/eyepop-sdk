from conftest import missing_id, schema, valid_ping, write
from validate import Failure, check


def test_an_invalid_example_rejected_for_another_rule_fails(make_root):
    root = make_root(
        valid=valid_ping(),
        invalid=missing_id(),
        expected={"command-ping-missing-id.json": {"path": "", "keyword": "enum"}},
    )

    assert check(root) == [Failure("invalid/command-ping-missing-id.json", "wrong_rule")]


def test_an_invalid_example_rejected_for_its_expected_rule_passes(make_root):
    root = make_root(
        valid=valid_ping(),
        invalid=missing_id(),
        expected={"command-ping-missing-id.json": {"path": "", "keyword": "required"}},
    )

    assert check(root) == []


def test_an_invalid_example_with_no_expected_rule_fails(make_root):
    root = make_root(valid=valid_ping(), invalid=missing_id(), expected={})

    assert check(root) == [Failure("invalid/command-ping-missing-id.json", "no_expectation")]


def test_an_expected_rule_for_a_missing_example_fails(make_root):
    root = make_root(
        valid=valid_ping(),
        invalid=missing_id(),
        expected={
            "command-ping-missing-id.json": {"path": "", "keyword": "required"},
            "command-ping-gone.json": {"path": "", "keyword": "required"},
        },
    )

    assert check(root) == [Failure("invalid/command-ping-gone.json", "stale_expectation")]


def test_an_invalid_example_is_checked_against_the_variant_its_tag_names_whatever_the_file_is_called(make_root):
    # The pong variant fails on a missing `seq`; the ping variant would fail on the tag instead, and the union on `oneOf`.
    def variant(tag: str, *own: str) -> dict:
        properties = {"type": {"const": tag}, "id": {"type": "string"}, **{key: {"type": "integer"} for key in own}}
        return schema(f"{tag}Message", {"type": "object", "properties": properties, "required": ["type", "id", *own]})

    root = make_root(
        schemas={
            "ping": schema("ping", {"type": "object"}),
            "pingMessage": variant("ping"),
            "pongMessage": variant("pong", "seq"),
            "command": schema("command", {"oneOf": [{"$ref": "pingMessage.json"}, {"$ref": "pongMessage.json"}]}),
        },
        valid={"command-ping.json": {"type": "ping", "id": "p1"}, "command-pong.json": {"type": "pong", "id": "p1", "seq": 1}},
        invalid={"command-pong-no-seq.json": {"type": "pong", "id": "p1"}},
        expected={"command-pong-no-seq.json": {"path": "", "keyword": "required"}},
    )

    assert check(root) == []


def test_a_run_message_with_a_variant_the_message_union_lacks_fails(make_root):
    pong = schema("pong", {"type": "object", "properties": {"type": {"const": "pong"}}, "required": ["type"]})
    root = make_root(
        schemas={
            "pong": pong,
            "message": schema("message", {"oneOf": [{"$ref": "ping.json"}]}),
            "runMessage": schema("runMessage", {"oneOf": [{"$ref": "ping.json"}, {"$ref": "pong.json"}]}),
        },
        valid=valid_ping(),
    )

    assert check(root) == [Failure("schema/pong.json", "not_in_message")]


def test_a_variant_missing_from_its_union_fails(make_root):
    root = make_root(
        schemas={"pong": schema("pong", {"type": "object", "properties": {"type": {"const": "pong"}}, "required": ["type"]})},
        valid=valid_ping(),
    )

    assert check(root) == [Failure("schema/pong.json", "unreachable")]


def test_a_typed_schema_reached_through_another_schema_passes(make_root):
    root = make_root(
        schemas={
            "wrapper": schema("wrapper", {"type": "object", "properties": {"inner": {"$ref": "inner.json"}}}),
            "inner": schema("inner", {"type": "object", "properties": {"type": {"const": "inner"}}}),
            "ping": schema(
                "ping",
                {
                    "type": "object",
                    "properties": {"type": {"const": "ping"}, "id": {"type": "string"}, "w": {"$ref": "wrapper.json"}},
                    "required": ["type", "id"],
                },
            ),
        },
        valid=valid_ping(),
    )

    assert check(root) == []


def test_a_union_member_with_no_schema_file_fails(make_root):
    root = make_root(
        schemas={"command": schema("command", {"oneOf": [{"$ref": "ping.json"}, {"$ref": "ghost.json"}]})},
        valid=valid_ping(),
    )

    assert check(root) == [Failure("schema/ghost.json", "missing_variant")]


def test_a_variant_in_both_unions_fails(make_root):
    root = make_root(schemas={"message": schema("message", {"oneOf": [{"$ref": "ping.json"}]})}, valid=valid_ping())

    assert check(root) == [Failure("schema/ping.json", "in_two_unions")]


def test_an_invalid_example_the_variant_accepts_but_the_union_rejects_is_attributed_to_the_union(make_root):
    root = make_root(
        schemas={
            "loose": schema("loose", {"type": "object"}),
            "command": schema("command", {"oneOf": [{"$ref": "ping.json"}, {"$ref": "loose.json"}]}),
        },
        valid={},
        invalid={"command-ping-overlap.json": {"type": "ping", "id": "p1"}},
        expected={"command-ping-overlap.json": {"path": "", "keyword": "oneOf"}},
    )

    assert check(root) == []


def test_a_schema_that_breaks_the_metaschema_fails(make_root):
    root = make_root(schemas={"bad": schema("bad", {"type": 5})}, valid=valid_ping())

    assert check(root) == [Failure("schema/bad.json", "invalid_schema")]


def wave() -> dict:
    return schema(
        "waveMessage",
        {"type": "object", "properties": {"type": {"const": "wave"}, "times": {"type": "integer"}}, "required": ["type", "times"]},
    )


def test_an_sdk_message_is_checked_against_its_own_schema_by_the_examples_in_the_sdk_folder(make_root):
    root = make_root(schemas={"waveMessage": wave()}, valid=valid_ping())
    write(root / "examples" / "sdk" / "valid" / "wave-twice.json", {"type": "wave", "times": 2})
    write(root / "examples" / "sdk" / "invalid" / "wave-no-times.json", {"type": "wave"})
    write(root / "examples" / "sdk" / "invalid" / "expected.json", {"wave-no-times.json": {"path": "", "keyword": "required"}})

    assert check(root, sdk={"wave": "waveMessage.json"}) == []


def test_an_sdk_example_the_schema_rejects_fails(make_root):
    root = make_root(schemas={"waveMessage": wave()}, valid=valid_ping())
    write(root / "examples" / "sdk" / "valid" / "wave-no-times.json", {"type": "wave"})

    assert check(root, sdk={"wave": "waveMessage.json"}) == [Failure("sdk/valid/wave-no-times.json", "rejected")]


def test_an_example_named_for_no_known_kind_fails(make_root):
    root = make_root(valid=valid_ping())
    write(root / "examples" / "valid" / "bogus-ping.json", {"type": "ping", "id": "p1"})

    assert check(root) == [Failure("valid/bogus-ping.json", "unknown_kind")]


def test_an_example_for_a_kind_whose_schema_file_is_missing_fails(make_root):
    root = make_root(valid=valid_ping())
    write(root / "examples" / "sdk" / "valid" / "wave-twice.json", {"type": "wave", "times": 2})

    assert check(root, sdk={"wave": "waveMessage.json"}) == [Failure("sdk/valid/wave-twice.json", "missing_schema")]


def test_a_schema_file_that_is_not_json_fails_instead_of_raising(make_root):
    root = make_root(valid=valid_ping())
    (root / "schema" / "broken.json").write_text('{"title": ')

    assert check(root) == [Failure("schema/broken.json", "unreadable_schema")]


def test_an_sdk_event_listed_in_the_run_message_union_fails(make_root):
    opened = schema("openedEvent", {"type": "object", "properties": {"type": {"const": "opened"}}, "required": ["type"]})
    root = make_root(
        schemas={
            "openedEvent": opened,
            "message": schema("message", {"oneOf": [{"$ref": "ping.json"}]}),
            "runMessage": schema("runMessage", {"oneOf": [{"$ref": "ping.json"}, {"$ref": "openedEvent.json"}]}),
        },
        valid=valid_ping(),
    )

    assert check(root, events={"opened": "openedEvent.json"}) == [Failure("schema/openedEvent.json", "not_in_message")]
