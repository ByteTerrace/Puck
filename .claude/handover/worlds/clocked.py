# Worlds by several compilers in turn, on the clock and flat out, on all cores and on one: python3 clocked.py <sources> <out folder> <turns> <seconds> <world=ticks>... -- <name=puckc>...
# On the clock a world runs --headless with no --ticks, as when somebody plays, and is interrupted after so many seconds. Its
# NOT_ALONE='A C' leaves these out on one core, where only the host differs and nobody helps. The
# time is that of the two calls of Host.each for each instant, one that seals the inputs and one that runs the ticks of all
# worlds, by breakpoints of perf, and flat out what the run says of its instants. The
# state is then held against that of the first compiler flat out for as many ticks. Thread 2 has the runs on one core.
import glob,json,os,re,signal,statistics as st,subprocess,sys,time
cut=sys.argv.index('--'); C=os.path.abspath(sys.argv[2])+'/'; T=int(sys.argv[3]); SECONDS=float(sys.argv[4])
TICKS={a.split('=')[0]:int(a.split('=')[1]) for a in sys.argv[5:cut]}; P={a.split('=')[0]:os.path.abspath(a.split('=')[1]) for a in sys.argv[cut+1:]}
AT={b:os.path.abspath(sys.argv[1] if '@' not in p else p.split('@')[1]) for b,p in P.items()}; P={b:p.split('@')[0] for b,p in P.items()} # <name=puckc@checkout> takes the host and the worlds from there
os.makedirs(C,exist_ok=True)
read=lambda p:open(p).read().strip()
def state():
    g=lambda n:sorted({read(p) for p in glob.glob('/sys/devices/system/cpu/cpufreq/policy*/'+n)})
    return dict(governor=g('scaling_governor'),preference=g('energy_performance_preference'),mains=[read(p) for p in glob.glob('/sys/class/power_supply/*/online')],load=read('/proc/loadavg'),at=time.strftime('%F %T'))
BASE=0x555555554000 # where setarch -R loads the host
ENDS={}
def ends(w,by): # Host.each
    if (by,w) in ENDS: return ENDS[by,w]
    b=[os.path.join(r,'puck') for r,_,f in os.walk(C+by+'/'+w) if 'puck' in f and '/run/' in r+'/'][0]; a=None
    for l in subprocess.run(['nm',b],capture_output=True,text=True).stdout.splitlines():
        f=l.split()
        if f[-1]=='Host.each': a=int(f[0],16)
    o=[]
    for x in subprocess.run(['objdump','-d','--no-show-raw-insn','--start-address=%d'%a,'--stop-address=%d'%(a+0x500),b],capture_output=True,text=True).stdout.splitlines():
        if '>:' in x and 'Host.each' not in x: break
        m=re.match(r' *([0-9a-f]+):\s+ret',x)
        if m: o.append(int(m[1],16))
    assert 0<len(o)<=3,(by,w,o); ENDS[by,w]=(a,o); return a,o
def took(a,o): # nanoseconds of each instant
    s=subprocess.run(['perf','script','-i',C+'perf.data','-F','comm,time,ip','--ns'],capture_output=True,text=True).stdout; r=[]; u=None
    for x in s.splitlines():
        m=re.match(r'\s*(.+?)\s+(\d+)\.(\d+):\s+([0-9a-f]+)',x)
        if not m or m[1]!='ticks': continue
        at=int(m[2])*10**9+int(m[3]); ip=int(m[4],16)-BASE
        if ip==a: u=at
        elif ip in o and u is not None: r.append(at-u); u=None
    return [x+y for x,y in zip(r[::2],r[1::2])]
