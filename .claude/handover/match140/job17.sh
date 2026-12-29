#!/bin/bash
# the match table in a loop from 5 and from 6 runs on, against 140 and 139; then what is left of job16
N=/home/deck/Source/Puck/.worktrees/l136/out/bench; W=/home/deck/Source/Puck/.worktrees
while ! grep -q 'SUITE done' $N/job16.log; do sleep 1; done
old=$(pgrep -f "^bash $N/job16.sh"); kill $old; for c in $(pgrep -P $old); do kill $c; done; sleep 3
for c in $(pgrep -f "$W/l140/out/fresh"); do echo "still runs: $c"; done; sleep 5
systemctl --user stop nslgamescanner.service; balooctl6 suspend
trap 'balooctl6 resume; systemctl --user start --no-block nslgamescanner.service' EXIT
for n in 5 6; do (cd $W/l140t$n && mkdir -p out/b && cp $W/l140/out/b/*.puck out/b/ && env -u PUCK_LLVM_BIN -u PUCK_DXC_BIN bootstrap/seed/puckc seed --make out/try > $N/t$n-make.txt 2>&1; echo "make $n exit $? $(sha256sum out/try/puckc | cut -c1-12)"); done; sleep 5
D=$N/t140; mkdir -p $D; rm -f $D/exits
prog() { case $1 in l140t*) echo out/try/puckc;; *) echo bootstrap/seed/puckc;; esac; }
rows() { f=$1; shift; for s in 1 2 3; do for v in "$@"; do
  (cd $W/$v && env -u PUCK_LLVM_BIN -u PUCK_DXC_BIN taskset -c 4 $(prog $v) measure Frequent.$f out/b/frequent.puck --random-seed $s --json --cores 1 > $D/$v-$f-$s.json 2> $D/$v-$f-$s.err; echo "$v-$f-$s exit $? $(date +%T)" >> $D/exits)
done; a=$1; shift; set -- "$@" $a; done; }
rows runs6 l139 l140 l140t6
rows runs5 l139 l140 l140t5
echo CONSTANT done; date +%T
rm -rf $W/l139/out/fresh; python3 $N/seed140.py; echo SEED done; date +%T
D=$N/m140
rowsm() { for s in 1 2 3; do for v in $([ $s = 2 ] && echo l140 l139 || echo l139 l140); do
  (cd $W/$v && env -u PUCK_LLVM_BIN -u PUCK_DXC_BIN taskset -c 4 bootstrap/seed/puckc measure $2 out/b/$1.puck --random-seed $s --json --cores 1 > $D/$v-$1-$s.json 2> $D/$v-$1-$s.err; echo "$v-$1-$s exit $? $(date +%T)" >> $D/exits)
done; done; }
rowsm ahead "Ahead.in_plain_first_5 Ahead.out_plain_first_5 Ahead.in_ahead_first_5 Ahead.out_ahead_first_5 Ahead.in_plain_middle_5 Ahead.out_plain_middle_5 Ahead.in_ahead_middle_5 Ahead.out_ahead_middle_5 Ahead.in_plain_last_5 Ahead.out_plain_last_5 Ahead.in_ahead_last_5 Ahead.out_ahead_last_5 Ahead.in_plain_first_6 Ahead.out_plain_first_6 Ahead.in_ahead_first_6 Ahead.out_ahead_first_6 Ahead.in_plain_middle_6 Ahead.out_plain_middle_6 Ahead.in_ahead_middle_6 Ahead.out_ahead_middle_6 Ahead.in_plain_last_6 Ahead.out_plain_last_6 Ahead.in_ahead_last_6 Ahead.out_ahead_last_6 Ahead.in_plain_first_7 Ahead.out_plain_first_7 Ahead.in_ahead_first_7 Ahead.out_ahead_first_7 Ahead.in_plain_middle_7 Ahead.out_plain_middle_7 Ahead.in_ahead_middle_7 Ahead.out_ahead_middle_7 Ahead.in_plain_last_7 Ahead.out_plain_last_7 Ahead.in_ahead_last_7 Ahead.out_ahead_last_7 Ahead.out_plain_first_8 Ahead.in_ahead_first_8 Ahead.out_ahead_first_8 Ahead.out_plain_middle_8 Ahead.in_ahead_middle_8 Ahead.out_ahead_middle_8 Ahead.out_plain_last_8 Ahead.in_ahead_last_8 Ahead.out_ahead_last_8 Ahead.out_plain_first_9 Ahead.in_ahead_first_9 Ahead.out_ahead_first_9 Ahead.out_plain_middle_9 Ahead.in_ahead_middle_9 Ahead.out_ahead_middle_9 Ahead.out_plain_last_9 Ahead.in_ahead_last_9 Ahead.out_ahead_last_9"
echo job17 done
