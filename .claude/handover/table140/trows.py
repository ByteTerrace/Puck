import json,statistics as st,math,os
D='/home/deck/Source/Puck/out/bench/l140/table/'
for f,t in (('runs6','140t6'),('runs5','140t5')):
    R={}
    for v in ('139','140',t):
        for s in (1,2,3):
            p=D+'%s-%s-%d.json'%(v,f,s)
            if not os.path.exists(p): continue
            for l in open(p):
                if l.startswith('{'):
                    j=json.loads(l); m=j['sides'][0]['alone']; R.setdefault(j['name'].split()[-1],{}).setdefault(v,[]).append((m['middle'],m['events']['wrong'],j['sides'][0]['bytes'],m['lowest'],m['highest']))
    if not R or not all(len(r.get(v,()))==3 for r in R.values() for v in ('139','140',t)): print(f,'not whole',{n:{v:len(x) for v,x in r.items()} for n,r in R.items()}); continue
    G={}
    for n,r in R.items():
        q={v:st.median(x[0] for x in r[v]) for v in r}; o=['%-15s'%n]
        for v in ('139','140',t): o.append('%.0f [%.0f-%.0f] w%.0f b%d'%(q[v],min(x[0] for x in r[v]),max(x[0] for x in r[v]),st.median(x[1] for x in r[v]),r[v][0][2]))
        for w in ('139','140'): o.append('x%.3f'%(q[t]/q[w])); G.setdefault('of '+w,[]).append(q[t]/q[w])
        G.setdefault('140 of 139',[]).append(q['140']/q['139']); print(' | '.join(o))
    print(f,{k:'x%.3f worst x%.3f'%(math.exp(sum(map(math.log,x))/len(x)),max(x)) for k,x in G.items()})
