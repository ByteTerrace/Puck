cd /home/deck/Source/Puck/.worktrees/l51; X=/tmp/claude-1000/s/366613466845/scratchpad/run51; P=$X/puckc; ulimit -c 0; : > $X/table.txt
L="src/puckc src/compiler src/std src/host/gates.puck src/host/faults.puck src/host/store src/host/installs.puck src/host/terminal.puck src/host/test-root/root.puck src/host/linux"
t() { local n=$1 s=$(date +%s) e; shift; "$@" > $X/$n.txt 2>&1; e=$?; echo "$n: exit $e, $(($(date +%s)-s)) s | $(tail -1 $X/$n.txt | cut -c1-240)" | tee -a $X/table.txt; }

t cases $P check --web --each cases
t linklist $P check --web $L tools/fuzz src/system/*.puck src/system/linux
t node $P check src/node src/os/*.puck src/os/linux src/gpu src/std src/host/*.puck src/host/store src/host/linux
t buildstd $P build src/std
t links $P links
t format $P format --check
t explain $P explain --check
t hashes $P hashes
git status --short
