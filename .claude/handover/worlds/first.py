# Is a first run quicker by its new folder, or by a core that is awake? python3 first.py <checkout> <puckc> <out> <turns> <world=ticks>...
# N: a new --out folder each turn, so it compiles first. O: an old folder. W: an old folder behind 10 s of work on the same thread. S: a new folder whose build cache is full.
# Thread 2, --cores 1. perf stat says cycles and instructions of each quarter of a second, so the clock and the work of the ticks stand apart from the start.
import os,re,shutil,statistics as st,subprocess,sys,time
W,PC,C,T=os.path.abspath(sys.argv[1]),os.path.abspath(sys.argv[2]),os.path.abspath(sys.argv[3]),int(sys.argv[4]); os.sched_setaffinity(0,{0}); os.makedirs(C,exist_ok=True)
def run(w,n,k,t):
    out='%s/%s-%s'%(C,k,w)
    if k in 'NS': shutil.rmtree(out,ignore_errors=True)
    cache=out+'/cache' if k!='S' else C+'/kept-'+w
    if k=='W': subprocess.run(['taskset','-c','2','timeout','10','sh','-c','while :; do :; done'])
    else: time.sleep(4)
    a=time.time(); q=subprocess.run(['perf','stat','-I','250','-x,','-e','cycles:u,instructions:u,task-clock','-o',C+'/stat.txt','taskset','-c','2',PC,'run','worlds/'+w,'--fresh','--ticks',str(n),'--seed','7','--out',out,'--cache-at',cache,'--cores','1'],capture_output=True,text=True,cwd=W); a=time.time()-a
    m=re.search(r'instants took (\d+) ns each',q.stdout+q.stderr)
    if q.returncode or not m: print('FAULT',w,k,(q.stdout+q.stderr)[-800:]); sys.exit(1)
    d={}
    for l in open(C+'/stat.txt'):
        f=l.strip().split(',')
        if len(f)>4 and re.match(r'[0-9.]+$',f[1]): d.setdefault(float(f[0]),{})[f[3].split(':')[0]]=float(f[1])
    v=[(x['cycles']/x['task-clock']/1e6,x['instructions']/x['cycles']) for x in d.values() if len(x)==3 and x['task-clock']>200]
    return int(m[1]),a,v
for s in sys.argv[5:]:
    w,n=s.split('='); R={}
    for k in 'OWS': run(w,int(n),k,-1)
    for t in range(T):
        for k in ('NOWS' if t%2==0 else 'SWON'): R.setdefault(k,[]).append(run(w,int(n),k,t))
    for k in 'NOWS':
        v=R[k]; print('%-10s %s %9.2f us [%.2f-%.2f] wall %.1f'%(w,k,st.median(x[0] for x in v)/1e3,min(x[0] for x in v)/1e3,max(x[0] for x in v)/1e3,st.median(x[1] for x in v)),'last run, GHz/instructions a cycle by quarter seconds:',' '.join('%.2f/%.2f'%z for z in v[-1][2][-14:]),flush=True)
