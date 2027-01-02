# blo.sh <seed> <count> [one]: flat screens (.blo and their movements) made up from a seed, read, moved and drawn by the port and by the original
P=$(dirname $(dirname $(readlink -f $0))); S=$P/src; O=$P/out/blo/$1; mkdir -p $O; [ -f $P/out/blo/reference ] || bash $P/sh/blo_ref.sh; python3 $P/fake/screens.py $1 $2 $O/m; cd /home/claude/puck-next
~/w/gennow/puckc run $S/{bearings,longs,discs,draws,frames,gekkos,layouts,points,sheets,stirs,tallies,typeset}.puck $S/views/blotters.puck --ticks $(($2+2)) $MORE --fresh --out $O/o --cache-at $P/out/cache/blo --text "words=$3" --data screens=$O/m.big --export lines=$O/txt > $O/log 2>&1 || grep -A4 " error \|fault" $O/log | head -${H:-20}
tr -d '\0' < $O/txt > $O/l; $P/out/blo/reference $O/m.little $3 > $O/r
cmp $O/l $O/r && echo "all $(wc -l < $O/l) agree"; diff $O/l $O/r | head -${H:-6}
