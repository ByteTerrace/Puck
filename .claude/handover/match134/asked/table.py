import json,statistics as st,math,sys
D='/home/deck/Source/Puck/out/bench/l136/asked/'; R={}
for v in ('l133','l134f'):
    for s in (1,2,3):
        try: L=open(D+v+'-%d.json'%s)
        except OSError: continue
        for l in L:
            if l.startswith('{'):
                j=json.loads(l); a=j['sides'][0]; m=a.get('alone') or {}
                if m.get('middle'): R.setdefault(j['name'].split()[-1],{}).setdefault(v,[]).append((m['middle'],m.get('events',{}).get('wrong'),a['bytes']))
f=lambda x:st.median(q[0] for q in x)
cols=[('ahead by 133: first, rest written','ahead','l133')]+([('ahead by F: first, rest table','ahead','l134f'),('plain by F: also first asked (not a table)','plain','l134f')] if any('l134f' in r for r in R.values()) else [])
print(len(R),'rows')
for name,form,v in cols:
    print(name); G={}
    for w in ('in','out'):
        for pos in ('first','middle','last'):
            for p in (80,95):
                o=[]
                for n in range(5,10):
                    b=R['%s_plain_%s_%d_%d'%(w,pos,n,p)]['l133']; a=R['%s_%s_%s_%d_%d'%(w,form,pos,n,p)].get(v)
                    if not a: o.append('-'); continue
                    q=f(a)/f(b); G.setdefault((w,n),[]).append(q); ov=min(x[0] for x in a)<=max(x[0] for x in b) and max(x[0] for x in a)>=min(x[0] for x in b)
                    o.append('%d: %.2f%s'%(n,q,' ' if ov else '*'))
                print('  %-3s %-6s %d '%(w,pos,p),'  '.join(o))
        print('  %s mean '%w,'  '.join('%d: %.2f'%(n,math.exp(st.mean(map(math.log,G[w,n])))) for n in range(5,10) if (w,n) in G))
