import subprocess,sys,statistics as st,os
Z='/home/deck/Source/Puck/out/bench/exits/'; V=sys.argv[2:]; R={}
for t in range(int(sys.argv[1])):
    for v in (V if t%2==0 else V[::-1]):
        o=subprocess.run(['taskset','-c','2',Z+'rivals-'+v,'--only','map_miss'],capture_output=True,text=True).stdout
        for l in o.splitlines():
            f=l.split()
            if f and f[0]=='map_miss': R.setdefault(f[1],{}).setdefault(v,[]).append(float(f[3]))
for s,r in R.items():
    b=st.median(r[V[0]])
    for v in V: x=sorted(r[v]); print('%-8s %-4s %.2f x%.3f  %s'%(s,v,st.median(x),st.median(x)/b,' '.join('%.1f'%i for i in x)))
