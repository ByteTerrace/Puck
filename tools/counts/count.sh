#!/bin/sh
# Counts what the new compiler does right and wrong, on Windows (the bash of Git) and Linux, from any checkout.
#
#     sh tools/counts/count.sh <what> [jobs]
#
#   link           the seed links the new compiler: `make` (whole/selfmaking) and `puckc` (whole/commanding)
#   seed           `puckc` for Windows and Linux anew into bootstrap/seed, linked by the one that is there; from a clean checkout only
#   x64 wide web   cases and src/std for that target, without and with the passes, and what differs between the two
#   arm            the same for ARM64 programs of Linux. $ARM_RUN stands in front of each and runs it, as `qemu-aarch64`
#                  or `podman exec -w <this folder> <container>`; without one they are made and not run
#   cases          x64, wide and web
#   faulty         cases/refused: whether each gets the code that it says on the line that it says it of
#   same           the compiler made by itself with the passes against the one of the seed: exit codes, messages and bytes
#   self           time and most memory of the self-link by the seed and by this one, 1 and 6 threads, 3 times
#   ticks          time of a tick of stroll, shoal and cells, by today's compiler and by the new one, 3 times
#   all            link, cases, faulty and same
#
# [jobs] programs are tried side by side, with one thread each: 4 if nothing is said. All that comes of it goes to
# out/counts, a line for each file to out/counts/<count>.txt and what is said here to out/counts/said.txt as well.
# `right`: its blocks hold. `bare`: it compiles and has no block that would ask it. `made`: it compiles and cannot run here.
# Whoever changes the sources says `link` again. The other counts link only what is not there yet.
# Without node the programs of `web` are made and not run. NODE=<path> names another node than the first on the PATH. It has
# to know tables of 64 bits, which Node 22 does not.
set -u
export LC_ALL=C
cd "$(dirname "$0")/../.." || exit 2
here=tools/counts; o=out/counts; make_time=${MAKE_TIME:-60}; run_time=${RUN_TIME:-60}
case $(uname -s) in
  Linux) system=linux; platform=linux; exe= ;;
  MINGW*|MSYS*) system=win; platform=windows; exe=.exe ;;
  *) echo "count.sh runs on Windows and Linux only"; exit 2 ;;
esac
seed=$PWD/bootstrap/seed/puckc$exe; make=$PWD/$o/bin/make$exe; own=$PWD/$o/bin/own$exe
selfmaking=src/compiler/whole/selfmaking.puck; commanding=src/compiler/whole/commanding.puck
mkdir -p $o/bin $o/try $o/rows

