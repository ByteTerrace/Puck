#!/bin/bash
S=SCRATCH; W=/home/deck/Source/Puck/.worktrees; R=$S/raw/edit; F=$W/r-edit/src/std/text/texts.puck
bal() { local p=$(pgrep -x baloo_file); [ -n "$p" ] && awk "{print \$14+\$15}" /proc/$p/stat || echo 0; }
temp() { for h in /sys/class/hwmon/hwmon*; do [ "$(cat $h/name)" = k10temp ] && cat $h/temp1_input; done; }
one() { # one <log> <compiler tree> <cache> [more]
  local l=$1 t=$2 k=$3; shift 3; local b0=$(bal) c0=$(temp)
  $S/one.sh $R/$l.txt $W/r-edit $W/r-$t/out/gen2/puckc check --program puckc --cache-at $k "$@" || { echo STOP $l; cp $S/texts.orig $F; exit 1; }
  echo "   indexer $(( $(bal) - b0 ))0 ms cpu, $c0 to $(temp) mC, at $(date +%T)"
}
cp $S/texts.orig $F; mkdir -p $W/r-edit/out/kc
for r in 1 2 3; do for t in middle now; do rm -rf $W/r-edit/out/kc/$t-$r; one cold-$t-$r $t $W/r-edit/out/kc/$t-$r; done; done
sed -i 's/while end > 0 and is_gone(c = text\[end - 1\]) bound greatest(u32)/while end >= 1 and is_gone(c = text[end - 1]) bound greatest(u32)/' $F
git -C $W/r-edit diff --stat | head -1
for r in 1 2 3; do for t in middle now; do
  rm -rf $W/r-edit/out/kc/work; cp -r $W/r-edit/out/kc/$t-1 $W/r-edit/out/kc/work; sync; one body-$t-$r $t $W/r-edit/out/kc/work; done; done
rm -rf $W/r-edit/out/kc/work; cp -r $W/r-edit/out/kc/now-1 $W/r-edit/out/kc/work; sync
one report-now now $W/r-edit/out/kc/work --cache-report --trace $R/body-now.trace.json
echo finished
