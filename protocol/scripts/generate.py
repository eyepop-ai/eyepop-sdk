import json
import subprocess
import sys
from pathlib import Path

from codegen import ROOTS, SchemaError, generate, load_schemas

ROOT = Path(__file__).resolve().parent.parent
TARGETS = {
    "python": ROOT.parent / "python" / "src" / "eyepop" / "protocol.py",
    "rust": ROOT.parent / "rust" / "crates" / "eyepop" / "src" / "protocol.rs",
    "go": ROOT.parent / "go" / "protocol.go",
    "csharp": ROOT.parent / "cs" / "src" / "EyePop" / "Protocol.g.cs",
}
FORMATTERS = {"go": ["gofmt"]}


def render(language: str, source: str) -> str:
    if language not in FORMATTERS:
        return source
    return subprocess.run(FORMATTERS[language], input=source, capture_output=True, text=True, check=True).stdout


def main() -> int:
    try:
        generated = generate(load_schemas(ROOT / "schema"), ROOTS, json.loads((ROOT / "public.json").read_text(encoding="utf-8")))
    except SchemaError as error:
        print(f"error: {error}", file=sys.stderr)
        return 1
    for language, path in TARGETS.items():
        path.write_text(render(language, generated[language]), encoding="utf-8")
    return 0


if __name__ == "__main__":
    sys.exit(main())
