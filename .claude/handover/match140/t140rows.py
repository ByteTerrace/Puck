import json,statistics as st,math
D='/home/deck/Source/Puck/.worktrees/l136/out/bench/t140/'
for f,t in (('runs6','l140t6'),('runs5','l140t5')):
    R={}
    for v in ('l139','l140',t):
        for s in (1,2,3):
            for l in open(D+'%s-%s-%d.json'%(v,f,s)):
                if l.startswith('{'):
                    j=json.loads(l); m=j['sides'][0]['alone']; R.setdefault(j['name'].split()[-1],{}).setdefault(v,[]).append((m['middle'],m['events']['wrong'],j['sides'][0]['bytes']))
    G={}
    print(f,'| 139 | 140 | table from',t[-1])
    for n,r in R.items():
        q={v:st.median(x[0] for x in r[v]) for v in r}; o=[n]
        for v in ('l139','l140',t): o.append('%.0f (%.0f..%.0f) w%.0f b%d'%(q[v],min(x[0] for x in r[v]),max(x[0] for x in r[v]),st.median(x[1] for x in r[v]),r[v][0][2]))
        for w in ('l139','l140'):
            c='*' if min(x[0] for x in r[t])>max(x[0] for x in r[w]) or max(x[0] for x in r[t])<min(x[0] for x in r[w]) else ''
            o.append('x%.3f%s of %s'%(q[t]/q[w],c,w[1:])); G.setdefault(w,[]).append(q[t]/q[w])
        G.setdefault('140 of 139',[]).append(q['l140']/q['l139']); print(' | '.join(o))
    print(f,'means',{k:round(math.exp(sum(map(math.log,x))/len(x)),4) for k,x in G.items()},'worst',{k:round(max(x),3) for k,x in G.items()})
