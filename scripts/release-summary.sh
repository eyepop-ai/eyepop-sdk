#!/usr/bin/env bash
set -euo pipefail

echo "${NEEDS:?set NEEDS}" | jq -r 'to_entries[] | "- \(.key): \(.value.result)"' | tee -a "${GITHUB_STEP_SUMMARY:-/dev/null}"
# Only a published release publishes, so on any other event the publish jobs are skipped.
echo "$NEEDS" | jq -e --arg event "${GITHUB_EVENT_NAME:?set GITHUB_EVENT_NAME}" '
  all(to_entries[]; .value.result == "success"
    or ($event != "release" and (.key | startswith("publish-")) and .value.result == "skipped"))' >/dev/null
