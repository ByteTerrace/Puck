# vista.sh <name> "<ticks>" "<words>": pictures of a floor, drawn by the processors (env COPY)
P=$(dirname $(dirname $(readlink -f $0))); S=$P/src; O=$P/out/pic/$1; mkdir -p $O; cd /home/claude/puck-next
(for t in $2; do echo "at($t, capture)"; done; echo "wait(until=$((t+3)))"; echo quit) | timeout ${W:-110} ~/w/gennow/puckc run $(ls $S/*.puck $S/views/vistas.puck $S/views/mixers.puck | grep -v "/trial\|/probes\|/mockups\|/duels\|/excursion\|/outings") --card software --fresh --out $O --cache-at $P/out/cache/vista --text "words=$3" --export report=$O.txt --data copy=${COPY:-$P/out/zoo20.iso} --data names=$P/fake/names > $O.log 2>&1
grep -A6 " error " $O.log | head; tail -${L:-4} $O.log; tr -d '\0' < $O.txt | head; find $O -name "*.png"
