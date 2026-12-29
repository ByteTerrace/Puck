# a match with one frequent arm on Zen 2, thread 2: written order (seed of 133), halving and tables (134 with a patch), in turn, three seeds
L=/home/deck/Source/Puck/out/bench/l134; W=/home/deck/Source/Puck/.worktrees; D=/home/deck/Source/Puck/out/bench/l136/frequent
set -- l133 l134s l134t
for s in 1 2 3; do
  for v in "$@"; do
    case $v in l133) p=$W/t-133/bootstrap/seed/puckc; t=t-133;; l134s) p=$L/made-H/puckc; t=t-134;; l134t) p=$L/made-T/puckc; t=t-134;; esac
    (cd $W/$t && taskset -c 2 $p measure out/b/frequent.puck --random-seed $s --json --cores 1 > $D/$v-$s.json 2> $D/$v-$s.err; echo "$v-$s exit $? $(date +%T)" >> $D/exits)
  done
  a=$1; shift; set -- "$@" $a
done
