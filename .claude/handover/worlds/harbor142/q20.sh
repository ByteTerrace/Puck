# is it the width of Layouts.Type? 140 with two unread words in it, against 140 and node-patterns; harbor on one thread and on all
R=/home/deck/Source/Puck; W=$R/.worktrees; E=$R/out/bench/lnp; H=$W/zen2/.claude/handover/worlds; cd $R; mkdir -p $E/wide1 $E/wide2
p=$W/t-140/bootstrap/seed/puckc
for g in 1 2; do (cd $W/t-wide; $p seed --make $E/wide$g --cache-at $E/cachew$g > $E/wide$g.txt 2>&1; echo "wide gen$g exit $? $(sha256sum $E/wide$g/puckc | cut -c1-12)"); p=$E/wide$g/puckc; done
export OLD=0 WARM=5; A=$W/t-140/bootstrap/seed/puckc@$W/t-140; B=$E/make2/puckc@$W/t-np; D=$E/wide2/puckc@$W/t-wide
FROM=$W/t-140 WAYS='pinned unpinned' WORLDS='harbor=15000' python3 $H/cores.py $E/wideh 5 140=$A wide=$D np=$B > $E/wideh.txt 2>&1; echo "wide harbor exit $?"
rm -f $E/prof-*.txt
for v in 140 wide np np wide 140; do case $v in 140) p=$W/t-140/bootstrap/seed/puckc;; wide) p=$E/wide2/puckc;; *) p=$E/make2/puckc;; esac
  (cd $W/t-$v; taskset -c 2 $p profile worlds/harbor --fresh --ticks 40000 --seed 7 --cores 1 --out $E/prof-$v >> $E/prof-$v.txt 2>&1; echo "profile $v exit $?"
   echo "$v $(taskset -c 2 perf stat -x, -e cycles:u,instructions:u,l1-dcache-load-misses:u,ex_ret_brn_misp:u,ls_stlf:u $p run worlds/harbor --fresh --ticks 15000 --seed 7 --cores 1 --out $E/prof-$v 2>&1 | grep -E ',(cycles|instructions|l1-|ex_ret|ls_)' | cut -d, -f1,3 | tr '\n' ' ')")
done
echo "q20 done"
