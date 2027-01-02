#!/bin/bash
# A compose that is killed, with the moments taken from how long the command takes: bash stopped.sh <puckc> <folder> <world>
P=$1; W=$2; rm -rf $W; mkdir -p $W
s=$(date +%s%N); $P compose $3 --out $W/o-new --cache-at $W/new > $W/said-new 2>&1; echo "an empty cache ends with $?"; e=$(( ($(date +%s%N)-s)/1000000 )); echo "takes $e ms"
for part in 30 60 75 85 90 94 97 99; do t=$(( e*part/100 )); timeout -s KILL $((t/1000)).$(printf %03d $((t%1000))) $P compose $3 --out $W/part$part --cache-at $W/kept > /dev/null 2>&1; echo "after $t ms: $?, $(du -sk $W/kept 2>/dev/null | cut -f1) KiB kept, $(ls $W/kept | wc -l) files"; done 2>/dev/null
$P compose $3 --out $W/o-kept --cache-at $W/kept > $W/said-kept 2>&1; echo "kept ends with $?"
for c in kept new; do (cd $W/o-$c && find o w -type f | sort | xargs sha256sum) > $W/sums-$c; sed "s/o-$c/o/g" $W/said-$c > $W/words-$c; done
wc -l < $W/sums-new; cmp $W/sums-kept $W/sums-new && cmp $W/words-kept $W/words-new && echo "same files, same words"