# The files that the program [1] is made of, without itself.
sources() {
  { echo "$1"; find src/compiler -name '*.puck' ! -path 'src/compiler/out/*' | sort
    for f in src/puckc/*.puck; do echo "$f"; done
    find src/std -name '*.puck' | sort; for f in src/host/*.puck; do echo "$f"; done; } | awk -f $here/closure.awk
  find src/std src/host/store src/host/$system -name '*.puck'
  for f in src/puckc/shell src/host/gates src/host/faults src/host/installs src/host/terminal src/host/test-root/root; do echo $f.puck; done
}

# Has the seed link the program [2] as [1].
seeded() {
  sources $2 | sort -u > $o/$1.list; rm -f $o/bin/$1$exe
  PUCK_CORES=$jobs PUCK_CACHE_AT=$PWD/$o/cache "$seed" link $2 $(cat $o/$1.list) --platform $platform --out-file $o/bin/$1$exe > $o/$1.txt 2>&1
  [ -f $o/bin/$1$exe ] && return
  echo "$1 does not link:"; grep -A6 "error\|^puckc" $o/$1.txt | cut -c1-200 | head -40; exit 1
}
# Both programs lie in out/counts/bin first, so a mistake leaves the seed as it was.
seeds() {
  if [ -n "$(git status --porcelain -- src tools)" ]; then echo "seed: the checkout has changes in src or tools"; exit 1; fi
  for system in win linux; do
    platform=windows; [ $system = win ] || platform=linux
    sources $commanding | sort -u > $o/seed-$system.list; rm -f $o/bin/seed-$system
    PUCK_CORES=$jobs PUCK_CACHE_AT=$PWD/$o/cache "$seed" link $commanding $(cat $o/seed-$system.list) --platform $platform --out-file $o/bin/seed-$system > $o/seed-$system.txt 2>&1
    [ -f $o/bin/seed-$system ] || { echo "seed for $system does not link:"; grep -A6 "error\|^puckc" $o/seed-$system.txt | cut -c1-200 | head -40; exit 1; }
  done
  # Windows writes over no program that runs, but lets it have another name.
  [ ! -f bootstrap/seed/puckc.exe ] || mv bootstrap/seed/puckc.exe $o/old-puckc-$(date +%s).exe
  cp $o/bin/seed-win bootstrap/seed/puckc.exe; cp $o/bin/seed-linux bootstrap/seed/puckc; chmod +x bootstrap/seed/puckc; chmod -x bootstrap/seed/puckc.exe
  sha256sum bootstrap/seed/puckc bootstrap/seed/puckc.exe
}
linked() { [ -f $o/bin/make$exe ] || { seeded make $selfmaking; echo "linked: make"; }; }
commands() { [ -f $o/bin/puckc$exe ] || { seeded puckc $commanding; echo "linked: puckc"; }; }
# The compiler as it ships: made by itself with the passes.
selfmade() {
  [ -f "$own" ] && return
  PUCK_CORES=$jobs "$make" link $o/bin/own$exe $selfmaking --polish -- @$o/make.list > $o/own.txt 2>&1 && return
  echo "it does not make itself:"; grep -v "^ " $o/own.txt | cut -c1-200 | head -20; exit 1
}

# What stands first in what the compiler said in the file [1], without what is only a remark.
first() { grep -v ': \(error \)\{0,1\}\(E018\|T043\|X005\|D002\):' "$1" | grep -m1 '[^ ]' | tr '\t' ' ' | cut -c1-240; }

# One program: `--one <count> <target> <passes or -> <file>`. Writes its line into out/counts/rows/<count>.
one() {
  flat=$(echo "$4" | tr '/' '-'); flat=${flat%.puck}; at=$o/try/$1; p=$at/$flat$exe; said=$at/$flat.txt
  passes=; [ "$3" = - ] || passes=$3
  [ $2 = arm ] && passes="$passes --linux"
  timeout $make_time "${BY:-$make}" $2 $p $4 $passes -- @$o/std.list > $said 2>&1; code=$?; how=
  sum=-; [ $code = 0 ] && sum=$(cksum < $p | tr ' ' '-')
  case $code in 0) ;; 4) how=refused ;; 124) how=slow ;; *) how="stops $code" ;; esac
  grep -q "puckc bug\|fault of puckc" $said && how=fault
  if [ "${ONLY_MAKE:-}" ]; then how="$code $(cksum < $said | tr ' ' '-')"
  elif [ -z "$how" ]; then
    if [ $2 = web ]; then
      if [ "$node" ]; then timeout $run_time "$node" --stack-size=7000 $here/case.mjs $p > $said 2>&1; code=$?; else code=none; fi
    elif [ $2 = arm ]; then
      if [ "${ARM_RUN:-}" ]; then timeout $run_time $ARM_RUN ./$p > $said 2>&1 < /dev/null; code=$?; else code=none; fi
    else timeout $run_time ./$p > $said 2>&1 < /dev/null; code=$?; fi
    case $code in 0) how=right ;; 1) how=wrong ;; none) how=made ;; 124) how=endless ;; *) how="ends $code" ;; esac
    [ "$how" = right ] && { grep -Eq '^ *(example|property|identity)' $4 || how=bare; }
  fi
  printf '%s\t%s\t%s\t%s\n' "$how" "$4" "$sum" "$(first $said)" > $o/rows/$1/$flat; rm -f $p $said
}

# One faulty program: `--faulty <count> <file>`.
faulty() {
  flat=${2##*/}; flat=${flat%.puck}; at=$o/try/$1; said=$at/$flat.txt
  timeout $make_time "$make" x64 $at/$flat$exe $2 -- @$o/std.list > $said 2>&1; code=$?
  got=$(awk -f $here/says.awk code=$code $2 $said)
  # What only a run or a proof tells is asked of `check`, which knows cases by itself and names what does not fit. `words`:
  # code and line fit, and the message lacks words that the case asks for.
  if echo "$got" | grep -Eq ' X0(04|11|12)( |$)'; then
    timeout $make_time $o/bin/puckc$exe check $2 > $said 2>&1; code=$?
    case $code in 0) how=right ;; 1) how=words; grep -Eq ': (missing expected|unexpected) diagnostic' $said && how=other ;; 124) how=slow ;; *) how=stops ;; esac
    got="$how	${got#*	}"
  fi
  # What is wrong in a world or a node is told where its plan is made, and what is wrong in a new state of it where the
  # plan before it lies in the same folder.
  if [ "${got%%	*}" != right ] && ! echo "$got" | grep -Eq ' X0(04|11|12)( |$)' && grep -Eq '^(world|node) ' $2; then
    before=${2%.puck}.before.puck
    [ ! -f $before ] || timeout $make_time $o/bin/puckc$exe compose $before --out $at/$flat.d > /dev/null 2>&1
    timeout $make_time $o/bin/puckc$exe compose $2 --out $at/$flat.d >> $said 2>&1; composed=$?
    [ $composed = 0 ] || [ $code != 0 ] || code=4
    got=$(awk -f $here/says.awk code=$code $2 $said)
  fi
  printf '%s\t%s\t%s\n' "$got" "$2" "$(first $said)" > $o/rows/$1/$flat; rm -rf $at/$flat$exe $said $at/$flat.d
}

