mkdir -p /home/deck/Source/Puck/out/bench/l134/n
for t in 133 134; do cp /home/deck/Source/Puck/out/bench/l134/micro/held.puck /home/deck/Source/Puck/out/bench/l134/micro/inmemory.puck /home/deck/Source/Puck/out/bench/l134/micro/dispatch.puck /home/deck/Source/Puck/.worktrees/t-$t/out/b/; done
for s in 1 2 3; do for f in grids held inmemory dispatch; do for c in 133 134; do
case $f in grids) a="Grids.expand_grid";; *) a="out/b/$f.puck";; esac
taskset -c 2 /home/deck/Source/Puck/out/bench/l134/$c measure $a --random-seed $s --json --in /home/deck/Source/Puck/.worktrees/t-$c --cache-at /home/deck/Source/Puck/out/bench/l134/m/cache-$c > /home/deck/Source/Puck/out/bench/l134/n/$f-$c-$s.json 2> /home/deck/Source/Puck/out/bench/l134/n/$f-$c-$s.err
echo "$f $c $s exit $? $(date +%T)"
done; done; done
