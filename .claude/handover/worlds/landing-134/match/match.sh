cd /home/deck/Source/Puck/.worktrees
mkdir -p /home/deck/Source/Puck/out/bench/l134/m
for s in 1 2 3; do for f in new134 crowd134; do for c in 133 134 H T; do
case $c in 133) p=/home/deck/Source/Puck/out/bench/l134/133; t=t-133;; 134) p=/home/deck/Source/Puck/out/bench/l134/134; t=t-134;; H) p=/home/deck/Source/Puck/out/bench/l134/made-H/puckc; t=t-134;; T) p=/home/deck/Source/Puck/out/bench/l134/made-T/puckc; t=t-134;; esac
taskset -c 2 $p measure out/b/$f.puck --random-seed $s --json --in /home/deck/Source/Puck/.worktrees/$t --cache-at /home/deck/Source/Puck/out/bench/l134/m/cache-$c > /home/deck/Source/Puck/out/bench/l134/m/$f-$c-$s.json 2> /home/deck/Source/Puck/out/bench/l134/m/$f-$c-$s.err
echo "$f $c $s exit $? $(date +%T)" >> /home/deck/Source/Puck/out/bench/l134/match.log
done; done; done
