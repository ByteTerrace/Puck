import json,statistics as st,math
D='/home/deck/Source/Puck/.worktrees/l136/out/bench/ahead/'; R={}
for v in ('l133','l134t','l134a'):
    for s in (1,2,3):
        for l in open(D+v+'-%d.json'%s):
            if not l.startswith('{'): continue
            j=json.loads(l); a=j['sides'][0]; m=a.get('alone') or {}; e=m.get('events',{})
            if m.get('middle') is not None: R.setdefault(j['name'].split()[-1],{}).setdefault(v,[]).append((m['middle'],e.get('wrong'),e.get('instructions'),a['bytes']))
W={'written':('l133','plain'),'first,written':('l133','ahead'),'table':('l134t','plain'),'first,table':('l134a','ahead')}
G={}
def get(k,w,pos,n,p):
    v,f=W[k]; return R['%s_%s_%s_%d_%d'%(w,f,pos,n,p)][v]
print(len(R),{v:min(len(r.get(v,[])) for r in R.values()) for v in ('l133','l134t','l134a')})
for w in ('in','out'):
  for pos in ('first','middle','last'):
    for p in (80,95):
      for n in range(5,10):
        x={k:get(k,w,pos,n,p) for k in W}; b=st.median(q[0] for q in x['written']); o=['%s %-6s %d %d'%(w,pos,p,n)]
        for k in W:
            y=[q[0] for q in x[k]]; m=st.median(y); G.setdefault((w,p,n,k),[]).append(m/b); G.setdefault((w,pos,p,k),[]).append(m/b); o.append('%s %.4g(%.4g..%.4g) x%.2f w%.3g'%(k,m,min(y),max(y),m/b,st.median(q[1] or 0 for q in x[k])))
        print(' | '.join(o))
gm=lambda y:math.exp(st.mean(map(math.log,y)))
print('GEOMEAN of three places, against written')
for w in ('in','out'):
  for p in (80,95):
    for n in range(5,10): print(w,p,n,' '.join('%s %.2f'%(k,gm(G[w,p,n,k])) for k in W))
print('BY PLACE')
for w in ('in','out'):
  for pos in ('first','middle','last'):
    for p in (80,95): print(w,pos,p,' '.join('%s %.2f'%(k,gm(G[w,pos,p,k])) for k in W))