def run(w,by,way,cores,ticks=None):
    pin=['taskset','-c','2'] if cores=='one' else []; e={k:v for k,v in os.environ.items() if k!='PUCK_CORES'}
    if cores=='one': e['PUCK_CORES']='1'
    words=['--ticks',str(ticks or TICKS[w])] if way=='flat' else ['--headless','--no-gamepads']
    if way=='clock':
        a,o1=ends(w,by); pin=['perf','record','-q','-c','1',*sum([['-e','mem:%#x:x:u'%(BASE+x)] for x in (a,*o1)],[]),'-o',C+'perf.data','setarch','-R',*pin]
    log=open(C+'log.txt','w+'); q=subprocess.Popen([*pin,P[by],'run','worlds/'+w,'--fresh','--seed','7',*words,'--out',C+by+'/'+w],stdout=log,stderr=subprocess.STDOUT,cwd=AT[by],env=e); seen=[]; end=None
    while q.poll() is None:
        f=[int(read(p)) for p in glob.glob('/sys/devices/system/cpu/cpu[0-7]/cpufreq/scaling_cur_freq')] if cores=='all' else [int(read('/sys/devices/system/cpu/cpu2/cpufreq/scaling_cur_freq'))]
        seen.append(max(f)/1e6); time.sleep(0.1)
        if way=='clock':
            if end is None:
                if 'runs code for ISA' in open(C+'log.txt').read(): end=time.time()+SECONDS
            elif time.time()>end:
                me=q.pid # below perf, which takes no signal here
                while os.path.basename(os.readlink('/proc/%d/exe'%me)).startswith('perf'): me=int(subprocess.run(['pgrep','-P',str(me)],capture_output=True,text=True).stdout.split()[0])
                os.kill(me,signal.SIGINT); end=time.time()+1e6
    log.seek(0); o=log.read(); h=sorted(re.findall(r'^(\S+) tick (\d+), state \w+, holds (\w+)',o,re.M))
    m=re.search(r'(\d+) instants took (\d+) ns each',o); each=took(a,o1) if way=='clock' else []
    if (not m and way=='flat') or (way=='clock' and (len(each)<60 or not h)): print('FAULT',w,by,way,cores,q.returncode,o[-1500:],flush=True); sys.exit(1)
    return dict(n=max(int(x[1]) for x in h),each=each,instant=int(m[2]) if m else 0,hold=h,seen=st.median(seen),loops=re.findall(r'^.*(?:long|short) loops.*$',o,re.M))
if __name__=='__main__':
    R={'before':state()}; print(R['before'],flush=True); first=next(iter(P))
    for w in TICKS:
        d={}; [run(w,b,'flat','all',60) for b in P]
        for t in range(T):
            for way,cores in (('clock','all'),('clock','one'),('flat','all'),('flat','one')):
                for b in [x for x in P if cores=='all' or x not in os.environ.get('NOT_ALONE','').split()]: time.sleep(2); d.setdefault(way+' '+cores,{}).setdefault(b,[]).append(run(w,b,way,cores))
        R[w]=d; ref={}
        bad=[]; short=0
        for k in d:
            for b in d[k]:
                for x in d[k][b]:
                    if x['n'] not in ref: ref[x['n']]=run(w,first,'flat','all',x['n'])
                    known={y[:2] for y in ref[x['n']]['hold']}; mine=[y for y in x['hold'] if y[:2] in known]
                    if not mine or not set(mine)<=set(ref[x['n']]['hold']): bad.append((k,b,x['n']))
                    if len(mine)<len(x['hold']): short+=1
        print(w,'states agree' if not bad else 'STATES DIFFER %s'%bad,'(in %d runs a world stood at another tick than the one it is held against)'%short if short else '',flush=True)
        for k in d: # on the clock the mean over the ticks that all runs have, without the first 30
            if k.startswith('clock'):
                n=min(len(x['each']) for b in d[k] for x in d[k][b])
                for b in d[k]:
                    for x in d[k][b]: x['instant']=st.mean(x['each'][30:n]); x['middle']=st.median(x['each'][30:n]); x['each']=len(x['each'])
            for b in d[k]:
                v=[x['instant']/1e3 for x in d[k][b]]; s=d[k][b]; print('  %-9s %s: %.1f [%.1f-%.1f] us, %d ticks, %.2f GHz'%(k,b,st.median(v),min(v),max(v),s[0]['n'],st.median(x['seen'] for x in s)),'' if b==first else 'to %s %.3f %s'%(first,st.median(v)/st.median(x['instant']/1e3 for x in d[k][first]),['%.3f'%(y/(x['instant']/1e3)) for x,y in zip(d[k][first],v)]),(s[0]['loops'][0][:60]+' ... '+s[0]['loops'][0].split('. ')[-1]) if s[0]['loops'] else '',flush=True)
        json.dump(R,open(C+'clocked.json','w'))
    R['after']=state(); json.dump(R,open(C+'clocked.json','w')); print(R['after'])
