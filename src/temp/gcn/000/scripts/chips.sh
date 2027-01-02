# chips.sh <seed> <count>: lists and pictures of made-up models, by the port and by chips.py (after wit.sh of the same seed and count, which it runs)
P=$(dirname $(dirname $(readlink -f $0))); O=$P/out/wit$1; bash $P/sh/wit.sh $1 $2
~/w/ref/reference models $O/m.little all > $O/words; python3 ~/w/fake/chips.py $1 $2 $O/det $O/words
