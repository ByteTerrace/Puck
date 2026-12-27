#!/bin/bash
# Ticks of three worlds by the old compiler and by the new one in turn: bash ticks.sh <old puckc> <new puckc> <turns>
# Run it at the root of the checkout whose sources both compile. It prints, in ns, the world's own code and the node, and
# the states, which have to be the same.
o=$PWD/out/counts; mkdir -p $o
for w in stroll:723600 shoal:723600 cells:72000; do n=${w#*:}; w=${w%:*}
  for t in $(seq $3); do for by in old new; do p=$1; [ $by = new ] && p=$2
    $p run worlds/$w --fresh --ticks $n --seed 7 --out $o/s-$by > $o/hand.txt 2>&1; c=$?
    a=$(sed -n 's/.*ticks took \([0-9]*\) ns each.*/\1/p' $o/hand.txt); i=$(sed -n 's/.*instants took \([0-9]*\) ns each.*/\1/p' $o/hand.txt)
    echo "$w $by $a $((i - a)) $c $(sed -n "s/^$w tick.*holds \([0-9a-f]\{8\}\).*/\1/p" $o/hand.txt)"
  done; done
done | awk '{ k = $1 " " $2; w[k] = w[k] " " $3; n[k] = n[k] " " $4; h[$1] = h[$1] " " $6; if ($5) print "FAULT", $0 }
  END { for (k in w) print k ": world" w[k] " | node" n[k]; for (k in h) print k, h[k] }' | sort
