# d all ways out behind the ret, e the known question past the counter
# the forms of loops-that-leave on 144: a the first turn in front, b behind only where long, c traps alone
R=/home/deck/Source/Puck; W=$R/.worktrees; Z=$R/out/bench/exits; X=$R/out/bench/l143; Y=$R/out/bench/l144; H=$W/zen2/.claude/handover; mkdir -p $Z
until grep -q '^q24 done' /tmp/claude-1000/-home-deck-Source-Puck/6563dcc7-e98e-45e1-a26d-23bb62d7abca/tasks/bcib9g585.output; do sleep 2; done
for k in d e a b c f; do p=$Y/make2/puckc; for g in 1 2 3; do mkdir -p $Z/$k$g; (cd $W/t-exit-$k; $p seed --make $Z/$k$g --cache-at $Z/cache-$k$g > $Z/$k$g.txt 2>&1; echo "$k gen$g exit $? $(sha256sum $Z/$k$g/puckc $Z/$k$g/puckc.exe | cut -c1-12 | tr '\n' ' ')"); p=$Z/$k$g/puckc; done
 (cd $W/t-exit-$k; $Z/$k'2'/puckc check cases/a-loop-that-can-end-early.puck > $Z/case-$k.txt 2>&1; echo "case $k exit $?"); done
echo "built"
P() { case $1 in 143) p=$X/make2/puckc; t=t-143;; 144) p=$Y/make2/puckc; t=t-144;; *) p=$Z/$1'2'/puckc; t=t-exit-$1;; esac; }
for v in 143 144 d e a b c f; do P $v; (cd $W/$t; $p link tests/rivals/puck/rivals.puck --platform linux --isa baseline --out-file $Z/rivals-$v > $Z/link-$v.txt 2>&1; echo "link $v exit $?"); done
taskset -c 2 timeout 8 sh -c 'while :; do :; done'
for f in solo early light; do for s in 1 2 3; do for v in 143 144 d e a b c; do P $v; (cd $W/$t; taskset -c 2 $p measure out/b/$f.puck --random-seed $s --layouts 16 --json --cores 1 > $Z/$f-$v-$s.json 2> $Z/$f-$v-$s.err; echo "$f $v $s exit $?"); done; done; echo "rows $f done"; done
cd $W/t-144; RUNS=5 python3 $H/rivals/rivals_puck.py $Z/map 143="$Z/rivals-143 --only map_remove" 144="$Z/rivals-144 --only map_remove" a="$Z/rivals-a --only map_remove" b="$Z/rivals-b --only map_remove" c="$Z/rivals-c --only map_remove" d="$Z/rivals-d --only map_remove" e="$Z/rivals-e --only map_remove" > $Z/map.txt 2>&1; echo "map exit $?"
for s in 1 2 3; do for v in 144 f; do P $v; (cd $W/$t; taskset -c 2 $p measure out/b/lengths.puck --random-seed $s --layouts 16 --json --cores 1 > $Z/lengths-$v-$s.json 2> $Z/lengths-$v-$s.err; echo "lengths $v $s exit $?"); done; done
echo "q25 done"
