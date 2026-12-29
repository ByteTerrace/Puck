#!/bin/bash
# the branch loops-that-leave (4d0105de2e) against landing 139; begins when the ten values are done and puts the self-build of 137 to 139 behind itself
N=/home/deck/Source/Puck/.worktrees/l136/out/bench; W=/home/deck/Source/Puck/.worktrees
while ! grep -q 'HELD done' $N/job11.log; do sleep 1; done
old=$(pgrep -f "^bash $N/job11.sh"); child=$(pgrep -P $old); kill $old; kill $child; sleep 4; pkill -f 'seed --make out/fresh'; sleep 6
systemctl --user stop nslgamescanner.service; balooctl6 suspend
trap 'balooctl6 resume; systemctl --user start --no-block nslgamescanner.service' EXIT
cd $W/lleave
env -u PUCK_LLVM_BIN -u PUCK_DXC_BIN $W/l139/bootstrap/seed/puckc seed --make out/one > $N/leave-one.txt 2>&1; echo "one exit $?"; env -u PUCK_LLVM_BIN -u PUCK_DXC_BIN out/one/puckc seed --make out/two > $N/leave-two.txt 2>&1; echo "two exit $?"; env -u PUCK_LLVM_BIN -u PUCK_DXC_BIN out/two/puckc seed --make out/three > $N/leave-three.txt 2>&1; echo "three exit $?"
C=out/two/puckc; K=cases/a-loop-that-can-end-early.puck; H=$N/leavecheck; mkdir -p $H
one() { n=$1; shift; t=$(date +%s); env -u PUCK_LLVM_BIN -u PUCK_DXC_BIN $C check "$@" > $H/$n.txt 2>&1; echo "check $n exit $? $(( $(date +%s) - t )) s: $(tail -1 $H/$n.txt | cut -c1-200)"; }
one case-each --each $K
one case-plain $K
one case-upper $K --isa upper
one case-upper-passes $K --isa upper --passes
one case-passes $K --passes
one std-upper-passes src/std --isa upper --passes
one std-upper src/std --isa upper
HOSTS=$(ls -d src/host/* | grep -vE '/(win|web|root.puck|README.md)$')
one own-upper --root src/compiler/whole/commanding.puck src/compiler src/puckc $HOSTS src/std src/system src/system/linux --isa upper
one own-upper-passes --root src/compiler/whole/commanding.puck src/compiler src/puckc $HOSTS src/std src/system src/system/linux --isa upper --passes
echo CHECKS done; date +%T
sha256sum out/one/puckc out/two/puckc out/three/puckc | cut -c1-12,64-
for i in upper baseline; do env -u PUCK_LLVM_BIN -u PUCK_DXC_BIN out/two/puckc link tests/rivals/puck/rivals.puck --platform linux --isa $i --out-file $N/suite/$i-lleave > $N/leave-link-$i.txt 2>&1; echo "link $i exit $?"; done
python3 $N/heldtruth.py $W/l139/bootstrap/seed/puckc out/two/puckc $N/suite/upper-l139 $N/suite/upper-lleave
echo MADE done; date +%T; sleep 5
D=$N/leave; mkdir -p $D; rm -f $D/exits
prog() { case $1 in lleave) echo out/two/puckc;; *) echo bootstrap/seed/puckc;; esac; }
for s in 1 2 3; do for f in light exits; do for i in upper baseline; do for v in $([ $s = 2 ] && echo lleave l139 || echo l139 lleave); do
  (cd $W/$v && env -u PUCK_LLVM_BIN -u PUCK_DXC_BIN taskset -c 4 $(prog $v) measure out/b/$f.puck $([ $i = baseline ] && echo --isa baseline) --random-seed $s --json --cores 1 > $D/$i-$v-$f-$s.json 2> $D/$i-$v-$f-$s.err; echo "$i-$v-$f-$s exit $? $(date +%T)" >> $D/exits)
done; done; done; done
echo ROWS done; date +%T
bash $N/suite/whole.sh wleave 3 all upper-l139 upper-lleave baseline-l139 baseline-lleave
echo SUITE done; date +%T
rm -rf $W/l139/out/fresh; python3 $N/seedleave.py; echo LEAVE done; date +%T
rm -rf $W/l137/out/fresh $W/l138/out/fresh $W/l139/out/fresh
python3 $N/seed138.py; date +%T
echo job9 done >> $N/job9.log
