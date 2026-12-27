#!/bin/bash
# Tries settings of the new compiler's passes by a plan, on Linux and alone on the machine.
#
#     bash tools/counts/vary.sh run <settings> 1|2 [<run>...]    a half of the plan, or only these of its runs (1 to 11)
#     bash tools/counts/vary.sh effects <settings>               what each setting does, from both halves
#
# <settings> has up to seven lines `<file> <constant, or struct.field> <low> <high>`; # begins a remark. They are A to G
# in the order of the file. Sixteen runs are a two-level plan: A to D are free, E is high where an odd number of A, B
# and C is, F the same of B, C and D, and G of A, C and D. No single effect is mixed with a pair. Pairs are mixed with
# each other: AB=CE=FG, AC=BE=DG, AD=EF=CG, BC=AE=DF, BD=CF=EG, CD=BF=AG, AF=BG=DE. The halves differ in A, B and D
# together, which is mixed with none of these. Runs 1, 6 and 11 of each half leave the sources as they are; their
# spread is the noise.
#
# A run sets the values in the worktree .worktrees/vary of the commit that is checked out here, has the seed link the
# compiler, that make itself with the passes, and what came of it make itself once more, which has to give the same
# bytes. Then the seed-linked `puckc` of the new compiler plays three worlds, node and all, which have to hold what
# they hold with today's compiler. If not, the run is a fault: it gets no row, and the plan ends. Each time is the least
# of two. What a run says of its ticks is the world's own code, and the rest of its instants is the node. Rows go to
# out/counts/runs.tsv.
set -u
export LC_ALL=C
cd "$(dirname "$0")/../.." || exit 2
here=$PWD; o=$here/out/counts; rows=$o/runs.tsv; tree=$(git rev-parse --path-format=absolute --git-common-dir)/../.worktrees/vary
self=src/compiler/whole/selfmaking.puck; threads=6
worlds="stroll:723600 shoal:723600 cells:72000"
# The order of the combinations was drawn once. 0 is the present setting.
halves=("" "0 11 15 8 14 0 5 10 1 4 0" "0 7 12 9 16 0 3 2 6 13 0")
[ $# -ge 2 ] || { sed -n '2,/^set -u/p' "$0" | sed '$d;s/^# \{0,1\}//'; exit 2; }
settings=$(grep -v '^ *\(#\|$\)' "$2") || exit 2
count=$(echo "$settings" | wc -l); [ $count -le 7 ] || { echo "vary.sh takes up to seven settings"; exit 2; }

fault() { echo "FAULT in run $run: $*"; exit 1; }
# Whether setting [2] is high in combination [1].
high() { local c=$(($1 - 1)) a b d; a=$((c & 1)) b=$((c >> 1 & 1)) d=$((c >> 3 & 1)) c=$((c >> 2 & 1)); set -- $2 $a $b $c $d $((a ^ b ^ c)) $((b ^ c ^ d)) $((a ^ c ^ d)); shift $1; echo $1; }

# Writes [3] behind the constant [2] in the file [1], which has to have exactly one such line.
sets() {
  awk -v of="$2" -v to="$3" 'BEGIN { n = split(of, p, "."); name = p[n]; inside = n == 1 }
    n == 2 && $0 ~ "struct " p[1] " *[{]" { inside = 1 }
    inside && $0 ~ (n == 2 ? "^  " : "^(export )?const ") name ": u[0-9]+ = [0-9]+ *(//|$)" { sub(/= [0-9]+/, "= " to); did++ }
    n == 2 && /^}/ { inside = 0 }
    { print } END { exit did != 1 }' "$1" > $o/set.puck && cat $o/set.puck > "$1" || { echo "$1 has no single $2 = <number>"; exit 2; }
}
now() { sed -n "s/.*${1##*.}: u[0-9]* = \([0-9]*\).*/\1/p" "$2" | head -1; }

