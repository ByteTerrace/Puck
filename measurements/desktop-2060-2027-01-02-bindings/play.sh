#!/bin/bash
# Plays row.txt with a kept cache and with an empty one: bash play.sh <row.txt> <puckc> <folder for files and caches> [pattern of names].
# From the root of a worktree. Each row begins with an empty cache of its own, and its third and fifth turn change nothing. A row can have a file `link` with the options of its link in place of `--platform windows`.
rows=$1; P=$2; W=$3; only=$4
mkdir -p $W/row; rm -rf $W/row/* $W/kept $W/now
awk -v w=$W/row '/^#### /{d=$2;print > (w "/names");next} /^## /{f=w "/" d "/" $2; n=f; sub(/\/[^\/]*$/,"",n); system("mkdir -p " n);printf "" > f;next} {print > f}' $rows
one(){ # cache, label: says what check and link did
  local c=$1 o=$W/said-$2; rm -f $W/x.exe
  { $P check $F --cache-at $c; echo "check ends with $?"; $P link $F $L --out-file $W/x.exe --cache-at $c; echo "link ends with $?"
    if [ -f $W/x.exe ]; then sha256sum < $W/x.exe; $W/x.exe; echo "the program ends with $?"; fi; } > $o 2>&1; }
short(){ grep -E 'ends with|error' $1 | sed 's/.*error[^A-Z]*\([A-Z]*[0-9]*\).*/\1/;s/ ends with//' | awk '!had[$0]++' | tr '\n' ' '; }
while read -r _ name _ why; do
  [ -n "$only" ] && [[ ! $name =~ $only ]] && continue
  s=""; n=0; rm -rf $W/kept
  for turn in a b b a a; do n=$((n+1))
    rm -rf $W/now; mkdir -p $W/now; cp $W/row/$name/a/* $W/now/; cp $W/row/$name/$turn/* $W/now/
    F=$(ls $W/now/*.puck); L="--platform windows"; [ -f $W/now/link ] && L=$(cat $W/now/link)
    one $W/kept kept; rm -rf $W/new; one $W/new new
    cp $W/said-new $W/new-$turn; cp $W/said-kept $W/row/$name/kept-$n; cp $W/said-new $W/row/$name/new-$n
    if cmp -s $W/said-kept $W/said-new; then s="$s same"; else s="$s DIFFERS[$(short $W/said-kept)]"; fi
  done
  e="the edit shows"; cmp -s $W/new-a $W/new-b && e="THE EDIT CHANGES NOTHING"
  echo "$name:$s | $e | a: $(short $W/new-a)| b: $(short $W/new-b)"
done < $W/row/names
