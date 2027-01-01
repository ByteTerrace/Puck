# ask.sh <seed> <tick> <word, with c for the cast>: what the port has there, shown in place of its dice (env Z copy, S sources, SEED the dice of the port in that tick where they differ)
P=$(dirname $(dirname $(readlink -f $0))); D=$P/out/ask$$; mkdir -p $D; cp ${S:-$P/src}/*.puck $D/
python3 - $D "$3" $P/out/batch/$1.txt $2 <<'Q'
import sys,re
p=sys.argv[1]+'/outings.puck'; t=open(p).read(); a='  Tellers.word(&w, o.cast.dice.seed)'; assert a in t
e=re.sub(r'\bc\.','o.cast.',sys.argv[2])
import os
T=os.environ.get('SEED') or sys.argv[4] != '-1' and re.search(r'\ntick %s (\w+)'%sys.argv[4],open(sys.argv[3],'rb').read().replace(b'\0',b'').decode('latin1'))[1]
e='if %s then %s else o.cast.dice.seed'%('o.cast.dice.seed == 0x'+T if sys.argv[4]!='-1' else 'true',e); open(p,'w').write(t.replace(a,'  Tellers.word(&w, %s)'%e))
Q
S=$D Z=$Z N=40 bash $P/sh/show.sh $1 | grep -a -A2 "tick\|rror" | head -${H:-8}; rm -r $P/out/ask$$
