# show.sh <seed>: a play that failed in batch.py or zoo.sh again, with both lines of each thing that differs (env W width, N lines)
P=$(dirname $(dirname $(readlink -f $0))); f=$P/out/batch/$1.txt; C=$(python3 -c "print('days%d'%(30+$1%4) if b' course_' in open('$f','rb').readline() else ('zoo%d'%(20+$1%4)) if open('$f','rb').readline()[:60].split()[1][:4] in (b'one_',b'zoo_',b'fore',b'last',b'isle') else 'wild%d'%(10+$1%4))")
[ "$(head -c 60 $f | grep -c one_BigT)" = 1 ] && [ -f $P/out/titan2$(($1%4)).iso ] && C=titan2$(($1%4))
D=$P/out/show$$; mkdir -p $D; cp ${S:-$P/src}/*.puck $D/; python3 - $D <<'Q'
import sys
p=sys.argv[1]+'/duels.puck'; t=open(p).read()
a='      note_number(&own, k)\n      note(&own, "\\n")\n'; assert a in t
t=t.replace(a,'      note_number(&own, k)\n      note(&own, "\\n  port ")\n      note(&own, line)\n      note(&own, "\\n  orig ")\n      note(&own, theirs)\n      note(&own, "\\n")\n'); open(p,'w').write(t)
Q
N=${N:-12} CACHE=$P/out/cache/show bash $P/sh/one.sh $f $P/out/${Z:-$C}.iso $D show$$ | tr ';' '\n' | cut -c${O:-1}-${W:-700}; rm -r $P/out/show$$
