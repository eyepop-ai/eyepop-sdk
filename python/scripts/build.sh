#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."

# Without TAG, setuptools-scm falls back to the version in pyproject.toml.
[ -z "${TAG:-}" ] || export SETUPTOOLS_SCM_PRETEND_VERSION=$(../scripts/version.sh "$TAG" pypi)

rm -rf dist
uv build
