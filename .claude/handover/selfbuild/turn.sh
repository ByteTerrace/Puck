#!/bin/bash
# turn.sh <dir> <rounds> <old> <new> <row>...: each program alone on thread 4, in turn
cd /home/deck/Source/Puck/out/bench/suite; d=$1; n=$2; old=$3; new=$4; shift 4; mkdir -p $d
X=/home/deck/Source/Puck/.worktrees/rivals-linux/out/rivals
one() { local name=$1; shift; "$@" > $d/$name.txt 2> $d/$name.err & local p=$!; sleep 3; echo "$name $(cat /sys/devices/system/cpu/cpu4/cpufreq/scaling_cur_freq)" >> $d/clock; wait $p; echo "$name exit $?" >> $d/exits; }
for row in "$@"; do for t in $(seq $n); do
  if [ $((t%2)) = 1 ]; then vs="$old $new"; else vs="$new $old"; fi
  for i in upper baseline; do for v in $vs; do one $i-$v+$row-$t taskset -c 4 ./$i-$v --only $row; done; done
  [ "$ALONE" = 1 ] && continue
  one cpp+$row-$t taskset -c 4 $X/rivals-cpp --only $row
  one csharp+$row-$t taskset -c 4 dotnet $X/dotnet/bin/rivals/release/rivals.dll --only $row
  one aot+$row-$t taskset -c 4 $X/aot/publish/rivals/release_linux-x64/rivals --only $row
done; echo "$row done"; done
