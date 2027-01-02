# zoos.sh [names]: builds the four copies with every kind anew (out/zoo20 to zoo23, and zoo24 and zoo25 with water in their rooms), and the four without them where they are missing
P=$(dirname $(dirname $(readlink -f $0))); mkdir -p $P/out; cd $P/fake
make_one() { python3 world.py $1 $P/out/$2$1.iso wild $3 $4 > $P/out/$2$1.log 2>&1 || tail -5 $P/out/$2$1.log; }
for s in 20 21 22 23 24 25; do make_one $s zoo beasts $1 & done; wait
[ -n "$1" ] || for s in 20 21 22 23; do make_one $s titan beasts BigTreasure & done; wait
for s in 10 11 12 13; do [ -f $P/out/wild$s.iso ] || make_one $s wild & done; wait
