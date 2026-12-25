#!/usr/bin/env bash
# times.sh <puckc> [<puckc> ...]: seconds of a first link, a link again, a first check and a check again by each compiler,
# on the sources of HEAD, one at a time. TURNS=n takes n turns (3); the order changes in each. Run nothing beside it.
set -u; cd "$(git rev-parse --show-toplevel)" || exit 1
paths="src/puckc src/compiler src/std src/stub/win src/stub/test-root src/stub/faults.puck src/stub/gates.puck src/stub/cas.puck src/stub/installs.puck src/stub/terminal.puck"
[ $# -gt 0 ] || { sed -n 2,3p "$0"; exit 1; }
platform=linux; case "$(uname -s)" in MINGW*|MSYS*) platform=windows;; esac
work=out/measuring/times; rm -rf "$work"; all=(); for x in "$@"; do all+=("$(realpath "$x")"); done
for k in "${!all[@]}"; do mkdir -p "$work/$k/tree"; git archive HEAD | tar -x -C "$work/$k/tree"; done
timed(){ local what=$1; shift; local from=$(date +%s%N); "$@" > ../said.txt 2>&1; local code=$?; local t=$(( ($(date +%s%N) - from) / 10000000 ))
  printf '%-12s %s: %d.%02d s, exit %d %s\n' "$what" "$name" $((t / 100)) $((t % 100)) $code "$(grep -o 'on [0-9]* inputs' ../said.txt)"; }
for ((turn = 0; turn < ${TURNS:-3}; turn++)); do for ((j = 0; j < ${#all[@]}; j++)); do
  k=$(( (j + turn) % ${#all[@]} )); name=$(( k + 1 )); puckc=${all[$k]}
  ( cd "$work/$k/tree" || exit 1; rm -rf out ../made
    timed "first link" "$puckc" link $paths --platform $platform --out ../made/puckc.exe
    timed "link again" "$puckc" link $paths --platform $platform --out ../made/puckc.exe
    rm -rf out; timed "check" "$puckc" check $paths; timed "check again" "$puckc" check $paths )
done; done | tee "$work/times.txt" >&2
echo "Least of each, by the number of the compiler in the call:"; sort -t: -k1,1 -k2,2n "$work/times.txt" | awk -F: '!seen[$1]++'
