#!/bin/bash
# wolf.sh <ticks>: five runs a side in turns on thread 0 (fast core), thread 6 left idle
S=SCRATCH; W=/home/deck/Source/Puck/.worktrees; R=$S/raw/wolf
for r in 1 2 3 4 5; do for t in before now; do
  rm -rf $W/r-$t/out/w-wolf-$r
  (cd $W/r-$t && env -u PUCK_DXC_BIN -u PUCK_LLVM_BIN taskset -c 0 out/gen2/puckc run worlds/wolf --headless --fresh --ticks $1 --seed 7 --cores 1 --cache-at out/w-warm/cache --out out/w-wolf-$r) > $R/$t-$r.txt 2>&1 < /dev/null
  echo "$t $r exit $? | $(grep -h 'ticks took' $R/$t-$r.txt) | $(tail -1 $R/$t-$r.txt | grep -o 'holds [0-9a-f]*') | $(cut -d' ' -f1 /proc/loadavg)"
done; done
