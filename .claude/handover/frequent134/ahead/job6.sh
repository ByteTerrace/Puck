#!/bin/bash
# the frequent arm asked first: the written order (133), the table (134 with a patch), and first with the rest by table (l134a)
systemctl --user stop nslgamescanner.service; balooctl6 suspend
trap 'balooctl6 resume; systemctl --user start --no-block nslgamescanner.service' EXIT
W=/home/deck/Source/Puck/.worktrees; D=/home/deck/Source/Puck/.worktrees/l136/out/bench/ahead; mkdir -p $D; rm -f $D/exits
prog() { case $1 in l134t|l134a) echo out/try/puckc;; *) echo bootstrap/seed/puckc;; esac; }
set -- l133 l134t l134a
for s in 1 2 3; do
  for v in "$@"; do (cd $W/$v && env -u PUCK_LLVM_BIN -u PUCK_DXC_BIN taskset -c 4 $(prog $v) measure out/b/ahead.puck --random-seed $s --json --cores 1 > $D/$v-$s.json 2> $D/$v-$s.err; echo "$v-$s exit $? $(date +%T)" >> $D/exits); done
  a=$1; shift; set -- "$@" $a
done
echo job6 done
