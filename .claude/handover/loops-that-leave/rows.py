import json,statistics as st,sys
D='/home/deck/Source/Puck/out/bench/leave/'
for f in sys.argv[1:]:
    R={}
    for v in ('139','leave'):
        for s in (1,2,3):
            for l in open(D+f+'-%s-%d.json'%(v,s)):
                if l.startswith('{'):
                    j=json.loads(l); a=j['sides'][0]; m=a.get('alone') or {}
                    if m.get('middle'): R.setdefault(j['name'].split()[-1],{}).setdefault(v,[]).append((m['middle'],m['lowest'],m['highest'],m['events'].get('wrong'),m['events'].get('instructions'),a['bytes'],m['layouts']))
    for n,r in R.items():
        g=lambda v,i,h=st.median: h(x[i] for x in r[v])
        print('%-14s'%n,' -> '.join('%.2f [%.2f-%.2f] places %.2f-%.2f wrong %.2f ins %.1f b%d'%(g(v,0),g(v,0,min),g(v,0,max),g(v,1,min),g(v,2,max),g(v,3),g(v,4),r[v][0][5]) for v in ('139','leave') if v in r),'x%.3f'%(g('leave',0)/g('139',0)) if len(r)==2 else '')
