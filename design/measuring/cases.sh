#!/usr/bin/env bash
# cases.sh <puckc> [<puckc> ...]: seconds of `check --each cases` by each compiler, with what passed cached, for each
# number of workers in CORES ("1 2 4 8"), then with an empty cache, where each command starts with an empty folder.
# TURNS=n takes n turns (3). An older compiler says "otherwise" of the cases that are newer than it.
set -u; cd "$(git rev-parse --show-toplevel)" || exit 1; [ $# -gt 0 ] || { sed -n 2,4p "$0"; exit 1; }
work=out/measuring/cases; rm -rf "$work"; mkdir -p "$work"
timed(){ local what=$1; shift; local from=$(date +%s%N); "$@" > "$work/said.txt" 2>&1; local code=$?; local t=$(( ($(date +%s%N) - from) / 10000000 ))
  printf '%s: %d.%02d s, exit %d | %s\n' "$what" $((t / 100)) $((t % 100)) $code "$(grep 'programs say' "$work/said.txt" | tail -1)"; }
k=0; for puckc in "$@"; do k=$((k + 1)); timed "$k untimed" "$puckc" check --each cases --cache-at "$work/cache$k" > /dev/null; done
for ((turn = 0; turn < ${TURNS:-3}; turn++)); do k=0; for puckc in "$@"; do k=$((k + 1))
  for cores in ${CORES:-1 2 4 8}; do timed "$k with $cores workers" "$puckc" check --each cases --cache-at "$work/cache$k" --cores "$cores"; done
  for cores in 1 4; do rm -rf "$work/none"; timed "$k with $cores workers, empty cache" "$puckc" check --each cases --cache-at "$work/none" --cores "$cores"; done
done; done | tee "$work/times.txt" >&2
echo "Least of each, by the number of the compiler in the call:"; sort -t: -k1,1 -k2,2n "$work/times.txt" | awk -F: '!seen[$1]++'
