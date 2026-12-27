#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"

# Each union is its own top-level type: under one shared root, quicktype merges them into one loose type.
schemas=(command message runResult runStatus runEnd config errorCode)
sources=()
for schema in "${schemas[@]}"; do sources+=(--src "schema/$schema.json"); done

quicktype() { npx quicktype --src-lang schema "${sources[@]}" --quiet "$@"; }

quicktype --lang typescript --just-types --prefer-unions -o ../node/packages/pipeline/src/protocol.generated.ts
quicktype --lang python --python-version 3.10 --no-nice-property-names -o ../python/src/eyepop/protocol.py
quicktype --lang go --package protocol --enum-type-name-suffix --omit-empty -o ../go/internal/protocol/protocol.go
quicktype --lang rust --visibility public --skip-serializing-none -o ../rust/crates/eyepop/src/protocol.rs
gofmt -w ../go/internal/protocol/protocol.go
