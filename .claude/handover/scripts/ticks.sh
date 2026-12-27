P=$PWD; unset PUCK_CORES
for w in stroll shoal cells; do n=72000; [ $w = cells ] && n=18000
for by in bootstrap/seed/puckc-tools out/anew/bin/commands; do $P/$by run worlds/$w --fresh --ticks 60 --seed 7 --out out/anew/t-$(basename $by) > /dev/null 2>&1; done
for t in 1 2 3 4 5; do for by in bootstrap/seed/puckc-tools out/anew/bin/commands; do b=$(basename $by)
$P/$by run worlds/$w --fresh --ticks $n --seed 7 --out out/anew/t-$b > out/anew/tick.txt 2>&1
echo "$w $b $t world $(sed -n 's/^world .*ticks took \([0-9]*\) ns.*/\1/p' out/anew/tick.txt) instant $(sed -n 's/.*instants took \([0-9]*\) ns.*/\1/p' out/anew/tick.txt) $(grep -o 'holds [0-9a-f]*' out/anew/tick.txt | tail -n 1)"
done; done; done
