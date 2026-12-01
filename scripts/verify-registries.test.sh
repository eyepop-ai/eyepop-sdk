#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
fail=0
check() { # registries expected(ok|ERROR)
  got=ok
  ./verify-registries.sh "$1" 2>/dev/null || got=ERROR
  [[ $got == "$2" ]] || { echo "FAIL '$1': got $got want $2"; fail=1; }
}
check "" ok
check true ok
check cs ok
check cs,node ok
check node,python,go,rust,cs ok
check pyton ERROR
check cs,pyton ERROR
check true,cs ERROR
check cs,true ERROR
check cs, ERROR
check ,cs ERROR
check cs,,node ERROR
check CS ERROR
check "cs, node" ERROR
check $'cs\nregistries=true' ERROR
check $'cs\n' ERROR
exit $fail
