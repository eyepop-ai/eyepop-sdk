#!/usr/bin/env bash
# usage: verify-tag.sh [language/]vX.Y.Z
# Prints tag= (without the language) and languages= (the SDKs this release builds) for $GITHUB_OUTPUT.
set -euo pipefail
cd "$(dirname "$0")"

release_tag=${1:?usage: verify-tag.sh [language/]vX.Y.Z}
if [[ $release_tag == */* ]]; then
  languages=${release_tag%%/*}
  tag=${release_tag#*/}
  [[ $languages =~ ^(node|python|go|rust|cs)$ ]] || { echo "$languages is not an SDK" >&2; exit 1; }
  # Each SDK takes its own dev releases while it is written; pre, rc and stable releases cover every SDK.
  [[ $tag == *-dev.* ]] || { echo "only a dev release names one SDK: $release_tag" >&2; exit 1; }
else
  languages="node python go rust cs"
  tag=$release_tag
fi
# Earlier majors are the previous SDKs on PyPI, and the Go module path ends in /v5.
[[ $tag == v5.* ]] || { echo "$tag is not a version 5 tag" >&2; exit 1; }
for ecosystem in npm pypi cargo nuget go-tag; do
  # Assign first: a failure inside echo "$(...)" would not stop the script.
  version=$(./version.sh "$tag" "$ecosystem")
  echo "$ecosystem: $version" >&2
done
echo "tag=$tag"
echo "languages=$languages"
