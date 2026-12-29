import sys; sys.argv=['x']
from freq import R
import statistics as st,math
f=lambda x:[q[0] for q in x if q[0] is not None]
G={}
for w in ('in','out'):
    for pos in ('first','middle','last'):
        for p in (50,80,95):
            o=['%s %-6s %d'%(w,pos,p)]
            for n in range(4,10):
                r=R['%s_%s_%d_%d'%(w,pos,p,n)]; a={k:f(r[k]) for k in r}; b=st.median(a['written']); s=''
                for k in ('halving','table'):
                    q=st.median(a[k])/b; G.setdefault((w,p,n,k),[]).append(q)
                    c='*' if min(a[k])>max(a['written']) or max(a[k])<min(a['written']) else ' '
                    s+=' %.2f%s'%(q,c)
                o.append('%d:%s'%(n,s))
            print(' | '.join(o))
for w in ('in','out'):
    for p in (50,80,95):
        print(w,p,' '.join('%d: h%.2f t%.2f'%((n,)+tuple(math.exp(st.mean(map(math.log,G[w,p,n,k]))) for k in ('halving','table'))) for n in range(4,10)))
