# old.sh <blocks>: the trial, the comparisons from before the playable floor: numbers, models, maps, throngs and the rest against the reference (env MORE for the compiler)
P=$(dirname $(dirname $(readlink -f $0))); S=$P/src; O=$P/out/old; mkdir -p $O; N=$1; cd /home/claude/puck-next; ~/w/ref/reference $N > $O/r; G=$(~/w/ref/reference 1 | wc -l)
timeout 300 ~/w/gennow/puckc run $(ls $S/*.puck | grep -v "/excursion\|/outings\|/duels") --ticks $((N*G+4)) $MORE --fresh --out $O/o --cache-at $P/out/cache/old --text "words=$N" --export lines=$O/txt > $O/log 2>&1 || grep -A4 "error" $O/log | head -${H:-12}
tr -d '\0' < $O/txt > $O/l; cmp $O/l $O/r && echo "all $(wc -l < $O/l) agree"; diff $O/l $O/r | head -${H:-6}
