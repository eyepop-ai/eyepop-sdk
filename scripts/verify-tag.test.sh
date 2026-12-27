#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
fail=0
check() { # tag expected-output
  got=$(./verify-tag.sh "$1" 2>/dev/null | tr '\n' ' ' || echo ERROR)
  [[ $got == "$2" ]] || { echo "FAIL $1: got $got want $2"; fail=1; }
}
check cs/v5.0.0-dev.1 "tag=v5.0.0-dev.1 languages=cs "
check go/v5.0.0-dev.12 "tag=v5.0.0-dev.12 languages=go "
check v5.0.0-pre.1 "tag=v5.0.0-pre.1 languages=node python go rust cs "
check cs/v5.0.0 "tag=v5.0.0 languages=cs "
check node/v5.0.1-rc.2 "tag=v5.0.1-rc.2 languages=node "
check ruby/v5.0.0-dev.1 ERROR
check cs/v4.0.0-dev.1 ERROR
exit $fail
