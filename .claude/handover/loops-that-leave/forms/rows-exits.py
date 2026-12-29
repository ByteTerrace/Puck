import json,statistics as st,sys,os
Z='/home/deck/Source/Puck/out/bench/exits/'; V=sys.argv[1].split(','); base=V[0]
for f in sys.argv[2:]:
    R={}
    for v in V:
        for s in (1,2,3):
            p=Z+f+'-%s-%d.json'%(v,s)
            if not os.path.exists(p): continue
            for l in open(p):
                if l.startswith('{'):
                    j=json.loads(l); a=j['sides'][0]; m=a.get('alone') or {}
                    if m.get('middle'): R.setdefault(j['name'].split()[-1],{}).setdefault(v,[]).append((m['middle'],m['lowest'],m['highest'],m['events'].get('wrong') or 0,m['events'].get('instructions') or 0,a['bytes'],m['events'].get('jumps') or 0))
    for n,r in R.items():
        print(n)
        for v in V:
            if v not in r: continue
            c=[x[0] for x in r[v]]; b=st.median(x[0] for x in r[base]) if base in r else 0
            print('  %-4s %9.2f [%.2f-%.2f] places %.2f-%.2f x%.3f ins %.1f jumps %.1f wrong %.2f b%d n%d'%(v,st.median(c),min(c),max(c),min(x[1] for x in r[v]),max(x[2] for x in r[v]),st.median(c)/b if b else 0,st.median(x[4] for x in r[v]),st.median(x[6] for x in r[v]),st.median(x[3] for x in r[v]),r[v][0][5],len(c)))