# Runs the words and leaves `wall` in ms, `cpu` in ms and `most` in KB.
timed() {
  local TIMEFORMAT='%R %U %S' id; most=0
  { time { "$@" > $o/vary.txt 2>&1 & id=$!
      while read -r _ kb _ < <(grep VmHWM /proc/$id/status 2> /dev/null); do most=$kb; sleep 0.05; done
      wait $id; echo "$? $most" > $o/vary.code; }; } 2> $o/vary.time
  read -r code most < $o/vary.code
  read -r wall cpu < <(tail -1 $o/vary.time | awk '{ printf "%d %d\n", $1 * 1000, ($2 + $3) * 1000 }')
  [ $code = 0 ] || { tail -5 $o/vary.txt | cut -c1-300; fault "exit $code of $*"; }
}
least() { [ -z "$1" ] || [ $2 -lt $1 ] && echo $2 || echo $1; }
plays() { rm -rf $o/vary-world; timed $1 run worlds/$2 --fresh --ticks $3 --seed 7 --out $o/vary-world; holds=$(sed -n "s/^$2 tick $3,.* holds \([0-9a-f]*\).*/\1/p" $o/vary.txt); [ "$holds" ] || fault "$2 does not say what it holds"
  own=$(sed -n 's/^world .* ticks took \([0-9]*\) ns each.*/\1/p' $o/vary.txt); node=$(($(sed -n 's/^[0-9]* instants took \([0-9]*\) ns each.*/\1/p' $o/vary.txt) - own)); }

