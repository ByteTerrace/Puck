#!/bin/bash
# One program, one cache, and each command with other options than the one before: kept against an empty cache.
# bash options.sh <folder with row.txt played once> <puckc> <folder>
D=$1; P=$2; W=$3; rm -rf $W; mkdir -p $W/s; cp $D/*.puck $W/s; cat >> $W/s/deep.puck <<'X'
fn spare(n: u32) -> u32 {
  if n > 3 { return 1 } else { return 2 }
}
property(n: u32) { spare(n = n) < 3 }
X
F=$(ls $W/s/*.puck); n=0
while read -r line; do n=$((n+1))
  for c in kept new; do [ $c = new ] && rm -rf $W/new; rm -f $W/x; o=""; case "$line" in link*) o="--out-file $W/x";; esac
    set -- $line; verb=$1; shift
    { $P $verb $F "$@" $o --cache-at $W/$c; echo "ends with $?"; [ -f $W/x ] && sha256sum < $W/x; } > $W/said-$c 2>&1; done
  r=same; cmp -s $W/said-kept $W/said-new || { r=DIFFERS; cp $W/said-kept $W/kept-$n; cp $W/said-new $W/new-$n.txt; }
  echo "$n $r: $line | $(grep 'ends with' $W/said-new) $(tail -1 $W/said-new | cut -c1-10)"
done <<'X'
link --platform windows
link --platform windows --reveals
link --platform windows --isa upper
link --platform windows --cores 1
link --platform linux
link --platform windows --subsystem gui
link --platform windows --product One --company Two --description Three --version 1.2.3.4
link --platform windows --product One --company Two --description Three --version 1.2.3.5
link --platform windows --hashes 7
link --platform windows
check
check --platform web
check --unjudged
check --one-way
check --passes
check --processor least
check --isa baseline --cores 1
check --scribble
check --json
check
X
