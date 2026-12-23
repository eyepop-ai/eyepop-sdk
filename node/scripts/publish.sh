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
want=$(../scripts/version.sh "${TAG:?set TAG, e.g. v5.0.0}" npm)

# shellcheck source=node/scripts/stamped-build.sh
source scripts/stamped-build.sh

name=$(node -p "require('./packages/pipeline/package.json').name")

case $want in *-*) dist_tag=next ;; *) dist_tag=latest ;; esac

# First, because npm fails even a dry run of a stable version that exists.
if [ -n "$(npm view "$name@$want" version 2>/dev/null)" ]; then
  echo "$name@$want is already published, skipping"
elif [ "$dry_run" = true ]; then
  npm publish --workspace packages/pipeline --tag "$dist_tag" --dry-run
else
  npm publish --workspace packages/pipeline --tag "$dist_tag" --provenance
fi