case $1 in
run)
  [ "${3:-}" = 1 ] || [ "${3:-}" = 2 ] || { echo "which half, 1 or 2?"; exit 2; }
  round=$(basename "$2" .vary); half=$3; plan=(${halves[$half]}); shift 3; mkdir -p $o
  [ -z "$(git status --porcelain --untracked-files=no)" ] || { echo "commit first: a row names its commit"; exit 2; }
  commit=$(git log -1 --format=%h)
  [ -d "$tree" ] || git worktree add --detach "$tree" HEAD > /dev/null 2>&1 || exit 2
  # Nobody works in that tree, so what differs there is what a run that was ended has set.
  cd "$tree" && git checkout -q --detach -f $commit || exit 2
  processor=$(sed -n 's/^model name.*: //p' /proc/cpuinfo | head -1); seed=$PWD/bootstrap/seed/puckc; p=$PWD/out/counts
  begun=$(date +%F.%T); declare -A right
  names=$(echo "$settings" | awk '{ printf "\t%s", $2 }')
  head="round\tbegun\thalf\trun\tcombination\tcommit\tmachine\tprocessor\ttarget$names\tself cpu ms\tself wall ms\tself KB\tbytes\tinstructions\tstroll ns\tits node ns\tshoal ns\tits node ns\tcells ns\tits node ns\tstates"
  for run in ${@:-1 2 3 4 5 6 7 8 9 10 11}; do
    which=${plan[run - 1]}; at=$SECONDS; values=; k=0
    while read -r file name low top; do
      k=$((k + 1)); git show HEAD:$file > $file; done <<< "$settings"; k=0
    while read -r file name low top; do
      k=$((k + 1))
      if [ $which != 0 ]; then [ $(high $which $k) = 1 ] && value=$top || value=$low; sets $file $name $value; else value=present; fi
      values="$values\t$value"
    done <<< "$settings"
    for w in $worlds; do [ "${right[$w]:-}" ] || { plays $seed ${w%:*} ${w#*:}; right[$w]=$holds; }; done
    sh tools/counts/count.sh link $threads > $o/vary.txt 2>&1; [ -f $p/bin/make ] && [ -f $p/bin/puckc ] || { cat $o/vary.txt; fault "the seed does not link it"; }
    export PUCK_CORES=$threads
    timed $p/bin/make link $p/bin/own $self --polish -- @$p/make.list
    c=; w=; m=0
    for turn in 1 2; do
      timed $p/bin/own link $p/bin/again $self --polish -- @$p/make.list
      cmp -s $p/bin/own $p/bin/again || fault "the compiler that made itself makes other bytes"
      c=$(least "$c" $cpu); w=$(least "$w" $wall); [ $most -gt $m ] && m=$most
    done
    unset PUCK_CORES; ticks=
    for world in $worlds; do
      a=; b=
      for turn in 1 2; do
        plays $p/bin/puckc ${world%:*} ${world#*:}; a=$(least "$a" $own); b=$(least "$b" $node)
        [ $holds = ${right[$world]} ] || fault "${world%:*} holds $holds after ${world#*:} ticks, and ${right[$world]} with today's compiler"
      done
      ticks="$ticks\t$a\t$b"
    done
    code=$(objdump -d --no-show-raw-insn $p/bin/own | grep -cE '^ +[0-9a-f]+:')
    [ -f $rows ] && [ "$(head -1 $rows)" = "$(echo -e "$head")" ] || { [ -f $rows ] && mv $rows $rows.$begun; echo -e "$head" > $rows; }
    echo -e "$round\t$begun\t$half\t$run\t$which\t$commit\t$(uname -n)\t$processor\tx64$values\t$c\t$w\t$m\t$(stat -c %s $p/bin/own)\t$code$ticks\tright" | tee -a $rows
    echo "run $run took $((SECONDS - at)) s"
  done ;;
effects)
  awk -F'\t' -v k=$count -v round="$(basename "$2" .vary)" 'NR == 1 { split($0, head); next } $1 == round { row[$3 "." $4] = $0; commit[$6] }
    END { for (one in row) n++; for (one in commit) commits++
      if (n != 22 || commits != 1) { print round " has " n + 0 " of 22 runs, of " commits + 0 " commits"; exit 1 }
      split("self cpu ms,self wall ms,self KB,bytes,instructions,stroll ns,node of stroll ns,shoal ns,node of shoal ns,cells ns,node of cells ns", what, ",")
      split("AB=CE=FG,AC=BE=DG,AD=EF=CG,BC=AE=DF,BD=CF=EG,CD=BF=AG,AF=BG=DE,the halves", pair, ",")
      for (j = 1; j <= 11; j++) { at = 9 + k + j; split("", sum); split("", mid); all = 0; wide = 0
        for (one in row) { split(row[one], f, "\t"); v = f[at]; c = f[5] - 1; if (c < 0) { mid[f[3]] += v / 3; continue }
          all += v / 16; a = c % 2; b = int(c / 2) % 2; e = int(c / 4) % 2; d = int(c / 8) % 2
          s[1] = a; s[2] = b; s[3] = e; s[4] = d; s[5] = a + b + e; s[6] = b + e + d; s[7] = a + e + d
          s[8] = a + b + 1; s[9] = a + e + 1; s[10] = a + d + 1; s[11] = b + e + 1; s[12] = b + d + 1; s[13] = e + d + 1
          s[14] = a + s[6] + 1; s[15] = a + b + d
          for (x = 1; x <= 15; x++) sum[x] += (s[x] % 2 ? v : -v) / 8 }
        for (one in row) { split(row[one], f, "\t"); if (f[5] == 0) wide += (f[at] - mid[f[3]]) ^ 2 }
        mean = (mid[1] + mid[2]) / 2
        # The error of an effect is half that of one run, and with four degrees of freedom 2.78 of it is seen 19 times in 20.
        printf "%s: present %.0f, the sixteen %+.2f%% beside it, one run varies by %.2f%%, an effect is seen from %.2f%%\n", what[j], mean, 100 * (all / mean - 1), 100 * sqrt(wide / 4) / mean, 278 * sqrt(wide / 4) / 2 / mean
        for (x = 1; x <= 15; x++) if (x <= k || x > 7) printf "  %-14s %+.2f%%\n", (x <= 7 ? head[9 + x] : pair[x - 7]), 100 * sum[x] / mean } }' $rows ;;
esac
