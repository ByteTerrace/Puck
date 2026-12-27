#!/bin/bash
# Compilers in turn on one world, pinned: bash turns.sh <world> <ticks> <turns> <thread> <sibling> <folder> <label=puckc=sources>...
# Each compiler runs in the root of its <sources>. Out come least, median and most of tick and node (ns), user cycles,
# instructions, GHz, and the share of the time that the sibling was busy. The first run of each does not count.
w=$1 n=$2 turns=$3 on=$4 by=$5 o=$6; shift 6; here=$(cd "$(dirname "$0")" && pwd); mkdir -p "$o"; rm -f "$o"/*.tsv "$o"/states
export PUCK_CORES=1
busy() { awk -v c=cpu$by '$1 == c { print $2 + $3 + $4 + $7 + $8, $2 + $3 + $4 + $5 + $6 + $7 + $8 }' /proc/stat; }
for t in $(seq 0 $turns); do for x in "$@"; do IFS== read -r l p s <<< "$x"; cd "$s" || exit 1
  read -r b0 a0 <<< "$(busy)"
  perf stat -x, -o "$o/stat" -e cycles:u,instructions:u,task-clock taskset -c $on "$p" run worlds/$w --fresh --ticks $n --seed 7 --out "$o/out-$l" > "$o/said" 2>&1; c=$?
  read -r b1 a1 <<< "$(busy)"; [ $t = 0 ] && continue
  k=$(sed -n 's/.*ticks took \([0-9]*\) ns each.*/\1/p' "$o/said"); i=$(sed -n 's/.*instants took \([0-9]*\) ns each.*/\1/p' "$o/said")
  echo "$l exit $c holds $(sed -n "s/^$w tick.*holds \([0-9a-f]*\).*/\1/p" "$o/said")" >> "$o/states"
  [ $c = 0 ] || continue
  awk -F, -v k=$k -v m=$((i - k)) -v b=$((b1 - b0)) -v a=$((a1 - a0)) '/cycles/{c=$1}/instructions/{i=$1}/task-clock/{t=$1}
    END{printf "tick_ns %s\nnode_ns %s\nMcycles %.0f\nMinstr %.0f\nGHz %.3f\nsibling_busy %.1f\n",k,m,c/1e6,i/1e6,c/t/1e6,a?100*b/a:0}' "$o/stat" >> "$o/$l.tsv"
done; done
for f in "$o"/*.tsv; do echo "== $(basename "$f" .tsv), thread $on, sibling $by"; python3 "$here/ten.py" "$f"; done; sort "$o/states" | uniq -c
