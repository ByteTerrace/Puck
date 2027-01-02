# evenings.sh <first seed> <count>: plays of ground levels that come back shortly before sunset (every fifth seed) and go on into the night
P=$(dirname $(dirname $(readlink -f $0))); a=$1
for k in $(seq 0 $(($2-1))); do sh $P/sh/days_play.sh $((a+5*k)) 1 -t 900 -q 1 2>/dev/null | head -1; done
