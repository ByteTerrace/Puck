# venture.sh <name> "<ticks>" "<words>" [play]: pictures of the game itself, drawn by the processors (env COPY)
P=$(dirname $(dirname $(readlink -f $0))); S=$P/src; O=$P/out/pic/$1; mkdir -p $O; cd /home/claude/puck-next
F=$(ls $S/*.puck $S/views/{ventures,mixers,troupes}.puck | grep -v "/trial\|/duels\|/excursion\|/probes\|/mockups\|/ramblings\|/parades\|/throngs\|/footings\|/marches\|/cartings\|/stalkings")
(for t in $2; do echo "at($t, capture)"; done; echo "wait(until=$((t+3)))"; echo quit) | timeout ${W:-110} ~/w/gennow/puckc run $F --card software --fresh --out $O --cache-at $P/out/cache/venture --text "words=$3" --data play=${4:-/tmp/none.play} --export report=$O.txt --data copy=${COPY:-$P/out/zoo20.iso} --data names=$P/fake/names > $O.log 2>&1
grep -A6 " error " $O.log | head -${E:-40}; tail -${L:-4} $O.log; find $O -name "*.png"
