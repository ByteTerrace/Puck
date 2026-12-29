#!/bin/bash
N=/home/deck/Source/Puck/.worktrees/l136/out/bench; W=/home/deck/Source/Puck/.worktrees
while ! grep -q 'job9 done' $N/job9.log; do sleep 5; done; sleep 8
systemctl --user stop nslgamescanner.service; balooctl6 suspend
trap 'balooctl6 resume; systemctl --user start --no-block nslgamescanner.service' EXIT
D=$N/leave16; mkdir -p $D; rm -f $D/exits
prog() { case $1 in lleave) echo out/two/puckc;; *) echo bootstrap/seed/puckc;; esac; }
for s in 1 2 3 4 5; do for i in upper baseline; do for v in l139 lleave; do
  (cd $W/$v && env -u PUCK_LLVM_BIN -u PUCK_DXC_BIN taskset -c 4 $(prog $v) measure Light.whiles out/b/light.puck --layouts 16 $([ $i = baseline ] && echo --isa baseline) --random-seed $s --json --cores 1 > $D/$i-$v-$s.json 2> $D/$i-$v-$s.err; echo "$i-$v-$s exit $? $(date +%T)" >> $D/exits)
done; done; done
echo SIXTEEN done
D=$N/fillhand; mkdir -p $D; rm -f $D/*; cd $N/suite
set -- upper-l139 upper-lleave hand-as hand-slot hand-count hand-both
for t in $(seq 12); do
  for p in "$@"; do taskset -c 4 ./$p --only map_insert > $D/$p-$t.txt; echo "$p-$t exit $?" >> $D/exits; done
  a=$1; shift; set -- "$@" $a
done
echo FILL done
python3 $N/turns.py; rm -f $N/tu $N/tu.s $N/tu.cpp; echo TURNS done
python3 $N/store.py; rm -f $N/st $N/st.s $N/st.cpp
echo job15 done
