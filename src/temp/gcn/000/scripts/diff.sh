# diff.sh <seed> [N]: only the words that differ, by their number, of a play that failed
W=6000 N=${2:-6} bash $(dirname $0)/show.sh $1 | python3 -c "
import sys
o=sys.stdin.read().split('\n'); print(o[0][:150])
for i in range(len(o)-1):
    if o[i].startswith('  port ') and o[i+1].startswith('  orig '):
        a=o[i].split()[1:]; b=o[i+1].split()[1:]; print(' '.join(a[:2]),[(k-1,x,y) for k,(x,y) in enumerate(zip(a,b)) if x!=y][:${3:-8}])
    elif o[i].startswith('first'): print(o[i])"
