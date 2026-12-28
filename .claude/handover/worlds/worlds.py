# The 18 worlds by the old compiler and by others in turn, on thread 2 of the Deck: python3 worlds.py <out folder> <turns> <name=puckc>...
# Run it at the root of the main checkout. It wants the detached worktree .worktrees/cmp-ae5c (ae5c37cc75), whose
# bootstrap/seed/puckc-tools is the old compiler and whose worlds both compile. It writes rows.json into the out folder.
import glob,json,math,os,re,statistics as st,subprocess,sys,time
W=os.path.abspath('.worktrees/cmp-ae5c'); C=os.path.abspath(sys.argv[1])+'/'; T=int(sys.argv[2])
P={'old':W+'/bootstrap/seed/puckc-tools'}|{a.split('=')[0]:os.path.abspath(a.split('=')[1]) for a in sys.argv[3:]}
CORE,SIBLING=2,3
FIRST=['wilds','undermoon','ambertide','court','moonbreaker'] # the five worst of Zen 4
os.makedirs(C,exist_ok=True)
def busy():
    r={}
    for l in open('/proc/stat'):
        m=re.match(r'cpu(\d+) (.*)',l)
        if m: f=[int(x) for x in m[2].split()]; r[int(m[1])]=sum(f[:8])-f[3]-f[4]
    return r
def read(p): return open(p).read().strip()
def state():
    d='/sys/devices/system/cpu/cpu%d/cpufreq/'%CORE
    return dict(governor=read(d+'scaling_governor'),preference=read(d+'energy_performance_preference'),mains=[read(p) for p in glob.glob('/sys/class/power_supply/*/online')],swap=[l.split()[3] for l in open('/proc/swaps').readlines()[1:]],load=read('/proc/loadavg'),at=time.strftime('%F %T'))
def run(w,by,n):
    b=busy(); a=time.time()
    q=subprocess.run(['perf','stat','-x,','-e','cycles:u,instructions:u,task-clock','-o',C+'stat.txt','taskset','-c',str(CORE),P[by],'run','worlds/'+w,'--fresh','--ticks',str(n),'--seed','7','--out',C+by],capture_output=True,text=True,cwd=W,env=dict(os.environ,PUCK_CORES='1'))
    a=time.time()-a; e=busy(); o=q.stdout+q.stderr; s={}
    for x in open(C+'stat.txt'):
        f=x.split(',')
        if len(f)>3: s[f[2].split(':')[0]]=float(f[0])
    own=sum(int(t)*int(ns) for t,ns in re.findall(r': (\d+) ticks took (\d+) ns each',o)); m=re.search(r'(\d+) instants took (\d+) ns each',o)
    if q.returncode or not m: print('FAULT',w,by,q.returncode,o[-1500:],flush=True); sys.exit(1)
    k,ns=map(int,m.groups())
    return dict(own=own/k,node=ns-own/k,instant=ns,wall=a,cyc=s['cycles'],ins=s['instructions'],ghz=s['cycles']/s['task-clock']/1e6,sib=(e[SIBLING]-b[SIBLING])/100/a,rest=sum(e[c]-b[c] for c in e if c not in(CORE,SIBLING))/100/a,hold=sorted(re.findall(r'^(\S+) tick (\d+).*holds (\w+)',o,re.M)),k=k)
def med(d,b,k): return st.median(x[k] for x in d[b])
def net(d,b,k): return (med(d,b,k)-med(d,b+'0',k))/d[b][0]['k'] # user cycles or instructions for an instant, without the start
R={'before':state()}; print(R['before'],flush=True)
names=os.environ['WORLDS'].split() if 'WORLDS' in os.environ else sorted(os.listdir(W+'/worlds')) # WORLDS='moon cells' runs these alone
for w in [x for x in FIRST if x in names]+[x for x in names if x not in FIRST]:
    e=run(w,'old',1200); n=min(723600,max(1200,int(0.6e9/e['instant']/1200)*1200)); [run(w,b,n) for b in P]
    d={'n':n}|{b:[] for b in P}
    for b in P: d[b+'0']=[run(w,b,60) for _ in range(3)]
    for t in range(T):
        for b in P: d[b].append(run(w,b,n))
    R[w]=d; json.dump(R,open(C+'rows.json','w'))
    h=d['old'][0]['hold']; same=bool(h) and all(x['hold']==h for b in P for x in d[b])
    print(w,n,'agree' if same else 'DIFFER',flush=True)
    for b in P:
        if b=='old': continue
        def part(k):
            z=[y[k]/x[k] for x,y in zip(d['old'],d[b])][1:] # the first turn is slow while the clock rises
            return f"{k} {med(d,'old',k):.5g} {med(d,b,k):.5g} x{med(d,b,k)/med(d,'old',k):.3f} [{min(z):.3f}-{max(z):.3f}] |"
        print('  ',b,*(part(k) for k in('instant','own','node')),'cycles x%.3f instructions x%.3f'%(net(d,b,'cyc')/net(d,'old','cyc'),net(d,b,'ins')/net(d,'old','ins')),'GHz %.2f %.2f sib %.3f rest %.2f'%(med(d,'old','ghz'),med(d,b,'ghz'),max(x['sib'] for x in d[b]),max(x['rest'] for x in d[b])),flush=True)
R['after']=state(); print(R['after']); json.dump(R,open(C+'rows.json','w'))
G=lambda f:math.exp(st.mean(math.log(f(R[w])) for w in names))
for b in P:
    if b!='old': print('geometric mean',b,*(f"{k} {G(lambda d:med(d,b,k)/med(d,'old',k)):.3f}" for k in('instant','own','node')),*(f"{k} {G(lambda d:net(d,b,k)/net(d,'old',k)):.3f}" for k in('cyc','ins')))
