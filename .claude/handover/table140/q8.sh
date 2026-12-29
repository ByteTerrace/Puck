# the match table in a loop from 5 and from 6 runs on, against 140 and 139; thread 2, three seeds, in turn
W=/home/deck/Source/Puck/.worktrees; R=/home/deck/Source/Puck; D=$R/out/bench/l140/table; mkdir -p $D; rm -f $D/exits
while [ ! -e /home/deck/Source/Puck/out/bench/l140/go ]; do sleep 2; done
cd $R
for n in 5 6; do
  (cd $W/t-140t$n && bootstrap/seed/puckc seed --make out/try > $D/make-$n.txt 2>&1; echo "make $n exit $? $(sha256sum out/try/puckc out/try/puckc.exe | cut -c1-12 | tr '\n' ' ')")
done
taskset -c 2 timeout 8 sh -c 'while :; do :; done'
rows() { f=$1; shift; for s in 1 2 3; do for v in "$@"; do
  case $v in 139) t=t-139; p=bootstrap/seed/puckc;; 140) t=t-140; p=bootstrap/seed/puckc;; *) t=t-$v; p=out/try/puckc;; esac
  (cd $W/$t && taskset -c 2 $p measure Frequent.$f out/b/frequent.puck --random-seed $s --json --cores 1 > $D/$v-$f-$s.json 2> $D/$v-$f-$s.err; echo "$v-$f-$s exit $? $(date +%T)" >> $D/exits)
done; a=$1; shift; set -- "$@" $a; done; }
rows runs6 139 140 140t6
rows runs5 139 140 140t5
echo "constant done"
