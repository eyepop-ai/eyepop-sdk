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
: "${TAG:?set TAG, e.g. v5.0.0}"

scripts/build.sh
uvx twine check dist/*
[ "$dry_run" = false ] || exit 0

# A rebuild changes the hashes, and uv refuses an uploaded file whose hash differs, so a re-run skips those by name.
published=$(curl -sSf --max-time 20 -H 'Accept: application/vnd.pypi.simple.v1+json' https://pypi.org/simple/eyepop/ | jq -r '.files[].filename')
for file in dist/*; do
  if grep -qxF "${file##*/}" <<<"$published"; then
    echo "${file##*/} is already on PyPI, skipping"
    rm "$file"
  fi
done
[ -n "$(ls dist)" ] || exit 0

uv publish --trusted-publishing always --check-url https://pypi.org/simple/
