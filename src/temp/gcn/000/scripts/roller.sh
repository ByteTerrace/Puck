# roller.sh <seed> <tick>: who threw the first die in this tick (env Z copy); see who.py for the numbers
P=$(dirname $(dirname $(readlink -f $0))); T=$(python3 -c "
import re,sys
print(re.search(r'\ntick %d (\w+)'%(int(sys.argv[2])-1),open(sys.argv[1],'rb').read().replace(b'\0',b'').decode('latin1'))[1])" $P/out/batch/$1.txt $2)
rm -rf /tmp/hz_src; python3 $P/sh/who.py $T && S=/tmp/hz_src N=8 W=60 bash $P/sh/show.sh $1 | head -4
