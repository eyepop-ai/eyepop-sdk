#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"

# Each union is its own top-level type: under one shared root, quicktype merges them into one loose type.
wire=(command message)
shared=(runResult runStatus runEnd config datasetStatus errorCode statusState)

quicktype() {
  local sources=()
  for schema in "${schemas[@]}"; do sources+=(--src "schema/$schema.json"); done
  npx quicktype --src-lang schema "${sources[@]}" --quiet "$@"
}

schemas=("${wire[@]}" "${shared[@]}")
quicktype --lang typescript --just-types --prefer-unions -o ../node/packages/pipeline/src/protocol.generated.ts
quicktype --lang python --python-version 3.10 --no-nice-property-names -o ../python/src/eyepop/protocol.py
quicktype --lang go --package protocol --enum-type-name-suffix --omit-empty -o ../go/internal/protocol/protocol.go
# The header lists how to read and write every type. Go keeps its first line, which marks the file as generated.
sed -i.bak '1,/^from /{/^#/d;}' ../python/src/eyepop/protocol.py && rm ../python/src/eyepop/protocol.py.bak
sed -i.bak '2,/^package /{/^\/\//d;}' ../go/internal/protocol/protocol.go && rm ../go/internal/protocol/protocol.go.bak
gofmt -w ../go/internal/protocol/protocol.go

# Rust writes ErrorCode and StatusState by hand, each with Other(String) for a value EyePop adds later.
schemas=("${wire[@]}" runResult runStatus runEnd config datasetStatus)
quicktype --lang rust --no-leading-comments --visibility public --skip-serializing-none -o ../rust/crates/eyepop/src/protocol.rs

# C# writes the shared types by hand, with .NET types such as TimeSpan.
schemas=("${wire[@]}")
quicktype --lang cs --namespace EyePop.Protocol --csharp-version 14 --framework SystemTextJson --array-type list --features attributes-only --no-dateonly-timeonly-converters -o ../cs/src/EyePop/Protocol.generated.cs
# The auto-generated header turns nullable annotations off, and members the schema does not describe have no doc comment.
sed -i.bak "1a\\
#nullable enable annotations\\
#pragma warning disable CS1591
" ../cs/src/EyePop/Protocol.generated.cs && rm ../cs/src/EyePop/Protocol.generated.cs.bak
