#!/bin/bash
# one count and one profile of seed --make of the tree of 121 by each compiler, thread 4
W=/home/deck/Source/Puck/.worktrees; C=/home/deck/Source/Puck/out/bench/prof; mkdir -p $C; cd $W/l121
for v in 121 123 124 125 126 127; do
  P=$W/l$v/bootstrap/seed/puckc
  rm -rf out/fresh; env -u PUCK_MEMORY PUCK_CORES=1 taskset -c 4 perf stat -x, -o $C/stat-$v -e instructions:u,cycles:u,branch-misses:u,cache-misses:u,task-clock $P seed --make out/fresh >/dev/null 2>&1
  rm -rf out/fresh; env -u PUCK_MEMORY PUCK_CORES=1 taskset -c 4 perf record -q -F 2000 -e cycles:u -o $C/rec-$v $P seed --make out/fresh >/dev/null 2>&1
  echo "profiled $v"
done
echo profiles done
