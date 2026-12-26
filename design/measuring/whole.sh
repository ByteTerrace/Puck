#!/usr/bin/env bash
# whole.sh <old tree> <old compiler> <new tree> <new compiler> [<cpu>]: does a change of the compiler move whole programs?
# Each side, in a tree of its own, builds src/std from a store without results, and runs nightshift and cells at one
# thread; TURNS=n takes n turns (7), the order changes in each. Says the middle, the least and the most. Run it alone.
#
# Each side gets the lines that its own compiler has proved: bootstrap/seed/lines belongs to the seed, and any other
# compiler proves them anew, which took more than half of a build that was read as slower code. src/std has to be the
# same in both trees for the build to say something of the compiler. Linux, with perf.
set -u; [ $# -ge 4 ] || { sed -n 2,4p "$0"; exit 1; }
top=$(git rev-parse --show-toplevel) || exit 1; work=$top/out/measuring/whole; rm -rf "$work"; mkdir -p "$work"
tree=("$(realpath "$1")" "$(realpath "$3")"); made=("$(realpath "$2")" "$(realpath "$4")"); cpu=${5:-0}; name=(old new)
diff -rq "${tree[0]}/src/std" "${tree[1]}/src/std" > /dev/null || echo "src/std differs between the trees: the build says nothing of the compiler alone"
fail(){ echo "${name[$1]}: $2 failed"; tail -3 "$work/said"; exit 1; }
for s in 0 1; do
  (cd "${tree[$s]}" && "${made[$s]}" build src/std --kept-at "$work/first$s" --out "$work/o") > "$work/said" 2>&1 || fail $s "the first build"
  mkdir "$work/lines$s"; [ ! -f "$work/first$s/lines" ] || cp "$work/first$s/lines" "$work/lines$s/" # A seed has proved none.
done
ran(){ (cd "${tree[$1]}" && taskset -c "$cpu" "${made[$1]}" run "worlds/$2" --fresh --seed 7 --ticks 36000 --cores 1 --out "$work/w$1") > "$work/said" 2>&1 || fail $1 "$2"
  echo "$2-ns-a-tick ${name[$1]} $(grep -o 'ticks took [0-9]*' "$work/said" | grep -o '[0-9]*$' | head -1)" >> "$work/rows"; }
for ((turn = 0; turn < ${TURNS:-7}; turn++)); do for j in 0 1; do
  s=$(( (turn + j) % 2 )); rm -rf "$work/k" "$work/o"; cp -r "$work/lines$s" "$work/k"
  (cd "${tree[$s]}" && taskset -c "$cpu" perf stat -x, -o "$work/p" -e cycles:u,instructions:u "${made[$s]}" build src/std --cores 1 --kept-at "$work/k" --out "$work/o") > "$work/said" 2>&1 || fail $s "a build"
  awk -F, -v n="${name[$s]}" '/^[0-9]/ { split($3, e, ":"); printf "build-M-%s %s %.0f\n", e[1], n, $1 / 1e6 }' "$work/p" >> "$work/rows"
  ran $s nightshift; ran $s cells
done; done
for row in $(cut -d' ' -f1 "$work/rows" | sort -u); do
  for n in old new; do grep "^$row $n " "$work/rows" | cut -d' ' -f3 | sort -n | awk -v n=$n '{ v[NR] = $1 } END { printf "%s %d (%d-%d)  ", n, v[int((NR + 1) / 2)], v[1], v[NR] }'; done | sed "s/^/$row: /"; echo
done
