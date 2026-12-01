#!/usr/bin/env bash
# usage: verify-registries.sh REGISTRIES
# REGISTRIES is empty (publish nothing), `true` (publish everywhere), or a comma list of ecosystems.
set -euo pipefail

registries=${1-}
known='(node|python|go|rust|cs)'
# One anchored match over the whole value: a newline would let a second line rewrite the step's outputs.
[[ -z $registries || $registries =~ ^(true|$known(,$known)*)$ ]] || {
  echo "unknown registries '$registries': use true, or a comma list of node, python, go, rust, cs" >&2
  exit 1
}
