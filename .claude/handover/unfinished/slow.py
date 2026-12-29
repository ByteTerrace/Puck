# Every tick of worlds by itself: python3 slow.py <checkout> <puckc> <out folder> <turns> <idle ticks> <one|all> [world...]
# Each world plays idle for so many ticks with seed 7, and each of its .replay files, flat out, and so many turns of each. Two calls of Host.each make an instant
# (one seals the inputs, one runs the ticks), timed by breakpoints of perf, which cost some 1 to 2 us an instant. The least of the turns at each instant is what
# CLOCK=<seconds> plays idle on the clock instead, as somebody plays (--headless, no --ticks), and interrupts it after so many seconds: a core then rests between ticks.
# Flat out the core works 6 s before each run, so that its clock is up. The least is what
# the program itself takes: what the system adds comes at other places in each turn. one: on thread 2 with --cores 1. Writes slow-<way>.json.
import glob,json,os,re,signal,statistics as st,subprocess,sys,time
W,PC,C,T,N,WAY=os.path.abspath(sys.argv[1]),os.path.abspath(sys.argv[2]),os.path.abspath(sys.argv[3])+'/',int(sys.argv[4]),int(sys.argv[5]),sys.argv[6]
names=sys.argv[7:] or sorted(os.listdir(W+'/worlds')); BASE=0x555555554000; os.makedirs(C,exist_ok=True); os.sched_setaffinity(0,{0} if WAY=='one' else set(range(8)))
SECONDS=float(os.environ.get('CLOCK','0')); HZ=os.sysconf('SC_CLK_TCK'); ENV={k:v for k,v in os.environ.items() if not k.startswith('PUCK_')}
def ends(out):
    b=[os.path.join(r,'puck') for r,_,f in os.walk(out) if 'puck' in f][0]; a=None
    for l in subprocess.run(['nm',b],capture_output=True,text=True).stdout.splitlines():
        f=l.split()
        if f[-1]=='Host.each': a=int(f[0],16)
    o=[]
    for x in subprocess.run(['objdump','-d','--no-show-raw-insn','--start-address=%d'%a,'--stop-address=%d'%(a+0x500),b],capture_output=True,text=True).stdout.splitlines():
        if '>:' in x and 'Host.each' not in x: break
        m=re.match(r' *([0-9a-f]+):\s+ret',x)
        if m: o.append(int(m[1],16))
    assert 0<len(o)<=3,(out,o); return a,o
