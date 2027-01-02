# wit.sh <seed> <count> [one]: models made up from a seed, read by the port and by the original
P=$(dirname $(dirname $(readlink -f $0))); S=$P/src; O=$P/out/wit$1; mkdir -p $O; python3 ~/w/fake/models.py $1 $2 $O/m; cd /home/claude/puck-next
~/w/gennow/puckc run $(ls $S/*.puck $S/views/witnesses.puck | grep -v "/trial\|/probes\|/mockups\|/halls\|/duels\|/excursion\|/outings\|/ramblings\|/parades\|/throngs\|/footings\|/marches\|/cartings\|/stalkings") --ticks $(($2+2)) $MORE --fresh --out $O/o --cache-at $P/out/cache/wit --text "words=$3" --data models=$O/m.big --export lines=$O/txt --export details=$O/det > $O/log 2>&1 || grep -A4 " error " $O/log | head -20
tr -d '\0' < $O/txt > $O/l; ~/w/ref/reference models $O/m.little > $O/r
cmp $O/l $O/r && echo "all $(wc -l < $O/l) agree"; diff $O/l $O/r | head -${H:-6}
