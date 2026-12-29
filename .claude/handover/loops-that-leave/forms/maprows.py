import statistics as st,sys
Z=sys.argv[1]+'/'; V=sys.argv[2:]; R={}
for v in V:
    for t in range(1,6):
        for l in open(Z+f'{v}-{t}.txt'):
            f=l.split()
            if len(f)>=5 and f[0].startswith('map'): R.setdefault((f[0],f[1]),{}).setdefault(v,[]).append((float(f[3]),f[4]))
for k,r in R.items():
    b=st.median(x[0] for x in r[V[0]]); print(*k,' '.join('%s %.2f [%.2f-%.2f] x%.3f'%(v,st.median(x[0] for x in r[v]),min(x[0] for x in r[v]),max(x[0] for x in r[v]),st.median(x[0] for x in r[v])/b) for v in V),'digests',len({x[1] for v in r for x in r[v]}))
