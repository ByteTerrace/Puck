python3 /home/deck/Source/Puck/.worktrees/zen2/.claude/handover/worlds/makes.py /home/deck/Source/Puck/.worktrees/t-134 /home/deck/Source/Puck/out/bench/l134/make2 one CBBC C=/home/deck/Source/Puck/out/bench/l134/134by133 B=/home/deck/Source/Puck/out/bench/l134/134 > /home/deck/Source/Puck/out/bench/l134/makes2-one.txt 2>&1
cd /home/deck/Source/Puck/.worktrees/t-134
for c in 133 134 134by133; do rm -rf /home/deck/Source/Puck/out/bench/l134/why-$c; mkdir -p /home/deck/Source/Puck/out/bench/l134/why-$c
taskset -c 2 perf record -q -e cycles:u -F 499 -o /home/deck/Source/Puck/out/bench/l134/why-$c.data /home/deck/Source/Puck/out/bench/l134/$c seed --make /home/deck/Source/Puck/out/bench/l134/why-$c --cache-at /home/deck/Source/Puck/out/bench/l134/why-$c/cache --cores 1 --cache-report > /home/deck/Source/Puck/out/bench/l134/why-$c.txt 2>&1; echo "$c exit $?"; rm -rf /home/deck/Source/Puck/out/bench/l134/why-$c/cache
done
