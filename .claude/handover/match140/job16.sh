#!/bin/bash
# landing 140 against 139: the matches whose code changed, then the suite, the self-build, and last the matches with an arm asked ahead
N=/home/deck/Source/Puck/.worktrees/l136/out/bench; W=/home/deck/Source/Puck/.worktrees
systemctl --user stop nslgamescanner.service; balooctl6 suspend
trap 'balooctl6 resume; systemctl --user start --no-block nslgamescanner.service' EXIT
D=$N/m140; mkdir -p $D; rm -f $D/exits
rows() { for s in 1 2 3; do for v in $([ $s = 2 ] && echo l140 l139 || echo l139 l140); do
  (cd $W/$v && env -u PUCK_LLVM_BIN -u PUCK_DXC_BIN taskset -c 4 bootstrap/seed/puckc measure $2 out/b/$1.puck --random-seed $s --json --cores 1 > $D/$v-$1-$s.json 2> $D/$v-$1-$s.err; echo "$v-$1-$s exit $? $(date +%T)" >> $D/exits)
done; done; }
rows calls "Calls.out_none_10_even_0 Calls.out_none_10_first_80 Calls.out_none_10_first_95 Calls.out_none_10_last_80 Calls.out_none_10_last_95 Calls.out_one_10_even_0 Calls.out_one_10_first_80 Calls.out_one_10_first_95 Calls.out_one_10_last_80 Calls.out_one_10_last_95 Calls.out_all_10_even_0 Calls.out_all_10_first_80 Calls.out_all_10_first_95 Calls.out_all_10_last_80 Calls.out_all_10_last_95"
rows eleven "Eleven.out_none_11_even_0 Eleven.out_none_11_first_80 Eleven.out_none_11_first_95 Eleven.out_none_11_last_80 Eleven.out_none_11_last_95 Eleven.out_one_11_even_0 Eleven.out_one_11_first_80 Eleven.out_one_11_first_95 Eleven.out_one_11_last_80 Eleven.out_one_11_last_95 Eleven.out_all_11_even_0 Eleven.out_all_11_first_80 Eleven.out_all_11_first_95 Eleven.out_all_11_last_80 Eleven.out_all_11_last_95"
rows frequent "Frequent.runs4 Frequent.runs5 Frequent.runs6 Frequent.runs7"
echo MATCH done; date +%T
if ! cmp -s $N/suite/upper-l139 $N/suite/upper-l140; then bash $N/suite/whole.sh w140 3 all upper-l139 upper-l140 baseline-l139 baseline-l140; fi
echo SUITE done; date +%T
rm -rf $W/l140/out/fresh; python3 $N/seed140.py; echo SEED done; date +%T
rows ahead "Ahead.in_plain_first_5 Ahead.out_plain_first_5 Ahead.in_ahead_first_5 Ahead.out_ahead_first_5 Ahead.in_plain_middle_5 Ahead.out_plain_middle_5 Ahead.in_ahead_middle_5 Ahead.out_ahead_middle_5 Ahead.in_plain_last_5 Ahead.out_plain_last_5 Ahead.in_ahead_last_5 Ahead.out_ahead_last_5 Ahead.in_plain_first_6 Ahead.out_plain_first_6 Ahead.in_ahead_first_6 Ahead.out_ahead_first_6 Ahead.in_plain_middle_6 Ahead.out_plain_middle_6 Ahead.in_ahead_middle_6 Ahead.out_ahead_middle_6 Ahead.in_plain_last_6 Ahead.out_plain_last_6 Ahead.in_ahead_last_6 Ahead.out_ahead_last_6 Ahead.in_plain_first_7 Ahead.out_plain_first_7 Ahead.in_ahead_first_7 Ahead.out_ahead_first_7 Ahead.in_plain_middle_7 Ahead.out_plain_middle_7 Ahead.in_ahead_middle_7 Ahead.out_ahead_middle_7 Ahead.in_plain_last_7 Ahead.out_plain_last_7 Ahead.in_ahead_last_7 Ahead.out_ahead_last_7 Ahead.out_plain_first_8 Ahead.in_ahead_first_8 Ahead.out_ahead_first_8 Ahead.out_plain_middle_8 Ahead.in_ahead_middle_8 Ahead.out_ahead_middle_8 Ahead.out_plain_last_8 Ahead.in_ahead_last_8 Ahead.out_ahead_last_8 Ahead.out_plain_first_9 Ahead.in_ahead_first_9 Ahead.out_ahead_first_9 Ahead.out_plain_middle_9 Ahead.in_ahead_middle_9 Ahead.out_ahead_middle_9 Ahead.out_plain_last_9 Ahead.in_ahead_last_9 Ahead.out_ahead_last_9"
echo job16 done
