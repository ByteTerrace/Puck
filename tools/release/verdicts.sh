#!/usr/bin/env bash
# From the checkout after land now --only ..., with its exit status as success or failure.
set -euo pipefail
summary=${GITHUB_STEP_SUMMARY:-out/summary.md}
if [[ $1 == success ]]; then
  # Leave the run page to failures and incomplete comparisons. The full table is in the log.
  awk '$2 == "known" || $2 == "unheld" { print "    " $1, $2 }' out/tnow-only/table.txt >> "$summary"
  exit 0
fi

# A group may die before printing its verdict. land writes a provisional BAD row before starting it.
reported=false
for row in out/tnow-only/.status/*.row; do
  [[ -f "$row" ]] && grep -q '^BAD ' "$row" || continue
  group=$(basename "$row" .row)
  [[ $group =~ ^[a-z0-9-]+$ ]] || exit 1
  reason=$(sed -n '2p' "$row" | cut -c1-1200 | tr -d '\r')
  printf '    %s: BAD %s\n' "$group" "$reason" >> "$summary"
  printf '::error title=%s::%s\n' "$group" "${reason//%/%25}"
  reported=true
done
if [[ -f out/tnow-only/table.txt ]]; then
  while read -r group verdict reason; do
    if [[ $verdict == BAD && $reason == 'did not run' && $group =~ ^[a-z0-9-]+$ ]]; then
      printf '    %s: BAD did not run\n' "$group" >> "$summary"
      printf '::error title=%s::did not run\n' "$group"
      reported=true
    fi
  done < out/tnow-only/table.txt
fi
if ! "$reported"; then
  echo '::error::land failed outside a group or before writing its verdict'
  tail -n 12 out/said.txt | tr -d '\r' | cut -c1-500 | sed 's/^/    /' >> "$summary"
fi
# The first failed assertion often says more than a trial's exit code.
for log in out/tnow-only/*.out; do
  [[ -f "$log" ]] || continue
  grep -m 1 -A 3 '^FAIL' "$log" | tr -d '\r' | cut -c1-300 | sed 's/^/    /' >> "$summary" || test $? = 1
done
echo $'\nFull output in the logs artifact for this job.' >> "$summary"
