#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."

dry_run=false
if [ "$#" -eq 1 ] && [ "$1" = --dry-run ]; then
  dry_run=true
elif [ "$#" -ne 0 ]; then
  echo "usage: publish.sh [--dry-run]" >&2
  exit 2
fi
: "${TAG:?set TAG, e.g. v4.0.0}"

scripts/build.sh
uvx twine check dist/*
[ "$dry_run" = false ] || exit 0

uv publish --trusted-publishing always --check-url https://pypi.org/simple/
