#!/bin/bash
# the open jobs of 2026-12-28 in their order, about four hours; every compiler is made and every program linked already
systemctl --user stop nslgamescanner.service; balooctl6 suspend
trap 'balooctl6 resume; systemctl --user start --no-block nslgamescanner.service' EXIT
W=/home/deck/Source/Puck/.worktrees; X=$W/rivals-linux/out/rivals; cd /home/deck/Source/Puck
python3 out/bench/seedruns.py l121 seed127 l126=$W/l126/bootstrap/seed/puckc l127=$W/l127/bootstrap/seed/puckc
bash out/bench/profiles.sh
cd /home/deck/Source/Puck/out/bench/suite
run1() { local d=$1 n=$2; shift 2; mkdir -p $d; "$@" > $d/$n.txt 2> $d/$n.err & local p=$!; sleep 3; echo "$n $(cat /sys/devices/system/cpu/cpu4/cpufreq/scaling_cur_freq)" >> $d/clock; wait $p; echo "$n exit $?" >> $d/exits; }
vs="118 l121 l126"
for t in 1 2 3 4 5; do
  for i in upper baseline; do for v in $vs; do run1 tfind $i-$v+find-$t taskset -c 4 ./$i-$v --only find; done; done
  set -- $vs; a=$1; shift; vs="$* $a"
done
echo finds done
bash whole.sh w126 5 all upper-l121 upper-l126 baseline-l121 baseline-l126
echo suite126 done
for t in 1 2 3; do
  run1 triv cpp+all-$t taskset -c 4 $X/rivals-cpp
  run1 triv csharp+all-$t taskset -c 4 dotnet $X/dotnet/bin/rivals/release/rivals.dll
  run1 triv aot+all-$t taskset -c 4 $X/aot/publish/rivals/release_linux-x64/rivals
done
echo rivals done
bash whole.sh wlines 5 all upper-l123 upper-lA upper-lB baseline-l123 baseline-lA baseline-lB
echo suitelines done
cd /home/deck/Source/Puck
python3 out/bench/seedruns.py l123 seedlines l123=$W/l123/out/try2/puckc A=$W/lA/out/try2/puckc B=$W/lB/out/try2/puckc
echo chain done
