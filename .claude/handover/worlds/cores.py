# Two worlds by the old compiler and by others in turn, on all cores and pinned to thread 2: python3 cores.py <out folder> <turns> <name=puckc>...
# WORLDS='cells=36000 court=36000' runs these with so many ticks instead, OLD=0 leaves the old compiler out, and FROM=<checkout> takes the worlds of another one.
# A compiler given as puckc@checkout takes the worlds of that checkout; end states are compared within one checkout.
# Run it at the root of the main checkout. It wants the detached worktree .worktrees/cmp-ae5c (ae5c37cc75), whose
# bootstrap/seed/puckc-tools is the old compiler and whose worlds both compile. It writes cores.json into the out folder.
import glob,json,os,re,statistics as st,subprocess,sys,time
W=os.path.abspath(os.environ.get('FROM','.worktrees/cmp-ae5c')); C=os.path.abspath(sys.argv[1])+'/'; T=int(sys.argv[2])
P=({} if os.environ.get('OLD')=='0' else {'old':W+'/bootstrap/seed/puckc-tools'})|{a.split('=')[0]:os.path.abspath(a.split('=')[1]) for a in sys.argv[3:]}; FROM={b:os.path.abspath(p.split('@')[1]) if '@' in p else W for b,p in P.items()}; P={b:p.split('@')[0] for b,p in P.items()}; CORE=2; HZ=os.sysconf('SC_CLK_TCK'); STEP=0.2 # seconds between two looks
TICKS={'wilds':36000,'ambertide':18000}
if 'WORLDS' in os.environ: TICKS={a.split('=')[0]:int(a.split('=')[1]) for a in os.environ['WORLDS'].split()}
WAYS=os.environ.get('WAYS','unpinned pinned').split() # WAYS=pinned runs on thread 2 alone
WARM=int(os.environ.get('WARM','5')) # Seconds of work before each run. A core that rested takes about a second to its clock, which reads as 5 to 12 % (first.py). 0 rests 3 s instead.
os.makedirs(C,exist_ok=True)
def read(p): return open(p).read().strip()
def state():
    g=lambda n:sorted({read(p) for p in glob.glob('/sys/devices/system/cpu/cpufreq/policy*/'+n)})
    return dict(governor=g('scaling_governor'),preference=g('energy_performance_preference'),mains=[read(p) for p in glob.glob('/sys/class/power_supply/*/online')],swap=[l.split()[3] for l in open('/proc/swaps').readlines()[1:]],load=read('/proc/loadavg'),at=time.strftime('%F %T'))
def busy():
    f=[int(x) for x in open('/proc/stat').readline().split()[1:9]]; return sum(f)-f[3]-f[4]
def below(root): # the processes under root, itself among them
    up={}
    for p in glob.glob('/proc/[0-9]*/stat'):
        try: s=read(p)
        except OSError: continue
        up[int(p.split('/')[2])]=int(s[s.rindex(')')+2:].split()[1])
    r={root}
    while True:
        m={p for p,q in up.items() if q in r}-r
        if not m: return r
        r|=m
def look(root,seen):
    for p in below(root):
        for t in glob.glob('/proc/%d/task/*/stat'%p):
            try: s=read(t)
            except OSError: continue
            name=s[s.index('(')+1:s.rindex(')')]; f=s[s.rindex(')')+2:].split()
            seen.setdefault((name,p,int(t.split('/')[4])),[]).append((time.time(),int(f[11])+int(f[12]),int(f[36])))
