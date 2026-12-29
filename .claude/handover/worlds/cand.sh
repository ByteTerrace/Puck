# a candidate of a landing against the landing before, 19 worlds, all cores: bash cand.sh <new tree> <new name> <old tree> <old name>
R=/home/deck/Source/Puck; W=$R/.worktrees; E=$R/out/bench/l$2; H=$W/zen2/.claude/handover/worlds; mkdir -p $E/make; cd $R
(cd $W/$1 && $W/$3/bootstrap/seed/puckc seed --make $E/make --cache-at $E/cache > $E/make.txt 2>&1; echo "make exit $? $(sha256sum $E/make/puckc $E/make/puckc.exe | cut -c1-12 | tr '\n' ' ')")
OLD=0 WARM=5 WAYS=unpinned FROM=$W/$1 WORLDS='meadow=103800 harbor=15000 ambertide=9000 cells=61200 court=33600 gloves=1200000 marks=137400 millipede=12000 moon=270600 moonbreaker=76800 nightshift=93600 pinball=20400 shoal=1200000 slice=718200 stroll=495000 undermoon=29400 undertow=104400 wilds=15600 wolf=53400' python3 $H/cores.py $E/worlds 3 $4=$W/$3/bootstrap/seed/puckc@$W/$3 $2=$E/make/puckc@$W/$1 > $E/worlds.txt 2>&1; echo "worlds exit $?"
OLD=0 WARM=5 WAYS=unpinned FROM=$W/$1 WORLDS='meadow=103800' python3 $H/cores.py $E/meadow 3 137=$W/t-137/bootstrap/seed/puckc@$W/t-137 $2=$E/make/puckc@$W/$1 > $E/meadow.txt 2>&1; echo "meadow exit $?"
echo "cand done"
