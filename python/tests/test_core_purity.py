"""The core does no I/O and reads no clock, environment or random source, so its imports and calls
are checked against what a pure module may use."""

import ast
from collections.abc import Iterator
from pathlib import Path

import pytest

import eyepop._core

CORE = Path(eyepop._core.__file__).parent
PURE_MODULES = {
    "collections.abc",
    "copy",
    "dataclasses",
    "datetime",
    "decimal",
    "enum",
    "ipaddress",
    "json",
    "re",
    "typing",
    "urllib.parse",
    "uuid",
}
IMPURE_CALLS = {"now", "utcnow", "today", "uuid1", "uuid4", "open", "print", "input", "__import__"}


def impurities(source: str) -> Iterator[str]:
    for node in ast.walk(ast.parse(source)):
        match node:
            case ast.Import(names):
                yield from (n.name for n in names if n.name not in PURE_MODULES)
            case ast.ImportFrom(module=module) if module not in PURE_MODULES:
                if module is None or module.split(".")[0] != "eyepop":
                    yield f"from {module}"
                elif module not in ("eyepop", "eyepop.protocol") and "_core" not in module:
                    yield f"from {module}"
            case ast.Call(func=ast.Name(id=name) | ast.Attribute(attr=name)):
                if name in IMPURE_CALLS:
                    yield f"{name}()"
            case ast.Global():
                yield "global"
            case _:
                pass


@pytest.mark.parametrize("path", sorted(CORE.glob("**/*.py")), ids=lambda path: path.stem)
def test_a_core_module_uses_nothing_impure(path: Path):
    assert list(impurities(path.read_text(encoding="utf-8"))) == []


@pytest.mark.parametrize(
    "source",
    [
        "import time",
        "import os.path",
        "from random import random",
        "from eyepop.shell import socket",
        "datetime.now()",
        "uuid.uuid4()",
        "open('f')",
    ],
)
def test_the_scan_finds_an_impure_use(source: str):
    assert list(impurities(source))
