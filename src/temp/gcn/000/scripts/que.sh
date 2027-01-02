# que.sh <seed> <count>: the questions at a hole and a fountain and the pause in a cave, with made-up buttons, by the port and by the original
P=$(dirname $(dirname $(readlink -f $0))); S=$P/src; O=$P/out/blo/q$1; mkdir -p $O; [ -f $P/out/blo/questions ] || bash $P/sh/que_ref.sh; cd /home/claude/puck-next
~/w/gennow/puckc run $S/{bearings,draws,gekkos,longs,pads,questions}.puck $S/views/askers.puck --ticks $2 $MORE --fresh --out $O/o --cache-at $P/out/cache/que --text "seed=$1" --export lines=$O/txt > $O/log 2>&1 || grep -A4 " error \|fault" $O/log | head -${H:-20}
tr -d '\0' < $O/txt > $O/l; $P/out/blo/questions $1 $2 > $O/r
cmp $O/l $O/r && echo "all $(wc -l < $O/l) agree"; diff $O/l $O/r | head -${H:-6}
