#!/usr/bin/env bash
# Runs a command after each save and writes into a report who broke what.
usage() {
  cat <<'USAGE'
usage: watch.sh [-d dir] [-r report] [-t team.md] [-i seconds] [-T seconds] [-1] path... -- command [argument...]
  path...  files and folders to watch, from dir (default: here)
  -r  report (default out/team/check.txt); `touch <report>.stop` ends the watcher
  -t  team page whose table rows `| agent | paths |` say who owns what
  -i  seconds between looks (10)      -T  most seconds for one run of the command (300)
  -1  run once and end with the command's exit code
The command must write nothing into the watched paths. For a shell line: -- sh -c '...'
USAGE
}
die() { echo "watch.sh: $*" >&2; exit 2; }
dir=. report=out/team/check.txt team= every=10 most=300 once=
while getopts 'd:r:t:i:T:1h' o; do
  case $o in d) dir=$OPTARG;; r) report=$OPTARG;; t) team=$OPTARG;; i) every=$OPTARG;; T) most=$OPTARG;; 1) once=1;;
    h) usage; exit 0;; *) usage >&2; exit 2;; esac
done
shift $((OPTIND - 1))
paths=()
while [ $# -gt 0 ] && [ "$1" != -- ]; do paths+=("${1%/}"); shift; done
[ "$1" = -- ] && shift
[ ${#paths[@]} -gt 0 ] && [ $# -gt 0 ] || { usage >&2; exit 2; }
cd "$dir" || die "no folder $dir"
for p in "${paths[@]}"; do [ -e "$p" ] || die "nothing to watch at $p"; done
command -v "$1" > /dev/null || die "no command $1"
[ -z "$team" ] || [ -f "$team" ] || die "no team page $team"
for p in "${paths[@]}"; do
  case "${report#./}" in "${p#./}"/*) die "the report $report lies in the watched $p";; esac
  [ "$p" != . ] || die "watch the source folders, not the whole tree"
done
mkdir -p "$(dirname "$report")" || die "cannot make the folder of $report"
rm -f "$report.stop"
tmp=$(mktemp -d) || die "no temporary folder"
trap 'rm -rf "$tmp"' EXIT

look() { find "${paths[@]}" -type f -not -path '*/.git/*' -printf '%p\t%T@ %s\n' 2> /dev/null | LC_ALL=C sort > "$1"; }

# Adds the owner to each file name on standard input. The longest owned path that fits wins.
owners() {
  awk -v team="$team" '
    BEGIN {
      while (team != "" && (getline line < team) > 0) {
        if (split(line, c, "|") < 4) continue
        gsub(/[` ]/, "", c[2]); gsub(/`/, "", c[3]); n = split(c[3], ps, /[ ,]+/)
        for (i = 1; i <= n; i++) if (ps[i] ~ /[\/.]/) { sub(/\*+$/, "", ps[i]); own[ps[i]] = c[2] }
      }
    }
    { best = ""; who = ""
      for (p in own) if (($0 == p || (p ~ /\/$/ && index($0, p) == 1)) && length(p) > length(best)) { best = p; who = own[p] }
      print "  " $0 (who != "" ? "  (" who ")" : team != "" ? "  (no owner)" : "") }'
}

was=$tmp/was now=$tmp/now; : > "$was"; first=1
while [ ! -f "$report.stop" ]; do
  look "$now"
  if [ -n "$first" ] || ! cmp -s "$was" "$now"; then
    for _ in 1 2 3; do cp "$now" "$tmp/seen"; sleep 2; look "$now"; cmp -s "$tmp/seen" "$now" && break; done
    at=$(date +%H:%M:%S)
    changed=; [ -n "$first" ] || changed=$(LC_ALL=C comm -3 "$was" "$now" | sed 's/^\t//' | cut -f1 | LC_ALL=C sort -u)
    cp "$now" "$was"; first=
    timeout "$most" "$@" > "$tmp/out" 2>&1; code=$?
    {
      case $code in
        0) echo "$at OK";;
        124) echo "$at TIMED OUT after $most s: $*";;
        *) echo "$at FAILED with $code. Whoever has the file mends it now: $*";;
      esac
      [ -z "$changed" ] || { echo "changed since the last run:"; echo "$changed" | owners; }
      if [ $code -ne 0 ]; then
        tr '\\' '/' < "$tmp/out" > "$tmp/slashed"
        cut -f1 "$now" > "$tmp/files"
        named=$(while IFS= read -r f; do grep -qF -- "${f#./}" "$tmp/slashed" && echo "$f"; done < "$tmp/files")
        [ -n "$named" ] || named=$(while IFS= read -r f; do grep -qwF -- "${f##*/}" "$tmp/slashed" && echo "$f"; done < "$tmp/files")
        [ -z "$named" ] || { echo "named in the output:"; echo "$named" | owners; }
        echo "output ($(wc -l < "$tmp/out") lines, the first 60):"; head -60 "$tmp/out" | cut -c1-200
      fi
    } > "$report.tmp" && mv "$report.tmp" "$report" || die "cannot write $report"
    head -1 "$report"
    [ -z "$once" ] || exit $code
  fi
  sleep "$every"
done
echo "watch.sh: stopped"
