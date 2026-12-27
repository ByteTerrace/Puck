o=out/anew; S=src/compiler/anew/whole/selfmaking.puck; seed=$PWD/bootstrap/seed/puckc-tools; mkdir -p $o/try
m() { l=$1; shift; TIMEFORMAT='%R %U'; most=0; { time { "$@" > $o/said.txt 2>&1 & id=$!; while now=$(awk '/^VmHWM/ { print $2 }' /proc/$id/status 2>/dev/null) && [ "$now" ]; do most=$now; sleep 0.05; done; wait $id; code=$?; echo "$code $((most/1024))" > $o/m.txt; }; } 2> $o/t.txt; echo "$l | wall, user (with the watcher's) $(tail -n 1 $o/t.txt) | exit, MB $(cat $o/m.txt)"; }
for c in 1 12; do for t in 1 2 3; do export PUCK_CORES=$c
rm -rf $o/none; export PUCK_CACHE_AT=$PWD/$o/none
m "today $c/$t" $seed link $S $(cat $o/make.list) --platform linux --out $o/try/today
m "new, seed-made $c/$t" $o/bin/make link $o/try/a $S --polish -- @$o/make.list
m "new, self-made $c/$t" $o/bin/own link $o/try/b $S --polish -- @$o/make.list
done; done; cmp $o/try/a $o/try/b && cmp $o/try/b $o/bin/own && echo same bytes; ls -l $o/try/today $o/try/b | awk '{print $5,$NF}'; echo finished
