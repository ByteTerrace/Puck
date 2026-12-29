# Three whole runs of several programs of the suite in turn, or as many as RUNS says, on thread 2 of the Deck: python3 rivals_puck.py <out folder> <name=command>...
# Run it at the root of the checkout of tests/rivals. It writes <name>-1.txt and so on and runs-<names>.json into the out folder.
import glob,json,os,statistics as st,subprocess,sys,time
C=os.path.abspath(sys.argv[1])+'/'; os.makedirs(C,exist_ok=True); CORE,SIBLING,RUNS=2,3,int(os.environ.get('RUNS','3'))
P={a.split('=',1)[0]:a.split('=',1)[1].split() for a in sys.argv[2:]}; NAME='-'.join(P)
read=lambda p:open(p).read().strip()
F='/sys/devices/system/cpu/cpu%d/cpufreq/'%CORE
def state(): return dict(governor=read(F+'scaling_governor'),preference=read(F+'energy_performance_preference'),mains=[read(p) for p in glob.glob('/sys/class/power_supply/*/online')],swap=[l.split()[3] for l in open('/proc/swaps').readlines()[1:]],load=read('/proc/loadavg'),at=time.strftime('%F %T'))
def busy():
    r={}
    for l in open('/proc/stat'):
        f=l.split()
        if f[0][:3]=='cpu' and f[0]!='cpu': x=[int(v) for v in f[1:9]]; r[int(f[0][3:])]=sum(x)-x[3]-x[4]
    return r
R=[state()]; print(R[0],flush=True)
for t in range(1,RUNS+1):
    for by,cmd in P.items():
        time.sleep(5); b=busy(); a=time.time(); clock=[]
        with open(C+f'{by}-{t}.txt','w') as o,open(C+f'{by}-{t}.err','w') as e:
            q=subprocess.Popen(['taskset','-c',str(CORE),*cmd],stdout=o,stderr=e)
            while q.poll() is None: clock.append(int(read(F+'scaling_cur_freq'))/1e6); time.sleep(0.5)
        a=time.time()-a; e=busy(); clock.sort()
        d=dict(by=by,run=t,code=q.returncode,seconds=a,rows=len(open(C+f'{by}-{t}.txt').readlines()),clock=[clock[len(clock)//20],st.median(clock),clock[-1]],sibling=(e[SIBLING]-b[SIBLING])/100/a,rest=sum(e[c]-b[c] for c in e if c not in(CORE,SIBLING))/100/a)
        R.append(d); print(d,flush=True)
R.append(state()); print(R[-1]); json.dump(R,open(C+f'runs-{NAME}.json','w'),indent=1)
