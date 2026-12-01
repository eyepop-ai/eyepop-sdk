#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."

dry_run=false
case "${1:-}" in
  "") ;;
  --dry-run) dry_run=true ;;
  *) echo "usage: publish.sh [--dry-run]" >&2; exit 2 ;;
esac
[ "$#" -le 1 ] || { echo "usage: publish.sh [--dry-run]" >&2; exit 2; }

rm -rf artifacts
OUT=artifacts scripts/package.sh
[ "$dry_run" = false ] || exit 0

: "${NUGET_API_KEY:?set NUGET_API_KEY}"
dotnet nuget push artifacts/*.nupkg --source https://api.nuget.org/v3/index.json --api-key "$NUGET_API_KEY" --skip-duplicate
