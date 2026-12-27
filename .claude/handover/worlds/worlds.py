import os,re,subprocess,json,time,statistics as st
R0='/home/deck/Source/Puck/.worktrees/'
P={'old':(R0+'cmp-ae5c/bootstrap/seed/puckc-tools',R0+'cmp-ae5c'),'new':(R0+'l61/bootstrap/seed/puckc',R0+'cmp-ae5c'),'own':(R0+'l61/bootstrap/seed/puckc',R0+'l61')}
C='/home/deck/Source/Puck/out/bench/c61/'
os.makedirs(C,exist_ok=True); T=10
def busy(c):
    for l in open('/proc/stat'):
        if l.startswith('cpu%d '%c):
            f=[int(x) for x in l.split()[1:]]; return sum(f)-f[3]-f[4]
def run(w,by,n):
    b=busy(10); a=time.time()
    q=subprocess.run(['perf','stat','-x,','-e','cycles:u,instructions:u,task-clock','-o',C+'stat.txt','taskset','-c','4',P[by][0],'run','worlds/'+w,'--fresh','--ticks',str(n),'--seed','7','--out',C+by],capture_output=True,text=True,cwd=P[by][1],env=dict(os.environ,PUCK_CORES='1'))
    a=time.time()-a; b=busy(10)-b; o=q.stdout+q.stderr; s={}
    for x in open(C+'stat.txt'):
        f=x.split(',')
        if len(f)>3: s[f[2].split(':')[0]]=float(f[0])
    own=sum(int(t)*int(ns) for t,ns in re.findall(r': (\d+) ticks took (\d+) ns each',o)); k,ns=map(int,re.search(r'(\d+) instants took (\d+) ns each',o).groups())
    return dict(own=own/k,node=ns-own/k,instant=ns,wall=a,cyc=s['cycles'],ins=s['instructions'],ghz=s['cycles']/s['task-clock']/1e6,sib=b/100/a,code=q.returncode,hold=sorted(re.findall(r'^(\S+) tick (\d+).*holds (\w+)',o,re.M)),k=k)
R={}
for w in sorted(os.listdir(R0+'cmp-ae5c/worlds')):
    e=run(w,'old',1200); n=min(723600,max(1200,int(0.6e9/e['instant']/1200)*1200)); [run(w,b,n) for b in P]
    d={'n':n,'old':[],'new':[],'own':[]}; s={b:[run(w,b,60) for _ in range(3)] for b in P}
    for t in range(T):
        for b in P: d[b].append(run(w,b,n))
    for b in P: d[b+'0']=s[b]
    R[w]=d; json.dump(R,open(C+'rows.json','w'))
    m=lambda b,k:st.median(x[k] for x in d[b]); H=lambda b:'agree' if all(x['code']==0 and x['hold'] and x['hold']==d['old'][0]['hold'] for x in d[b]) else 'DIFFER'
    print(w,n,'new',H('new'),'own',H('own'),*(f"{k} {m('old',k):.5g} {m('new',k):.5g} {m('own',k):.5g} x{m('new',k)/m('old',k):.3f} x{m('own',k)/m('old',k):.3f} |" for k in('own','node','instant','wall')),'GHz %.2f %.2f %.2f'%tuple(m(b,'ghz') for b in P),'sib %.3f'%max(x['sib'] for b in P for x in d[b]),flush=True)