begins() { rm -rf $o/rows/$1 $o/try/$1; mkdir -p $o/rows/$1 $o/try/$1; }
ends() { find $o/rows/$1 -type f | sort | xargs cat > $o/$1.txt; rm -rf $o/try/$1; }
programs() { ls cases/*.puck; find src/std -name '*.puck' | sort; }

# The count [1] of the target [2] with the passes [3], or `-`.
counts() {
  begins $1; programs | xargs -P $jobs -I{} sh $here/count.sh --one $1 $2 $3 {}; ends $1
  awk -F'\t' -v name=$1 '{ all[$1]++; part[($2 ~ /^cases/ ? "cases  " : "library") "\t" $1]++ }
    END { for (k in part) { split(k, w, "\t"); line[w[1]] = line[w[1]] "  " w[2] " " part[k] }
      for (k in line) print name " " k ":" line[k] }' $o/$1.txt | sort
}
# Whether node, if there is one, can run what we make.
has_tables() {
  node=$(command -v "${NODE:-node}")
  if [ -z "$node" ]; then
    [ -z "${NODE:-}" ] || { echo "there is no node at $NODE"; return 1; }
    return 0
  fi
  "$node" -e "new WebAssembly.Table({ element: 'anyfunc', address: 'i64', initial: 1n })" 2> /dev/null && return 0
  echo "$node ($("$node" --version)) has no tables of 64 bits, so it runs nothing of ours: name another with NODE=<path>"; return 1
}

target() {
  if [ $1 = web ]; then has_tables || return 2; fi
  counts $1 $1 -; counts $1-passes $1 --polish
  awk -F'\t' 'NR == FNR { how[$2] = $1; next } how[$2] != $1 { n++; print "  " $2 " | without " how[$2] " | with " $1 "  " $4 }
    END { print n + 0 " differ between without and with the passes" }' $o/$1.txt $o/$1-passes.txt
  awk -F'\t' '$1 != "right" && $1 != "bare" && $1 != "made" { print "  " $1 "  " $2 "  " $4 }' $o/$1.txt
}

refused() {
  commands; begins faulty; ls cases/refused/*.puck | xargs -P $jobs -I{} sh $here/count.sh --faulty faulty {}; ends faulty
  awk -F'\t' '$1 == "none" { left++; next }
    { k = $2 ~ / X0(04|11|12)( |$)/ ? "X004 X011 X012" : $2 ~ / E01(1|4|8|9)( |$)/ ? "E011 E014 E018 E019" : "all others"; n[k "\t" $1]++; all[k]++ }
    END { for (k in n) { split(k, w, "\t"); line[w[1]] = line[w[1]] "  " w[2] " " n[k] }
      for (k in line) print "faulty " k " (" all[k] "):" line[k]; print "left out: " left + 0 }' $o/faulty.txt | sort
  awk -F'\t' '$1 == "passes" || $1 == "stops" { print "  " $1 "  " $3 "  wants" $2 }' $o/faulty.txt
}

# Two compilers over all programs, right and faulty: how each ended, what it said and the bytes that it made.
same() {
  selfmade
  for by in make own; do
    begins same; { programs; ls cases/refused/*.puck; } |
      ONLY_MAKE=1 BY=$PWD/$o/bin/$by$exe xargs -P $jobs -I{} sh $here/count.sh --one same x64 - {}
    ends same; mv $o/same.txt $o/same-$by.txt
  done
  awk -F'\t' 'NR == FNR { was[$2] = $1 " " $3; next } { all++ } was[$2] != $1 " " $3 { n++; print "  " $2 "  " was[$2] " | " $1 " " $3 }
    END { print "same: " all " programs, " n + 0 " differ between the compiler of the seed and the one that made itself" }' $o/same-make.txt $o/same-own.txt
}

# Runs the words behind the label [1] and prints how long it took and the most memory that it held.
measured() {
  label=$1; shift; at=$(date +%s%N); most=0
  if [ $system = linux ]; then
    "$@" > $o/measured.txt 2>&1 & id=$!
    while now=$(awk '/^VmHWM/ { print $2 }' /proc/$id/status 2> /dev/null) && [ "$now" ]; do most=$now; sleep 0.02; done
    wait $id; code=$?; ms=$((($(date +%s%N) - at) / 1000000)); most=$((most / 1024))
  else
    program=$(cygpath -w "$1"); shift
    got=$(P=$program A=$* O=$o/measured.txt powershell -NoProfile -Command '$w = [Diagnostics.Stopwatch]::StartNew(); $p = Start-Process $env:P $env:A -PassThru -NoNewWindow -RedirectStandardOutput $env:O; $h = $p.Handle; $m = 0; while (-not $p.WaitForExit(20)) { $p.Refresh(); $m = [Math]::Max($m, $p.PeakWorkingSet64) }; "$($p.ExitCode) $($w.ElapsedMilliseconds) $([int]($m / 1MB))"' | tr -d '\r')
    code=${got%% *}; got=${got#* }; ms=${got% *}; most=${got#* }
  fi
  echo "$label: exit $code, $ms ms, $most MB"
}

case ${1:-} in
  --one) shift; node=$(command -v "${NODE:-node}"); one "$@"; exit ;;
  --faulty) shift; faulty "$@"; exit ;;
esac

jobs=${2:-4}; export PUCK_CORES=1

# The self-link by both compilers, from nothing kept.
self() {
  linked; selfmade
  for cores in 1 6; do for turn in 1 2 3; do
    export PUCK_CORES=$cores
    rm -rf $o/none; PUCK_CACHE_AT=$PWD/$o/none measured "today, $cores threads, $turn" "$seed" link $selfmaking $(cat $o/make.list) --platform $platform --out-file $o/try/today$exe
    measured "new without the passes, $cores threads, $turn" "$own" link $o/try/new$exe $selfmaking -- @$o/make.list
    measured "new with the passes, $cores threads, $turn" "$own" link $o/try/new-passes$exe $selfmaking --polish -- @$o/make.list
  done; done
  cmp $o/try/new-passes$exe "$own" && echo "the compiler that made itself makes itself again, byte for byte"
  ls -l $o/try/today$exe $o/try/new$exe $o/try/new-passes$exe | awk '{ print $5, $NF }'
}

# A long and a short run of a world, so that the start falls out of the difference. A start of the new compiler takes some
# seconds and varies by more than 100 ms, which is all that 36,000 ticks of stroll or shoal take, so these two run longer.
short=3600
plays() { measured "$2, $3 ticks, $4" "$1" run worlds/$2 --fresh --ticks $3 --seed 7 --out $o/worlds-$5 | tee $o/played.txt; ms=$(sed 's/.*, \([0-9]*\) ms.*/\1/' $o/played.txt); }
ticks() {
  linked; selfmade; commands
  PUCK_CORES=$jobs "$own" link $o/bin/commands$exe $commanding --polish -- @$o/puckc.list > $o/commands.txt 2>&1 || { echo "the new puckc is not made:"; head -20 $o/commands.txt; exit 1; }
  unset PUCK_CORES
  for world in stroll shoal cells; do long=723600; [ $world = cells ] && long=36000; for by in today new; do
    program=$seed; [ $by = today ] || program=$PWD/$o/bin/commands$exe
    plays "$program" $world 60 "$by, the first makes the plans" $by
    for turn in 1 2 3; do
      plays "$program" $world $short "$by, $turn" $by; few=$ms; plays "$program" $world $long "$by, $turn" $by
      echo "$world $by $turn: $(((ms - few) * 1000 / (long - short))) us a tick"
    done
  done; done
}

what() {
  case $1 in link) rm -f $o/bin/*; linked; commands ;; seed | same | self | ticks) ;; *) linked ;; esac
  case $1 in
    link) ;;
    seed) seeds ;;
    x64 | wide | arm | web) target $1 ;;
    cases) for one in x64 wide web; do target $one; done ;;
    faulty) refused ;;
    same) linked; same ;;
    self) self ;;
    ticks) ticks ;;
    all) what link; what cases; what faulty; what same ;;
    *) sed -n '2,/^set -u/p' $here/count.sh | sed '$d;s/^# \{0,1\}//'; return 2 ;;
  esac
}

[ "$platform" = windows ] || uname -srm
{ find src/std -name '*.puck' | sort; echo src/compiler/shader_math.puck; } > $o/std.list
{ echo "== ${1:-} $(date '+%F %H:%M:%S'), sources $(git log -1 --format=%h 2> /dev/null), $platform, $jobs side by side"; what "${1:-}"; echo "== through $(date +%H:%M:%S)"; } 2>&1 | tee -a $o/said.txt
