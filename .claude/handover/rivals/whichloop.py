# Which loops move a row between two programs with the same instructions but for nop: python3 whichloop.py <a> <b> <row> <size number> [<turns>]
# ns for an operation by innermost loop, from samples of cycles during that size, with the place of its head in a line of 64 bytes.
import bisect,collections,os,re,subprocess,sys,time,statistics as st
sys.path.insert(0,os.path.dirname(os.path.abspath(__file__))); from loops import fs,loops
A,B,ROW,K=sys.argv[1],sys.argv[2],sys.argv[3],int(sys.argv[4]); T=int(sys.argv[5]) if len(sys.argv)>5 else 2
nop=lambda t:re.match(r'(data16 |cs )*(nop|xchg ax,ax)',t)
def prof(p):
    m=[]; f='/dev/shm/wl-%d.data'%os.getpid(); base=None; H=collections.Counter()
    q=subprocess.Popen(['perf','record','-q','-k','CLOCK_MONOTONIC','-o',f,'-e','cpu/cycles,period=300007/u','taskset','-c','2',p,'--only',ROW],stdout=subprocess.PIPE,stderr=subprocess.DEVNULL,text=True)
    for l in q.stdout: m.append((time.clock_gettime(time.CLOCK_MONOTONIC),l.split()))
    q.wait()
    for l in subprocess.run(['perf','script','-i',f,'--show-mmap-events','-F','time,ip'],capture_output=True,text=True).stdout.splitlines():
        if 'PERF_RECORD_MMAP' in l:
            if os.path.basename(p) in l and 'x' in l.split()[-2]: x=l.split('[')[1].split('(')[0]; base=int(x,16)-int(l.split('@ ')[1].split()[0],16)
            continue
        w=l.split()
        if len(w)<2 or base is None: continue
        t=float(w[0][:-1])
        if (m[K-1][0] if K else 0)<=t<m[K][0]: H[int(w[1],16)-base]+=1
    os.remove(f); ns=float(m[K][1][3]); n=sum(H.values()); return {a:c*ns/n for a,c in H.items()},ns
F=[fs(A),fs(B)]; S=[collections.defaultdict(float),collections.defaultdict(float)]; NS=[[],[]]; info={}
def table(f):
    r={}; starts=[]
    for k,(at,ins) in f.items():
        L=loops((at,ins)); real=[a for a,t in ins if not nop(t)]
        pos={a:i for i,a in enumerate(real)}
        for a,t in ins:
            i=bisect.bisect_left(real,a); i=min(i,len(real)-1) if real else 0
            x=real[i] if real else a; c=[(s,h) for h,s in L if h<=x<h+s]; hs=min(c) if c else None
            key=(k,pos[real[bisect.bisect_left(real,hs[1])]] if hs else -1); r[a]=key
            if hs:
                n=0; j=[y for y,_ in ins].index(hs[1])
                while j-n-1>=0 and nop(ins[j-n-1][1]): n+=1
                info.setdefault(key,{})[id(f)]=(hs[1]%64,hs[0],hs[1]-ins[j-n][0])
    return r
R=[table(f) for f in F]
for t in range(T):
    for i,p in enumerate((A,B)):
        d,ns=prof(p); NS[i].append(ns)
        for a,v in d.items(): S[i][R[i].get(a,('?',-1))]+=v/T
print(ROW,'size',K,'ns',NS)
for key in sorted(set(S[0])|set(S[1]),key=lambda k:-abs(S[1][k]-S[0][k]))[:9]:
    x=[info.get(key,{}).get(id(f)) for f in F]
    print('  %-46s %8.4f -> %8.4f (%+.4f)'%('%s loop at instruction %d'%key if key[1]>=0 else key[0]+' outside of loops',S[0][key],S[1][key],S[1][key]-S[0][key]),'head %d, %d bytes, %d of nop -> head %d, %d bytes, %d of nop'%(*x[0],*x[1]) if x[0] and x[1] else '')
