# Two compilers make the compiler in turn, each into a fresh folder with a fresh cache: python3 makes.py <checkout> <out folder> <one|all> <order, such as ABABBA> A=<puckc> B=<puckc>
# A compiler given as puckc@checkout makes the sources of that checkout.
# one: on thread 2 alone with --cores 1, for landing 133 and later. all: on all threads. No PUCK_ variable is handed on, since puckc refuses one that it does not read. A digit in the order repeats nothing: each letter is one run.
# Times are of wait4 for the command and what it waited for, user and system apart. The peak is ru_maxrss, the largest resident size of one process, and the most
# that all processes of the command held together, looked at every 0.25 s from thread 0. It appends to <out folder>/makes-<way>.jsonl.
import collections,glob,hashlib,json,os,shutil,statistics as st,subprocess,sys,time
W,O,WAY,ORDER=sys.argv[1],os.path.abspath(sys.argv[2]),sys.argv[3],sys.argv[4]; P=dict(a.split('=') for a in sys.argv[5:]); AT={b:os.path.abspath(p.split('@')[1]) if '@' in p else W for b,p in P.items()}; P={b:os.path.abspath(p.split('@')[0]) for b,p in P.items()}; os.makedirs(O,exist_ok=True)
read=lambda p:open(p).read().strip()
F='/sys/devices/system/cpu/cpu%d/cpufreq/scaling_cur_freq'
ENV={k:v for k,v in os.environ.items() if not k.startswith('PUCK_') and k!='CORES'}
os.sched_setaffinity(0,{0})
def ticks():
    r={}
    for l in open('/proc/stat'):
        f=l.split()
        if f[0][:3]=='cpu' and f[0]!='cpu': x=[int(v) for v in f[1:9]]; r[int(f[0][3:])]=sum(x)-x[3]-x[4]
    return r
def held(pg):
    s=0;n=0
    for p in glob.glob('/proc/[0-9]*/stat'):
        try: t=read(p)
        except OSError: continue
        f=t[t.rindex(')')+2:].split()
        if int(f[2])==pg: s+=int(f[21])*4096; n+=1
    return s,n
def state(): return dict(governor=read('/sys/devices/system/cpu/cpu2/cpufreq/scaling_governor'),preference=read('/sys/devices/system/cpu/cpu2/cpufreq/energy_performance_preference'),mains=[read(p) for p in glob.glob('/sys/class/power_supply/*/online')],swap=[l.split()[3] for l in open('/proc/swaps').readlines()[1:]],load=read('/proc/loadavg'),free=[l for l in open('/proc/meminfo').read().split('\n') if 'MemAvail' in l],at=time.strftime('%F %T'))
print(state(),flush=True); print({b:hashlib.sha256(open(p,'rb').read()).hexdigest() for b,p in P.items()},flush=True); R=collections.defaultdict(list)
for i,b in enumerate(ORDER):
    d='%s/%s-%d-%s'%(O,WAY,i,b); shutil.rmtree(d,ignore_errors=True); os.makedirs(d); time.sleep(5)
    log=open(d+'.log','w'); busy=ticks(); clock=[]; most=0; many=0; a=time.time()
    q=subprocess.Popen(['taskset','-c','2' if WAY=='one' else '0-7',P[b],'seed','--make',d,'--cache-at',d+'/cache',*(['--cores','1'] if WAY=='one' and os.environ.get('CORES')!='0' else [])],cwd=AT[b],env=ENV,stdout=log,stderr=subprocess.STDOUT,start_new_session=True)
    while True:
        p,s,u=os.wait4(q.pid,os.WNOHANG)
        if p: break
        h,n=held(q.pid); most=max(most,h); many=max(many,n); clock.append(int(read(F%2))/1e6); time.sleep(0.25)
    w=time.time()-a; e=ticks()
    made={f:hashlib.sha256(open(d+'/'+f,'rb').read()).hexdigest()[:12] for f in sorted(os.listdir(d)) if os.path.isfile(d+'/'+f)}
    r=dict(by=b,run=i,way=WAY,code=os.waitstatus_to_exitcode(s),wall=w,user=u.ru_utime,system=u.ru_stime,processor=u.ru_utime+u.ru_stime,rss=u.ru_maxrss/1024,together=most/2**20,processes=many,minor=u.ru_minflt,major=u.ru_majflt,clock=st.median(clock),sibling=(e[3]-busy[3])/100/w,machine=sum(e[c]-busy[c] for c in e)/100/w,made=made)
    R[b].append(r); print(json.dumps(r),flush=True); open(O+'/makes-%s.jsonl'%WAY,'a').write(json.dumps(r)+'\n')
    if r['code'] or not made: print('FAULT, code',r['code'],'made',made); print(open(d+'.log').read()[-1500:]); sys.exit(1)
    shutil.rmtree(d+'/cache',ignore_errors=True)
for k in ('wall','processor','user','system','rss','together'):
    print(k,'  '.join('%s %.2f [%.2f-%.2f]'%(b,st.median(x[k] for x in v),min(x[k] for x in v),max(x[k] for x in v)) for b,v in sorted(R.items())),'x%.3f'%(st.median(x[k] for x in R['B'])/st.median(x[k] for x in R['A'])) if 'A' in R and 'B' in R else '')
print('made alike',len({json.dumps(x['made']) for v in R.values() for x in v})==1); print(state())