def run(w,by,way):
    e={k:v for k,v in os.environ.items() if not k.startswith('PUCK_')}; pin=[]; one=[]
    if way=='pinned': pin=['taskset','-c',str(CORE)]; one=['--cores','1']
    b=busy(); a=time.time(); seen={}; clock=[]
    log=open(C+'log.txt','w+')
    q=subprocess.Popen(['perf','stat','-x,','-e','cycles:u,task-clock','-o',C+'stat.txt',*pin,P[by],'run','worlds/'+w,'--fresh','--ticks',str(TICKS[w]),'--seed','7','--out',C+by+'-'+way,*one],stdout=log,stderr=subprocess.STDOUT,cwd=FROM[by],env=e)
    while q.poll() is None:
        look(q.pid,seen); f=sorted(int(read(p)) for p in glob.glob('/sys/devices/system/cpu/cpu[0-7]/cpufreq/scaling_cur_freq')) if way=='unpinned' else [int(read('/sys/devices/system/cpu/cpu%d/cpufreq/scaling_cur_freq'%CORE))]
        clock.append((time.time(),f[-1]/1e6)); time.sleep(STEP)
    a=time.time()-a; b=busy()-b; log.seek(0); o=log.read(); s={}
    for x in open(C+'stat.txt'):
        f=x.split(',')
        if len(f)>3: s[f[2].split(':')[0]]=float(f[0])
    m=re.search(r'(\d+) instants took (\d+) ns each',o)
    if q.returncode or not m: print('FAULT',w,by,way,q.returncode,o[:1500],flush=True); sys.exit(1)
    k,ns=map(int,m.groups()); own=sum(int(t)*int(n) for t,n in re.findall(r': (\d+) ticks took (\d+) ns each',o))/k
    # The ticks run in the process named ticks: how much of a core each of its threads used, and which threads of the machine it was seen on
    threads=[]
    for (name,p,t),v in seen.items():
        if name=='ticks' and len(v)>1 and v[-1][0]>v[0][0]: threads.append(dict(main=p==t,share=(v[-1][1]-v[0][1])/HZ/(v[-1][0]-v[0][0]),on=sorted({x[2] for x in v if x[1]>v[0][1]})))
    at=[v[0][0] for (name,p,t),v in seen.items() if name=='ticks' and p==t]; last=[v[-1][0] for (name,p,t),v in seen.items() if name=='ticks' and p==t]
    in_ticks=[c for t,c in clock if at and at[0]+1<t<last[0]]
    loops=re.findall(r'^.*long loops.*$',o,re.M)
    return dict(instant=ns,own=own,k=k,wall=a,ghz=s['cycles']/s['task-clock']/1e6,seen_ghz=st.median(in_ticks) if in_ticks else None,used=s['task-clock']/1000/a,machine=b/HZ/a,threads=sorted(threads,key=lambda x:-x['share']),loops=loops,hold=sorted(re.findall(r'^(\S+) tick (\d+).*holds (\w+)',o,re.M)),names=sorted({n for n,_,_ in seen}))
R={'before':state()}; print(R['before'],flush=True)
for w in TICKS:
    d={'n':TICKS[w]}
    for t in range(T):
        for way in WAYS:
            for by in P:
                if WARM: subprocess.run(['taskset','-c',str(CORE) if way=='pinned' else '0-7','timeout',str(WARM),'sh','-c','while :; do :; done'])
                else: time.sleep(3)
                d.setdefault(by+'-'+way,[]).append(run(w,by,way)); R[w]=d; json.dump(R,open(C+'cores.json','w'))
    for f in dict.fromkeys(FROM.values()):
        z=[x['hold'] for b in P if FROM[b]==f for way in WAYS for x in d[b+'-'+way]]; print(w,TICKS[w],os.path.basename(f),'agree' if z[0] and all(x==z[0] for x in z) else 'DIFFER',z[0])
    for k in d:
        if k=='n': continue
        v=d[k]; f=lambda n:[x[n] for x in v]
        print(' ',k,'instant',f('instant'),'own',[round(x) for x in f('own')],'ghz',['%.2f'%x for x in f('ghz')],'seen',['%.2f'%(x or 0) for x in f('seen_ghz')],'cores used %.2f'%st.median(f('used')),'machine %.2f'%st.median(f('machine')),'\n    threads',[(round(x['share'],2),x['on']) for x in v[0]['threads'] if x['share']>0.02],v[0]['names'],'\n    loops',v[0]['loops'] or 'no line',flush=True)
    names=list(P)
    for way in WAYS:
        for i,one in enumerate(names):
            for two in names[i+1:]:
                z=[b['instant']/a['instant'] for a,b in zip(d[one+'-'+way],d[two+'-'+way])]
                print('  %s to %s, %s x%.3f'%(two,one,way,st.median(x['instant'] for x in d[two+'-'+way])/st.median(x['instant'] for x in d[one+'-'+way])),['%.3f'%x for x in z],flush=True)
R['after']=state(); json.dump(R,open(C+'cores.json','w')); print(R['after'])
