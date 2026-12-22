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

workspaces=$(node scripts/workspaces.mjs) # "dir name version" lines
[ -n "$workspaces" ] || { echo "no workspaces found" >&2; exit 1; }

case $want in *-*) dist_tag=next ;; *) dist_tag=latest ;; esac

while read -r dir name version; do
  # First, because npm fails even a dry run of a stable version that exists.
  if [ -n "$(npm view "$name@$version" version 2>/dev/null </dev/null)" ]; then
    echo "$name@$version is already published, skipping"
  elif [ "$dry_run" = true ]; then
    npm publish --workspace "$dir" --tag "$dist_tag" --dry-run </dev/null
  else
    npm publish --workspace "$dir" --tag "$dist_tag" --provenance </dev/null
  fi
done <<<"$workspaces"
