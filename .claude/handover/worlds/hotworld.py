# Where a world's cycles go by the images of its code: python3 hotworld.py <out> <puckc> <checkout> <world> <ticks>
# prints the share of each image in which code runs, and the hottest places by 32 bytes. The images are kept in <out>.
import collections,glob,hashlib,os,subprocess,sys,time
O,P,W,w,n=sys.argv[1:6]; O=os.path.abspath(O); os.makedirs(O,exist_ok=True)
def kids(root):
    up={}
    for p in glob.glob('/proc/[0-9]*/stat'):
        try: s=open(p).read()
        except OSError: continue
        up[int(p.split('/')[2])]=int(s[s.rindex(')')+2:].split()[1])
    r={root}
    while True:
        m={p for p,q in up.items() if q in r}-r
        if not m: return r
        r|=m
q=subprocess.Popen(['perf','record','-q','-e','cpu/cycles,period=500009/u','-o',O+'/w.data','taskset','-c','2',P,'run','worlds/'+w,'--fresh','--ticks',n,'--seed','7','--out',O+'/run'],cwd=W,env=dict(os.environ,PUCK_CORES='1'),stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
M={}
while q.poll() is None:
    time.sleep(0.5)
    for p in kids(q.pid):
        try:
            if open('/proc/%d/comm'%p).read().strip()!='ticks': continue
            for l in open('/proc/%d/maps'%p):
                f=l.split(); s,e=(int(x,16) for x in f[0].split('-'))
                if 'x' not in f[1] or (p,s) in M or (len(f)>5 and f[5].startswith('[')): continue
                m=open('/proc/%d/mem'%p,'rb'); m.seek(s); d=m.read(e-s); M[p,s]=(e,d,f[5] if len(f)>5 else '')
        except OSError: pass
C=collections.Counter(); T=0; H=collections.defaultdict(collections.Counter)
for l in subprocess.run(['perf','script','-i',O+'/w.data','-F','pid,ip'],capture_output=True,text=True).stdout.splitlines():
    p,ip=l.split()[0],int(l.split()[-1],16); p=int(p.split('/')[0])
    k=next((k for k,v in M.items() if k[0]==p and k[1]<=ip<v[0]),None)
    if k: T+=1; C[k]+=1; H[k][ip-k[1]]+=1
for k,c in C.most_common(5):
    e,d,name=M[k]; h=hashlib.sha256(d).hexdigest()[:12]; open(O+'/'+h+'.bin','wb').write(d); print('%5.1f%% %s %d %s'%(100*c/T,h,len(d),name))
    g=collections.Counter()
    for a,x in H[k].items(): g[a//32*32]+=x
    if c>T*0.1: print('   ',' '.join('%x:%.1f'%(a,100*x/T) for a,x in g.most_common(24)))