def play(w,how,out,at):
    pin=['taskset','-c','2'] if WAY=='one' else []; one=['--cores','1'] if WAY=='one' else []
    ticking=bool(SECONDS and at and how=='idle'); words=['--headless','--no-gamepads'] if ticking else ['--ticks',str(N)] if how=='idle' else ['--replay',how]
    if at and not ticking: subprocess.run(['taskset','-c','2' if WAY=='one' else '0-7','timeout','6','sh','-c','while :; do :; done'])
    end=None
    rec=['perf','record','-q','-c','1',*sum([['-e','mem:%#x:x:u'%(BASE+x)] for x in (at[0],*at[1])],[]),'-o',C+'perf.data'] if at else []
    log=open(C+'log.txt','w+'); q=subprocess.Popen([*rec,'setarch','-R',*pin,PC,'run','worlds/'+w,'--fresh','--seed','7',*words,'--out',out,*one],stdout=log,stderr=subprocess.STDOUT,cwd=W,env=ENV)
    peak=0; cpu={}; clock=[]
    while q.poll() is None:
        if ticking:
            if end is None:
                if 'runs code for ISA' in open(C+'log.txt').read(): end=time.time()+SECONDS
            elif time.time()>end:
                me=q.pid
                while os.path.basename(os.readlink('/proc/%d/exe'%me)).startswith('perf'): me=int(subprocess.run(['pgrep','-P',str(me)],capture_output=True,text=True).stdout.split()[0])
                os.kill(me,signal.SIGINT); end=time.time()+1e6
        for p in glob.glob('/proc/[0-9]*/comm'):
            try:
                if open(p).read().strip()!='puck': continue
                d=os.path.dirname(p); peak=max(peak,int(re.search(r'VmHWM:\s+(\d+)',open(d+'/status').read())[1]))
                for t in glob.glob(d+'/task/*/stat'):
                    s=open(t).read(); n=s[s.index('(')+1:s.rindex(')')]; f=s[s.rindex(')')+2:].split(); cpu.setdefault(n+t.split('/')[4],[]).append((time.time(),int(f[11])+int(f[12])))
            except (OSError,TypeError): continue
        clock.append(int(open('/sys/devices/system/cpu/cpu2/cpufreq/scaling_cur_freq').read())/1e6); time.sleep(0.1)
    log.seek(0); o=log.read()
    if q.returncode: return dict(fault=q.returncode,said=o[-1500:])
    r=dict(said=o,peak=peak/1024,clock=st.median(clock),hold=sorted(re.findall(r'^(\S+) tick (\d+), state \w+, holds (\w+)',o,re.M)))
    tk=[v for k,v in cpu.items() if k.startswith('ticks') and len(v)>3]
    if tk:
        a,b=tk[0][0][0],tk[0][-1][0]; r['cores']=sum((v[-1][1]-v[0][1])/HZ for v in cpu.values() if len(v)>1)/max(b-a,1e-9)
    if at:
        s=subprocess.run(['perf','script','-i',C+'perf.data','-F','comm,time,ip','--ns'],capture_output=True,text=True).stdout; z=[]; u=None
        for x in s.splitlines():
            m=re.match(r'\s*(.+?)\s+(\d+)\.(\d+):\s+([0-9a-f]+)',x)
            if not m or m[1]!='ticks': continue
            now=int(m[2])*10**9+int(m[3]); ip=int(m[4],16)-BASE
            if ip==at[0]: u=now
            elif ip in at[1] and u is not None: z.append(now-u); u=None
        r['each']=[x+y for x,y in zip(z[::2],z[1::2])]
    return r
R={'at':time.strftime('%F %T'),'puckc':PC,'way':WAY}
for w in names:
    out=C+'run-'+WAY+'/'+w
    warm=play(w,'idle',out,None)
    if 'fault' in warm: print(w,'FAULT',warm,flush=True); continue
    at=ends(out)
    for how in ['idle']+[] if SECONDS else ['idle']+sorted(os.path.relpath(p,W) for p in glob.glob(W+'/worlds/'+w+'/*.replay')):
        v=[play(w,how,out,at) for _ in range(T)]; key=w+' '+os.path.basename(how)
        if any('fault' in x for x in v): print(key,'FAULT',[x.get('said','')[-600:] for x in v if 'fault' in x][0],flush=True); continue
        n=min(len(x['each']) for x in v); low=[min(x['each'][i] for x in v) for i in range(n)]
        if not n: print(key,'NO INSTANT',v[0]['said'][-400:],flush=True); continue
        s=sorted(low); order=sorted(range(n),key=lambda i:-low[i]); q=lambda f:s[min(n-1,int(n*f))]/1e3
        R[key]=dict(n=n,low=low,middles=[st.median(x['each']) for x in v],worsts=[max(x['each']) for x in v],peak=[x['peak'] for x in v],cores=[x.get('cores') for x in v],clock=[x['clock'] for x in v],hold=[x['hold'] for x in v],said=v[0]['said'])
        print('%-28s n %6d  us: middle %8.1f [%.1f-%.1f]  99%% %8.1f  99.9%% %8.1f  most %8.1f  raw most %s'%(key,n,q(.5),min(x/1e3 for x in R[key]['middles']),max(x/1e3 for x in R[key]['middles']),q(.99),q(.999),s[-1]/1e3,[round(x/1e3) for x in R[key]['worsts']]),' cores',['%.2f'%(x or 0) for x in R[key]['cores']],'MiB %.0f'%max(R[key]['peak']),'GHz %.2f'%st.median(R[key]['clock']),'states agree' if all(x==v[0]['hold'] for x in R[key]['hold']) else 'STATES DIFFER','\n      slowest at',[(i,round(low[i]/1e3,1)) for i in order[:8]],flush=True)
        json.dump(R,open(C+'slow-%s%s.json'%(WAY,'-clock' if SECONDS else ''),'w'))
