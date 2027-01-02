#!/bin/bash
# one.sh <log> <tree> <command...>: runs one command alone, appends its exit, time and peak memory
log=$1; tree=$2; shift 2
echo "\$ $*" > "$log"
systemd-run --user --wait --pipe --collect -p MemoryAccounting=yes --working-directory="$tree" \
  env -u PUCK_DXC_BIN -u PUCK_LLVM_BIN "$@" >> "$log" 2>&1 < /dev/null
code=$?
echo "== exit $code" >> "$log"
echo "$(basename $log .txt) exit $code | $(grep -aE 'Service runtime|Memory peak' "$log" | tr -s ' ' | tr '\n' ' ')"
exit $code
