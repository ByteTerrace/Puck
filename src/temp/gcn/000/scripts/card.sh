# card.sh <kind> <seed>: a card of squares, drawn by the viewer and held against cards.py
P=$(dirname $(dirname $(readlink -f $0))); S=$P/src; O=$P/out/card_$1_$2; mkdir -p $O; cd $P/fake; python3 cards.py make $1 $2 $O/m
cd /home/claude/puck-next; (echo "at(5, capture)"; echo "wait(until=9)"; echo quit) | timeout 100 ~/w/gennow/puckc run $(ls $S/*.puck $S/views/vistas.puck $S/views/mixers.puck | grep -v "/trial\|/duels\|/excursion\|/outings") --card software --fresh --out $O/o --cache-at $P/out/cache/card --data model=$O/m --data lights=$O/m.ini > $O/log 2>&1
grep -A4 " error \|FRM10" $O/log | head; cp $(find $O/o -name "*.png" | tail -1) $O/shot.png; cd $P/fake; python3 cards.py hold $1 $2 $O/shot.png
