import pytest

from conftest import missing_id, schema, valid_ping, write
from validate import Failure, check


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


def typed(name: str, tag: str) -> dict:
    return schema(name, {"type": "object", "properties": {"type": {"const": tag}}, "required": ["type"]})


def one_of(name: str, *refs: str) -> dict:
    return schema(name, {"oneOf": [{"$ref": f"{ref}.json"} for ref in refs]})


def missing_id_example(expected: dict) -> dict:
    return {"valid": valid_ping(), "invalid": missing_id(), "expected": expected}


REQUIRED = {"path": "", "keyword": "required"}
WAVE_SDK = {"sdk": {"wave": "waveMessage.json"}}

# What make_root is given, the files written beside it, the options of check and the one failure.
BROKEN = [
    pytest.param(
        missing_id_example({"command-ping-missing-id.json": {"path": "", "keyword": "enum"}}),
        {}, {}, Failure("invalid/command-ping-missing-id.json", "wrong_rule"),
        id="an invalid example rejected for another rule",
    ),
    pytest.param(
        missing_id_example({}), {}, {}, Failure("invalid/command-ping-missing-id.json", "no_expectation"),
        id="an invalid example with no expected rule",
    ),
    pytest.param(
        missing_id_example({"command-ping-missing-id.json": REQUIRED, "command-ping-gone.json": REQUIRED}),
        {}, {}, Failure("invalid/command-ping-gone.json", "stale_expectation"),
        id="an expected rule for a missing example",
    ),
    pytest.param(
        {"schemas": {"pong": typed("pong", "pong")}, "valid": valid_ping()},
        {}, {}, Failure("schema/pong.json", "unreachable"),
        id="a variant missing from its union",
    ),
    pytest.param(
        {"schemas": {"command": one_of("command", "ping", "ghost")}, "valid": valid_ping()},
        {}, {}, Failure("schema/ghost.json", "missing_variant"),
        id="a union member with no schema file",
    ),
    pytest.param(
        {"schemas": {"message": one_of("message", "ping")}, "valid": valid_ping()},
        {}, {}, Failure("schema/ping.json", "in_two_unions"),
        id="a variant in both unions",
    ),
    pytest.param(
        {"schemas": {"bad": schema("bad", {"type": 5})}, "valid": valid_ping()},
        {}, {}, Failure("schema/bad.json", "invalid_schema"),
        id="a schema that breaks the metaschema",
    ),
    pytest.param(
        {"schemas": {"waveMessage": wave()}, "valid": valid_ping()},
        {"examples/sdk/valid/wave-no-times.json": {"type": "wave"}}, WAVE_SDK,
        Failure("sdk/valid/wave-no-times.json", "rejected"),
        id="an sdk example the schema rejects",
    ),
    pytest.param(
        {"valid": valid_ping()},
        {"examples/valid/bogus-ping.json": {"type": "ping", "id": "p1"}}, {},
        Failure("valid/bogus-ping.json", "unknown_kind"),
        id="an example named for no known kind",
    ),
    pytest.param(
        {"valid": valid_ping()},
        {"examples/sdk/valid/wave-twice.json": {"type": "wave", "times": 2}}, WAVE_SDK,
        Failure("sdk/valid/wave-twice.json", "missing_schema"),
        id="an example whose schema file is missing",
    ),
    pytest.param(
        {"valid": valid_ping()},
        {"schema/broken.json": '{"title": '}, {},
        Failure("schema/broken.json", "unreadable_schema"),
        id="a schema file that is not json",
    ),
    pytest.param(
        {
            "schemas": {
                "openedEvent": typed("openedEvent", "opened"),
                "message": one_of("message", "ping"),
                "runMessage": one_of("runMessage", "ping", "openedEvent"),
            },
            "valid": valid_ping(),
        },
        {}, {"events": {"opened": "openedEvent.json"}},
        Failure("schema/openedEvent.json", "not_in_message"),
        id="an sdk event listed in the run message union",
    ),
]


@pytest.mark.parametrize("root_given, files, options, failure", BROKEN)
def test_one_broken_thing_is_one_failure(make_root, root_given, files, options, failure):
    root = make_root(**root_given)
    for path, content in files.items():
        if isinstance(content, str):
            (root / path).write_text(content)
        else:
            write(root / path, content)

    assert check(root, **options) == [failure]
