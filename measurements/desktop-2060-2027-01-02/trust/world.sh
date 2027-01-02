#!/bin/bash
# Edits of a real world, one on top of the other, each composed and played with the kept and with an empty cache.
# bash world.sh <puckc> <folder>. From the root of a worktree, whose worlds/slice is copied.
P=$1; W=$2; rm -rf $W; mkdir -p $W; cp -r worlds/slice $W/slice; n=0; f=$W/slice/slice.puck
play(){ n=$((n+1)); cmp -s $f $W/last && echo "$1: THE EDIT CHANGED NO TEXT"; cp $f $W/last
  for c in kept new; do [ $c = new ] && rm -rf $W/new; rm -rf $W/o; { $P compose $W/slice --out $W/o --cache-at $W/$c; echo "compose ends with $?"; (cd $W/o && find o w -type f 2>/dev/null | sort | xargs sha256sum)
    $P run $W/slice --fresh --headless --ticks 300 --seed 7 --out $W/r --cache-at $W/$c; echo "run ends with $?"; sha256sum < $W/r/run/slice/state.txt; } > $W/said-$c 2> $W/told-$c; cat $W/told-$c >> $W/said-$c; done
  # How long it took is no result.
  for c in kept new; do sed -E '/ (ticks|instants) took /d' $W/said-$c > $W/words-$c; done
  r=same; cmp -s $W/words-kept $W/words-new || { r=DIFFERS; cp $W/words-kept $W/kept-$n; cp $W/words-new $W/new-$n.txt; }; echo "$n $r: $1 | $(grep 'ends with' $W/said-new | tr '\n' ' ') $(sha256sum < $W/r/run/slice/state.txt | cut -c1-10)"; }
play "as it is"
sed -i 's/^  ticks: u32 = 0$/  ticks: u32 = 0\n  extra: u64 = 0/' $f; play "a member comes"
cp worlds/slice/slice.puck $f; play "the older text again"
sed -i 's/^  vel: fixed64x2 = (0, 0)$/  vel: fixed64x2 = (1, 0)/' $f; play "a member begins with another number"
sed -i 's/^  strokes: u32 = 0 .*$//; s/^  since: u32 = 0 .*$/  strokes: u32 = 0\n  since: u32 = 0/' $f; play "a member changes its place"
