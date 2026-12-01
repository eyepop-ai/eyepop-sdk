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

rm -rf artifacts
OUT=artifacts scripts/package.sh
[ "$dry_run" = false ] || exit 0

: "${NUGET_API_KEY:?set NUGET_API_KEY}"
dotnet nuget push artifacts/*.nupkg --source https://api.nuget.org/v3/index.json --api-key "$NUGET_API_KEY" --skip-duplicate
