#!/bin/bash
S=SCRATCH; W=/home/deck/Source/Puck/.worktrees; R=$S/raw/sound
for t in before middle now; do
  $S/one.sh $R/$t-gen1.txt $W/r-$t bootstrap/seed/puckc seed --make out/gen1
  $S/one.sh $R/$t-gen2.txt $W/r-$t out/gen1/puckc seed --make out/gen2
done
$S/one.sh $R/now-gen3.txt $W/r-now out/gen2/puckc seed --make out/gen3
(cd $W; sha256sum r-*/bootstrap/seed/puckc* r-*/out/gen*/puckc*) | tee $R/sums.txt
C=out/gen2/puckc; N=$W/r-now
$S/one.sh $R/cases.txt $N $C check --each cases --cache-at out/k/cases
$S/one.sh $R/states.txt $N $C states --cache-at out/k/states
$S/one.sh $R/link-systemtrials.txt $N $C link tests/systemtrials/promises.puck tests/systemtrials/childpromises.puck tests/systemtrials/systemtrials.puck --platform linux --out-file out/st --cache-at out/k/st
$S/one.sh $R/systemtrials.txt $N out/st out/w-st
$S/one.sh $R/host-linux.txt $N $C check --program host-linux --cache-at out/k/host-linux
echo finished
