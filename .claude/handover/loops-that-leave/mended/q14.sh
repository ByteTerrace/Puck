# a loops-that-leave commit against 140, both on 140's tree or its own: bash q14.sh <worktree> <name>
W=/home/deck/Source/Puck/.worktrees; T=$1; N=$2; E=/home/deck/Source/Puck/out/bench/$N; mkdir -p $E/gen1 $E/gen2 $E/gen3
until grep -q '^worlds exit' $3; do sleep 2; done
p=$W/t-140/bootstrap/seed/puckc
for g in 1 2 3; do (cd $W/$T && $p seed --make $E/gen$g --cache-at $E/cache$g > $E/gen$g.log 2>&1; echo "gen$g exit $? $(sha256sum $E/gen$g/puckc $E/gen$g/puckc.exe | cut -c1-12 | tr '\n' ' ')"); p=$E/gen$g/puckc; done
for t in t-140 $T; do mkdir -p $W/$t/out/b; cp $W/t-139/out/b/light.puck $W/t-139/out/b/early.puck $W/$t/out/b/; done
taskset -c 2 timeout 8 sh -c 'while :; do :; done'
for f in light early; do for s in 1 2 3; do for v in 140 $N; do
  case $v in 140) p=$W/t-140/bootstrap/seed/puckc; t=t-140;; *) p=$E/gen2/puckc; t=$T;; esac
  (cd $W/$t && taskset -c 2 $p measure out/b/$f.puck --random-seed $s --layouts 16 --json --cores 1 > $E/$f-$v-$s.json 2> $E/$f-$v-$s.err; echo "$f $v $s exit $?")
done; done; done
echo "q14 done"
