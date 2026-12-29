import json,statistics as st,math
D='/home/deck/Source/Puck/.worktrees/l136/out/bench/calls/'; R={}; V={'l133':'written','l134s':'halving','l134t':'table'}
for v in V:
    for s in (1,2,3):
        for l in open(D+v+'-%d.json'%s):
            if not l.startswith('{'): continue
            j=json.loads(l); a=j['sides'][0]; m=a.get('alone') or {}; e=m.get('events',{})
            if m.get('middle') is not None: R.setdefault(j['name'].split()[-1],{}).setdefault(V[v],[]).append((m['middle'],e.get('wrong'),e.get('instructions'),a['bytes']))
print(len(R),{v:min(len(r.get(v,[])) for r in R.values()) for v in V.values()})
G={}
for w in ('in','out'):
  for k in ('none','one','all'):
    for n in (10,12,16):
      for t in ('even_0','first_80','first_95','last_80','last_95'):
        x=R['w_%s_%s_%d_%s'%(w,k,n,t)]; b=[q[0] for q in x['written']]; o=['%-3s %-4s %d %-8s'%(w,k,n,t)]
        for v in V.values():
            y=[q[0] for q in x[v]]; m=st.median(y); r=m/st.median(b); G[w,k,n,t,v]=r
            c='*' if min(y)>max(b) or max(y)<min(b) else ' '
            o.append('%s %.4g(%.4g..%.4g) x%.2f%s w%.3g b%d'%(v,m,min(y),max(y),r,c,st.median(q[1] or 0 for q in x[v]),x[v][0][3]))
        print(' | '.join(o))
gm=lambda y:math.exp(st.mean(map(math.log,y)))
T=('even_0','first_80','first_95','last_80','last_95')
print('GEOMEAN against written: halving / table')
for w in ('in','out'):
  for k in ('none','one','all'):
    for n in (10,12,16):
      print(w,k,n,'all five %.2f/%.2f'%tuple(gm([G[w,k,n,t,v] for t in T]) for v in ('halving','table')),' '.join('%s %.2f/%.2f'%(t,G[w,k,n,t,'halving'],G[w,k,n,t,'table']) for t in T))
