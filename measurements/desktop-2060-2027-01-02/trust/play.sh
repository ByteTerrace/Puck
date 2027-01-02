#!/bin/bash
# Plays row.txt: bash play.sh <folder with row.txt> <puckc> <folder for files and caches> [pattern of names]. From the root of a worktree.
here=$1; P=$2; W=$3; only=$4
mkdir -p $W/row; rm -rf $W/row/* $W/kept $W/now
awk -v w=$W/row '/^#### /{d=$2;print > (w "/names");next} /^## /{f=w "/" d "/" $2; n=f; sub(/\/[^\/]*$/,"",n); system("mkdir -p " n);printf "" > f;next} {print > f}' $here/row.txt
one(){ # cache, label: says what check and link did
  local c=$1 o=$W/said-$2; shift 2
  rm -f $W/x.exe
  { $P check $F --cache-at $c; echo "check ends with $?"; $P link $F --platform windows --out-file $W/x.exe --cache-at $c; echo "link ends with $?"
    if [ -f $W/x.exe ]; then sha256sum < $W/x.exe; $W/x.exe; echo "the program ends with $?"; fi; } > $o 2>&1; }
while read -r _ name _ why; do
  [ -n "$only" ] && [[ ! $name =~ $only ]] && continue
  rm -rf $W/now; mkdir -p $W/now; cp $W/row/$name/a/* $W/now/; F=$(ls $W/now/*.puck)
  s=""; n=0
  for turn in a b a; do n=$((n+1))
    cp $W/row/$name/$turn/* $W/now/
    one $W/kept kept; rm -rf $W/new; one $W/new new
    cp $W/said-new $W/new-$turn
    if cmp -s $W/said-kept $W/said-new; then s="$s same"; else s="$s DIFFERS"; cp $W/said-kept $W/row/$name/kept-$n; cp $W/said-new $W/row/$name/new-$n; fi
  done
  e="the edit shows"; cmp -s $W/new-a $W/new-b && e="THE EDIT CHANGES NOTHING"
  echo "$name:$s | $e | a: $(grep -E 'ends with|error' $W/new-a | sed 's/.*error \([A-Z0-9]*\).*/\1/;s/ ends with//' | sort -u| tr '\n' ' ')| b: $(grep -E 'ends with|error' $W/new-b | sed 's/.*error \([A-Z0-9]*\).*/\1/;s/ ends with//' | sort -u | tr '\n' ' ')"
done < $W/row/names
