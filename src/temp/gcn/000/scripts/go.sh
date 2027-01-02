# go.sh <kinds> <seed> <count> : the compiler, and if it is content fresh plays with these kinds, in short lines
P=$(dirname $(dirname $(readlink -f $0))); r=$(bash $P/sh/ck.sh 2>&1); echo "$r" | head -${H:-24}; echo "$r" | grep -q "errors 0" || exit 1
bash $P/sh/zoo.sh $1 $2 $3 -j 2 -q 1 | cut -c1-190 | tail -${T:-12}
