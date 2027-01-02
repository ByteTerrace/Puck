#!/bin/bash
# Edits of the library and the compiler one on top of the other, each followed by a link of the compiler with the kept and
# with an empty cache. bash large.sh <puckc> <folder>. From the root of a worktree of its own: it changes src and puts it back.
P=$1; W=$2; rm -rf $W; mkdir -p $W; t=src/std/text/texts.puck; v=src/std/collections/supplies.puck; k=src/compiler/steps/keptfacts.puck
for f in $t $v $k; do cp $f $W/$(basename $f); done; n=0; last=
L="src/std $(cat programs/compiler/Windows.sources programs/providers/Windows.sources | grep -v '^#' | tr '\n' ' ')"
play(){ n=$((n+1)); for c in kept new; do [ $c = new ] && rm -rf $W/new; rm -f $W/x.exe; s=$(date +%s); $P link $L --platform windows --out-file $W/x.exe --cache-at $W/$c > $W/said-$c 2> $W/told-$c; echo "link ends with $?" >> $W/said-$c; cat $W/told-$c >> $W/said-$c; sha256sum < $W/x.exe >> $W/said-$c; echo "  $c $(( $(date +%s)-s )) s"; done
  r=same; cmp -s $W/said-kept $W/said-new || { r=DIFFERS; cp $W/said-kept $W/kept-$n; cp $W/said-new $W/new-$n.txt; }
  now=$(tail -1 $W/said-new | cut -c1-10); [ "$now" = "$last" ] && r="$r, THE EDIT CHANGES NOTHING"; last=$now; echo "$n $r: $1 | $(grep 'ends with' $W/said-new) $now"; }
play "as it is"
sed -i "743s/c == ' '/c == ' ' or c == '\\\\u{c}'/" $t; cmp -s $t $W/texts.puck && echo "NO EDIT"; play "a body of Texts"
sed -i 's/^const most_short: u32 = 15$/const most_short: u32 = 14/' $k; cmp -s $k $W/keptfacts.puck && echo "NO EDIT"; play "a constant of KeptFacts"
sed -i '/^export struct Supply/,/^}/s/^}/  spare: u32 = 0\n}/' $v; cmp -s $v $W/supplies.puck && echo "NO EDIT"; play "a member comes to Supplies.Supply"
for f in $t $v $k; do cp $W/$(basename $f) $f; done; play "all taken back"
