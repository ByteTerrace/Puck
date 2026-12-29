import json,statistics as st
D='/home/deck/Source/Puck/.worktrees/l136/out/bench/leave/'; R={}
for i in ('upper','baseline'):
  for v in ('l139','lleave'):
    for s in [(f,t) for f in ('light','exits') for t in (1,2,3)]:
        try: L=open(D+'%s-%s-%s-%d.json'%(i,v,s[0],s[1]))
        except OSError: continue
        for l in L:
            if not l.startswith('{'): continue
            j=json.loads(l); m=j['sides'][0].get('alone') or {}; e=m.get('events',{})
            if m.get('middle') is not None: R.setdefault((i,j['name']),{}).setdefault(v,[]).append((m['middle'],m.get("lowest"),m.get("highest"),e.get('wrong'),e.get('instructions'),j['sides'][0]['bytes'],m.get('spread')))
print('cycles of the core a call: middle over the places of a row, median of the seeds (least..most seed); then the least and the most place')
for (i,n),r in R.items():
    if len(r)<2: continue
    o=['%-8s %-40s'%(i,n)]; a,b=r['l139'],r['lleave']
    for k,x in (('139',a),('leave',b)):
        y=[q[0] for q in x]; o.append('%s %.4f (%.4f..%.4f) places %s wrong %.0f ins %.0f b%d n%d'%(k,st.median(y),min(y),max(y),'-' if x[0][1] is None or x[0][2] is None else '%.4f..%.4f'%(min(q[1] for q in x),max(q[2] for q in x)),st.median(q[3] or 0 for q in x),st.median(q[4] or 0 for q in x),x[0][5],len(x)))
    c=' CLEAR' if min(q[0] for q in b)>max(q[0] for q in a) or max(q[0] for q in b)<min(q[0] for q in a) else ''
    o.append('x%.3f%s'%(st.median(q[0] for q in b)/st.median(q[0] for q in a),c)); print(' | '.join(o))
