import os,re,subprocess,json,time,resource
R='/home/deck/Source/Puck/.worktrees/'; C='/home/deck/Source/Puck/out/bench/c72/'
os.makedirs(C,exist_ok=True)
P={'old':R+'cmp-ae5c/bootstrap/seed/puckc-tools','new':R+'l72/bootstrap/seed/puckc'}
def run(w,by,pinned,n):
    env={k:v for k,v in os.environ.items() if not k.startswith('PUCK_')}
    if pinned: env['PUCK_CORES']='1'
    u0=resource.getrusage(resource.RUSAGE_CHILDREN); a=time.time()
    q=subprocess.run(['perf','stat','-x,','-e','cycles:u,instructions:u','-o',C+'stat.txt']+(['taskset','-c','4'] if pinned else [])+[P[by],'run','worlds/'+w,'--fresh','--ticks',str(n),'--seed','7','--out',C+by],capture_output=True,text=True,cwd=R+'cmp-ae5c',env=env)
    a=time.time()-a; u=resource.getrusage(resource.RUSAGE_CHILDREN); o=q.stdout+q.stderr
    s={f[2].split(':')[0]:float(f[0]) for f in (x.split(',') for x in open(C+'stat.txt')) if len(f)>3}
    user=u.ru_utime-u0.ru_utime; sys=u.ru_stime-u0.ru_stime
    return dict(code=q.returncode,instant=int(re.search(r'instants took (\d+) ns each',o)[1]),own=[int(x) for x in re.findall(r': \d+ ticks took (\d+) ns each',o)],slowest=re.findall(r'the slowest (\d+)',o),wall=a,user=user,sys=sys,ghz=s['cycles']/user/1e9,ins=s['instructions'],loops=re.findall(r'^.*long loops.*$',o,re.M),hold=re.findall(r'^(\S+) tick (\d+).*holds (\w+)',o,re.M))
R0={}
for w,n in (('wilds',7200),('ambertide',2400)):
    ways=[(b,p) for p in (False,True) for b in P]
    for b,p in ways: run(w,b,p,n)
    d=R0[w]={'n':n}
    for b,p in ways: d[b+(' pinned' if p else ' unpinned')+' 60 ticks']=[run(w,b,p,60) for _ in range(3)]
    for t in range(3):
        for b,p in ways: d.setdefault(b+(' pinned' if p else ' unpinned'),[]).append(run(w,b,p,n))
    json.dump(R0,open(C+'rows.json','w'),indent=1)
