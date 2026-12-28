
import os,subprocess,json,shutil,hashlib,sys
M='/home/deck/Source/Puck/'; T=M+'.worktrees/l116'; H=M+'.worktrees/mhalf'; SEED=T+'/bootstrap/seed/puckc'; C=M+'out/bench/mem3/'; os.makedirs(C,exist_ok=True)
ENV={k:v for k,v in os.environ.items() if not k.startswith('PUCK_')}
L='6cc95488ea 76bc7e3db2 8d0385c1bb 1bdd27b3e2 02871ca479 66901728e0 2446109300 866638fb43 9edcd0ff1e d913c99695 b197d7a3d6 ba696449fe a46e629ef0 beadffa2f0 f6f8e2ebb8 64a5e28569 a70051d2d3 92cb48f15a c84b1312a8'.split()
P={'44d59a6994':T+'/out/A/puckc','634f75350a':M+'.worktrees/m634f/out/B/puckc','f3891679da':M+'.worktrees/mem/out/B/puckc','60f4fe2727':M+'.worktrees/m60f4/out/B/puckc'}
def run(p,pre):
    shutil.rmtree(T+'/out/fresh',ignore_errors=True)
    q=subprocess.run(['taskset','-c','4']+pre+[p,'seed','--make','out/fresh'],cwd=T,env=dict(ENV,PUCK_CORES='1'),stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
    h=hashlib.sha256(open(T+'/out/fresh/puckc','rb').read()).hexdigest()[:12]; assert q.returncode==0 and h=='b34fc146f54e',(p,q.returncode,h); shutil.rmtree(T+'/out/fresh')
R={}
def stat(c):
    run(P[c],['perf','stat','-x,','-o',C+'stat','-e','instructions:u,cycles:u,branch-misses:u,cache-misses:u,task-clock'])
    v=[x.split(',') for x in open(C+'stat')]; r={x[2]:float(x[0]) for x in v if len(x)>3 and x[0][:1].isdigit()}; R.setdefault(c,[]).append(r); json.dump(R,open(C+'half.json','w'),indent=1)
    b=R['44d59a6994'][0]; print(c,' '.join('%s %.5g x%.4f'%(k,r[k],r[k]/b[k]) for k in r),flush=True)
subprocess.run(['git','worktree','add','--detach',H,L[0]],cwd=M,capture_output=True)
for c in L:
    if os.path.exists(H+'/out/H-'+c+'/puckc'): P[c]=H+'/out/H-'+c+'/puckc'; continue
    subprocess.run(['git','checkout','-q','--detach',c],cwd=H,check=True); o='out/H-'+c
    q=subprocess.run([SEED,'seed','--make',o],cwd=H,env=ENV,capture_output=True,text=True)
    if q.returncode: print('NOT BUILT',c,[l for l in (q.stdout+q.stderr).splitlines() if 'error' in l][:4],flush=True); continue
    P[c]=H+'/'+o+'/puckc'
print('built',sum(c in P for c in L),flush=True)
for c in ['44d59a6994','634f75350a','44d59a6994']+[c for c in L if c in P]+['f3891679da','60f4fe2727','634f75350a','44d59a6994']: stat(c)
print('half done')
