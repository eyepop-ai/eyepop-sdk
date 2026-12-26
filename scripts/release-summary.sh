#!/usr/bin/env bash
set -euo pipefail

echo "${NEEDS:?set NEEDS}" | jq -r 'to_entries[] | "- \(.key): \(.value.result)"' | tee -a "${GITHUB_STEP_SUMMARY:-/dev/null}"
# Skipped on purpose: the build of an SDK the release does not name, and its publish job, which also skips on any
# event but a release and for a language that is not in the publish list.
echo "$NEEDS" | jq -e --arg event "${GITHUB_EVENT_NAME:?set GITHUB_EVENT_NAME}" '
  .["verify-tag"].outputs as $release
  | ($release.languages // "" | split(" ")) as $built
  | ($release.publish // "" | split(" ") | map("publish-" + .)) as $published
  | all(to_entries[]; .value.result == "success"
      or (.value.result == "skipped" and (
        if .key | startswith("publish-") then $event != "release" or (.key | IN($published[]) | not)
        else .key | IN($built[]) | not end)))' >/dev/null
