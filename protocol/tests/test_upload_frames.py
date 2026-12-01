import json
from pathlib import Path

import pytest
from conftest import repo_validator

ROOT = Path(__file__).parent.parent
CASES = json.loads((ROOT / "examples" / "uploadFrames.json").read_text(encoding="utf-8"))
KINDS = {"chunk": 0x01, "combined": 0x02}


def split_raw(frame: bytes) -> tuple[int, bytes | None, bytes]:
    """The layout in docs/sdk-interface.md: the kind byte, then for a combined frame the length, the header and the media."""
    kind, rest = frame[0], frame[1:]
    if kind == KINDS["chunk"]:
        return kind, None, rest
    length = int.from_bytes(rest[:4], "big")
    return kind, rest[4 : 4 + length], rest[4 + length :]


def split(frame: bytes) -> tuple[int, object, bytes]:
    kind, header, media = split_raw(frame)
    return kind, None if header is None else json.loads(header.decode("utf-8")), media


def test_the_fixture_covers_both_kinds():
    assert {case["kind"] for case in CASES} == set(KINDS)


@pytest.mark.parametrize("case", CASES, ids=lambda c: c["name"])
def test_a_frame_splits_into_the_kind_header_and_media_the_case_states(case):
    kind, header, media = split(bytes.fromhex(case["frame"]))

    assert (kind, header, media.hex()) == (KINDS[case["kind"]], case.get("header"), case["media"])


@pytest.mark.parametrize("case", [c for c in CASES if c["kind"] == "combined"], ids=lambda c: c["name"])
def test_a_combined_header_is_a_valid_command(case):
    assert repo_validator("command.json").is_valid(case["header"])


def test_a_header_holds_raw_utf_8_so_a_length_in_characters_is_wrong():
    headers = [split_raw(bytes.fromhex(c["frame"]))[1] for c in CASES if c["kind"] == "combined"]

    assert any(len(header.decode("utf-8")) < len(header) for header in headers)
