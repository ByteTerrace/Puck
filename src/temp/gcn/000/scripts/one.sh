# one.sh <play.txt> <copy.iso> [source folder] [out name]: the port against one recorded play, without state.txt; prints the report (env MORE: more for the compiler, as "--platform web" or "--isa baseline")
P=$(dirname $(dirname $(readlink -f $0))); f=$(readlink -f $1); C=$(readlink -f $2); S=${3:-$P/src}; D=$P/out/one/${4:-$(basename $f .txt)}; mkdir -p $D; rm -f $D/r.txt
t=$(grep -a -c "^press" $f); cd /home/claude/puck-next
how="--card software"; case "$MORE" in *platform*) how="--ticks $((t/50+3))";; esac
(echo "wait(until=$((t/50+2)))"; echo quit) | timeout ${LIMIT:-280} ~/w/gennow/puckc run $(ls $S/*.puck | grep -v "/trial\|excursion\|probes\|mockups\|ramblings\|parades\|throngs\|footings\|marches\|cartings\|stalkings\|halls\|lamps") $how --cores 2 $MORE --fresh --out $D/save --cache-at ${CACHE:-$P/out/cache/$(basename ${4:-one})} --data copy=$C --data names=$P/fake/names --data original=$f --export report=$D/r.txt > $D/log 2>&1
grep -A6 " error " $D/log | head -${H:-12}; grep -i "fault" $D/log | head -3; echo "$(basename $f) ($(head -1 $f | tr -d '\0' | cut -c1-60)): $(tr -d '\0' < $D/r.txt | head -${N:-4} | tr '\n' ';') $(grep -a "astray\|panic" $f | head -1 | cut -c1-200)"
rm -rf "${D:?}/save"
