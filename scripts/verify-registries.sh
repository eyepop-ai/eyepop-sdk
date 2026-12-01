#!/usr/bin/env bash
# usage: verify-registries.sh REGISTRIES
# REGISTRIES is empty (publish nothing), `true` (publish everywhere), or a comma list of ecosystems.
set -euo pipefail

registries=${1-}
[[ -n $registries && $registries != true ]] || exit 0

# The extra comma keeps read from swallowing an empty last item ("cs," is an error).
IFS=, read -ra items <<< "$registries,"
for item in "${items[@]}"; do
  case $item in
    node | python | go | rust | cs) ;;
    *)
      echo "unknown registry '$item': use true, or a comma list of node, python, go, rust, cs" >&2
      exit 1
      ;;
  esac
done
