# bel <file>: what the new compiler does with a program that says whether it has to be refused
f=$1; n=$(basename $f .puck); o=out/both/w/$n; h=$(head -1 $f)
for t in ${TARGETS:-x64}; do for p in "" --polish; do
PUCK_CORES=1 timeout 60 out/anew/bin/make $t $o $f $p -- @out/anew/std.list > $o.txt 2>&1; c=$?
w=$(grep -o 'error [A-Z]*[0-9]*' $o.txt | grep -v 'E018\|T043\|X005\|D002' | head -1 | cut -c7-); s=$(grep -v lifetimes $o.txt | grep -m1 '[^ ]' | sed 's/^[^ ]*: //;s/`[^`]*`/_/g' | cut -c1-110)
case "$h" in
"// Must be refused:"*) want=${h#*: }; [ "$want" = "$h" ] && want=; if [ $c = 0 ]; then k="TAKEN (wants $want)"; elif [ $c = 4 ] && [ -n "$w" ]; then { [ -z "$want" ] || [ "$w" = "$want" ]; } && k=ok || k="other code $w for $want"; else k="made-$c $s"; fi;;
*) may=; case "$h" in "// Right as well: "*) may=${h#*: };; esac
if [ $c = 0 ]; then if [ $t = web ]; then timeout 60 node --stack-size=7000 tools/anew/case.mjs $o > $o.run 2>&1 < /dev/null; r=$?; else timeout 60 $o > $o.run 2>&1 < /dev/null; r=$?; fi; [ $r = 0 ] && k=ok || k="WRONG ends-$r"; elif [ -n "$may" ] && [ "$w" = "$may" ]; then k=ok; else k="made-$c $s"; fi;;
esac; [ "$k" = ok ] || echo "$n $t ${p:-plain}: $k"; done; done; rm -f $o $o.*
