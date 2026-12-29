import json,sys,statistics as st
D='/home/deck/Source/Puck/.worktrees/l136/out/bench/frequent/'; R={}
for v,k in (('l133','written'),('l134s','halving'),('l134t','table')):
    for s in (1,2,3):
        try: L=open(D+v+'-%d.json'%s)
        except OSError: continue
        for l in L:
            l=l.strip()
            if not l.startswith('{'): continue
            j=json.loads(l); a=j['sides'][0]; m=a.get('alone') or {}; e=m.get('events',{})
            R.setdefault(j['name'].split()[-1],{}).setdefault(k,[]).append((m.get('middle'),m.get('least'),e.get('wrong'),e.get('instructions'),e.get('jumps'),a['bytes'],m.get('spread')))
if __name__=='__main__':
    for n,r in R.items():
        o=['%-18s'%n]
        for k,x in r.items():
            y=[q[0] for q in x if q[0] is not None]
            o.append('%s none'%k if not y else '%s %.4g(%.4g..%.4g) w%.3g i%.4g b%d'%(k,st.median(y),min(y),max(y),st.median(q[2] for q in x if q[2] is not None),st.median(q[3] for q in x if q[3] is not None),x[0][5]))
        print(' | '.join(o))
