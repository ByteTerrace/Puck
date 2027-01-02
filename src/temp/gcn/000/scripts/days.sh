# days.sh: builds the copies with ground levels anew (out/days30 to days33)
P=$(dirname $(dirname $(readlink -f $0))); mkdir -p $P/out; cd $P/fake
for s in 30 31 32 33; do { python3 world.py $s $P/out/days$s.iso wild beasts $1 > $P/out/days$s.log 2>&1 || tail -5 $P/out/days$s.log; } & done; wait
