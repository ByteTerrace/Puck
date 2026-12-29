#!/bin/bash
# matches of 10, 12 and 16 runs, arms with calls: the written order (133), halving and the table (134 with a patch)
while ! grep -q 'job6 done' /home/deck/Source/Puck/.worktrees/l136/out/bench/job6.log; do sleep 5; done; sleep 8
systemctl --user stop nslgamescanner.service; balooctl6 suspend
trap 'balooctl6 resume; systemctl --user start --no-block nslgamescanner.service' EXIT
W=/home/deck/Source/Puck/.worktrees; D=/home/deck/Source/Puck/.worktrees/l136/out/bench/calls; mkdir -p $D; rm -f $D/exits
prog() { case $1 in l134t|l134s) echo out/try/puckc;; *) echo bootstrap/seed/puckc;; esac; }
set -- l133 l134s l134t
for s in 1 2 3; do
  for v in "$@"; do (cd $W/$v && env -u PUCK_LLVM_BIN -u PUCK_DXC_BIN taskset -c 4 $(prog $v) measure out/b/calls.puck --random-seed $s --json --cores 1 > $D/$v-$s.json 2> $D/$v-$s.err; echo "$v-$s exit $? $(date +%T)" >> $D/exits); done
  a=$1; shift; set -- "$@" $a
done
echo job7 done
