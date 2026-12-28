import sys,os,re,subprocess,json,statistics as st
W='/home/deck/Source/Puck/.worktrees/'; C='/home/deck/Source/Puck/out/bench/back117/'; os.makedirs(C,exist_ok=True)
ISA=['--isa','baseline'] if sys.argv[1]=='base' else []
def run(v,w,tree,one,n):
    env={k:x for k,x in os.environ.items() if not k.startswith('PUCK_')}
    if one: env['PUCK_CORES']='1'
    q=subprocess.run(['perf','stat','-x,','-e','cycles:u,instructions:u,task-clock','-o',C+'stat.txt']+(['taskset','-c','4'] if one else [])+[W+v+'/bootstrap/seed/puckc','run','worlds/'+w,'--fresh','--ticks',str(n),'--seed','7',*ISA,'--out',C+v],capture_output=True,text=True,cwd=W+tree,env=env)
    o=q.stdout+q.stderr; s={f[2].split(':')[0]:float(f[0]) for f in (x.split(',') for x in open(C+'stat.txt')) if len(f)>3}
    m=re.search(r'(\d+) instants took (\d+) ns each',o)
    if not m: raise SystemExit(v+' '+w+' '+o[-600:])
    return dict(code=q.returncode,instant=int(m[2]),ins=s['instructions'],ghz=s['cycles']/s['task-clock']/1e6,hold=sorted(re.findall(r'^(\S+) tick (\d+).*holds (\w+)',o,re.M)),loops=re.findall(r'^.*(?:loops) (?:on several|found).*$',o,re.M))
R={}
import sys
T=dict(pinball=14400,cells=14400,court=14400,gloves=14400,moon=14400,nightshift=36000,wilds=7200,ambertide=4800)
PL={'base':[(w,'l100',True,n,['l115','l117']) for w,n in T.items()],'five':[(w,'l100',one,n,['l115','l117']) for w,n in T.items() for one in (True,False)]}
plan=PL[sys.argv[1]]
for w,tree,one,n,vs in plan:
    k='%s %s %s %d'%(w,tree,'one' if one else 'all',n); d=R[k]={v:[] for v in vs}
    for v in vs: run(v,w,tree,one,60)
    for t in range(5):
        for v in (vs if t%2==0 else vs[::-1]): d[v].append(run(v,w,tree,one,n))
    json.dump(R,open(C+'rows-'+sys.argv[1]+'.json','w'),indent=1)
    H=set(str(x['hold']) for v in vs for x in d[v]); print(k,'ends','agree' if len(H)==1 and '[]' not in H else 'DIFFER','codes',set(x['code'] for v in vs for x in d[v]))
    M=lambda v,f:st.median(x[f] for x in d[v])
    for v in vs:
        i=sorted(x['instant'] for x in d[v]); print('   %-5s %d (%d..%d) x%.3f ins %.4g x%.4f ghz %.2f'%(v,M(v,'instant'),i[0],i[-1],M(v,'instant')/M(vs[0],'instant'),M(v,'ins'),M(v,'ins')/M(vs[0],'ins'),M(v,'ghz')),[re.sub(r' The caller.*','',x) for x in d[v][0]['loops']],flush=True)
