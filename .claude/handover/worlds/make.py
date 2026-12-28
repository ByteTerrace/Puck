import os,resource,subprocess,sys,time,statistics as st,hashlib
W,O,T=sys.argv[1],os.path.abspath(sys.argv[2]),int(sys.argv[3]); P=dict(a.split('=') for a in sys.argv[4:]); R={b:[] for b in P}
for t in range(T):
    for b,p in P.items():
        d='%s/make-%s-%d'%(O,b,t); os.makedirs(d); time.sleep(2)
        a=resource.getrusage(resource.RUSAGE_CHILDREN); s=time.time()
        q=subprocess.run(['taskset','-c','2',p,'seed','--make',d,'--cache-at',d+'/cache'],cwd=W,env=dict(os.environ,PUCK_CORES='1'),capture_output=True,text=True)
        w=time.time()-s; e=resource.getrusage(resource.RUSAGE_CHILDREN); c=e.ru_utime+e.ru_stime-a.ru_utime-a.ru_stime
        h=[(f,hashlib.sha256(open(d+'/'+f,'rb').read()).hexdigest()[:12]) for f in sorted(os.listdir(d)) if os.path.isfile(d+'/'+f)]
        print(b,t,q.returncode,'wall %.2f processor %.2f'%(w,c),h,(q.stdout+q.stderr)[-300:] if q.returncode else '',flush=True); R[b].append((w,c))
for b,r in R.items(): print(b,'wall',st.median(x[0] for x in r),'processor',st.median(x[1] for x in r))
