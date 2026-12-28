#!/bin/bash
# turnp.sh <dir> <rounds> <row> <program>...: each program alone on thread 4, in turn, the order moved on by one each time
cd /home/deck/Source/Puck/out/bench/suite; d=$1; n=$2; row=$3; shift 3; mkdir -p $d
for t in $(seq $n); do
  for p in "$@"; do taskset -c 4 ./$p > $d/$p+$row-$t.txt 2> $d/$p+$row-$t.err & q=$!; sleep 3; echo "$p+$row-$t $(cat /sys/devices/system/cpu/cpu4/cpufreq/scaling_cur_freq)" >> $d/clock; wait $q; echo "$p+$row-$t exit $?" >> $d/exits; done
  a=$1; shift; set -- "$@" $a
done
