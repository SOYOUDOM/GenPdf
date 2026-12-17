#!/bin/bash
# usage: tools/AuditHarness/run.sh [case...]   (no case = all; T=seconds per case, default 120)
# Every case runs in its own process with a timeout and a 2 GB GC heap limit, so a hang, a stack overflow or a
# memory bomb shows as TIMEOUT / CRASH instead of killing the whole run.
D=$(cd "$(dirname "$0")" && pwd); BIN=$D/bin/Release/net8.0/audit.dll
[ -f "$BIN" ] || dotnet build "$D" -c Release >/dev/null || exit 1
cases="$@"; [ -z "$cases" ] && cases=$(dotnet "$BIN" list)
for c in $cases; do
  out=$(DOTNET_GCHeapHardLimit=0x80000000 timeout ${T:-120} dotnet "$BIN" "$c" 2>&1); rc=$?
  line=$(echo "$out" | grep "^RESULT" | tail -1)
  if [ $rc -eq 124 ]; then echo "RESULT $c TIMEOUT"
  elif [ -z "$line" ]; then echo "RESULT $c CRASH rc=$rc $(echo "$out" | grep -m3 -E 'Stack overflow|OutOfMemory|Unhandled|Fatal' | tr '\n' ' ' | cut -c1-200)"
  else echo "$line" | cut -c1-400; fi
done
