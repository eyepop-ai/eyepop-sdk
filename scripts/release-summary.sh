#!/usr/bin/env bash
set -euo pipefail

echo "${NEEDS:?set NEEDS}" | jq -r 'to_entries[] | "- \(.key): \(.value.result)"' | tee -a "${GITHUB_STEP_SUMMARY:-/dev/null}"
# A publish job is skipped on purpose on any event but a release, and for a language that is not in the publish list.
echo "$NEEDS" | jq -e --arg event "${GITHUB_EVENT_NAME:?set GITHUB_EVENT_NAME}" '
  (.["verify-tag"].outputs.publish // "" | split(" ") | map("publish-" + .)) as $on
  | all(to_entries[]; .value.result == "success"
      or (.value.result == "skipped" and (.key | startswith("publish-"))
        and ($event != "release" or (.key | IN($on[]) | not))))' >/dev/null
