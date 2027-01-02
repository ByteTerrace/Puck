#!/bin/bash
# edit2.sh: three edits, two compilers in turns, three runs each, over the same sources
S=SCRATCH; W=CHECKOUT/.worktrees; E=$W/n-edit; R=$E/out/rows; K=$E/out/kc; mkdir -p $R $K; cd $E
T=src/std/text/texts.puck; P=src/system/linux/processes.puck; L=src/puckc/partings.puck
undo() { git -C $E show 4e50a47290:$1 > $E/$1; }
plant() { case $1 in
  texts) sed -i 's/while end > 0 and is_gone(c = text\[end - 1\])/while end >= 1 and is_gone(c = text[end - 1])/' $T;;
  provider) sed -i 's/^    if count > 0 { return true }/    if count >= 1 { return true }/' $P;;
  leaf) sed -i 's/^  if t.places > 0 and name == t.last.used()/  if t.places >= 1 and name == t.last.used()/' $L;; esac
  [ "$(git -C $E diff --numstat | awk '{s+=$1+$2} END {print s+0}')" = 2 ] || { echo "the edit $1 is not one line"; exit 1; }; }
run() { # run <label> <compiler> <cache>
  $S/one.sh $R/$1.txt $E $W/n-$2/out/gen1/puckc check --program puckc --cache-at $3 --cache-report --trace $R/$1.trace.json > $R/last || { cat $R/last; echo STOP; exit 1; }
  echo "$(cat $R/last | sed 's/  */ /g') | $(grep -aoE '[0-9]+ files to check, [0-9]+ known as right, [0-9]+ to read' $R/$1.txt) | $(grep -aoE '[0-9]+ runs of blocks known to hold, [0-9]+ made anew' $R/$1.txt)"; }
undo $T; undo $P; undo $L
for c in base narrow; do rm -rf $K/$c; run cold-$c $c $K/$c; done
for r in 1 2 3; do for e in texts provider leaf; do plant $e || exit 1; for c in base narrow; do
  rm -rf $K/work; cp -r $K/$c $K/work; sync; run $e-$c-$r $c $K/work; done; undo $T; undo $P; undo $L; done; done
echo finished
