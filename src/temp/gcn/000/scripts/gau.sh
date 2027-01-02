# gau.sh <seed> <count> [one]: the screen over a floor, with made-up screens, told what a recorded play tells it (env PLAYS: files of outing) or what is made up; by the port and by the original
P=$(dirname $(dirname $(readlink -f $0))); S=$P/src; O=$P/out/blo/g$1; mkdir -p $O; [ -f $P/out/blo/gauges ] || bash $P/sh/gau_ref.sh; python3 $P/fake/gauges.py $1 $2 $O/m $PLAYS; cd /home/claude/puck-next
~/w/gennow/puckc run $S/{bearings,longs,discs,draws,floorplans,frames,gauges,gekkos,layouts,points,readings,sheets,stirs,tallies,typeset}.puck $S/views/meters.puck --ticks $(($2*22+2)) $MORE --fresh --out $O/o --cache-at $P/out/cache/gau --text "words=$3" --data plays=$O/m.big --export lines=$O/txt > $O/log 2>&1 || grep -A4 " error \|fault" $O/log | head -${H:-20}
tr -d '\0' < $O/txt > $O/l; $P/out/blo/gauges $O/m.little $3 > $O/r
cmp $O/l $O/r && echo "all $(wc -l < $O/l) agree"; diff $O/l $O/r | head -${H:-6}
