# What each split loop takes while a world runs on the clock, as when somebody plays, on one core and on all in turn:
# python3 played.py <name=puckc,name=puckc...> <sources> <out folder> <turns> <seconds> <world>... On one core the first of them runs.
# <name=puckc@checkout> takes the worlds and the host of another checkout: `puckc run` makes the host from the sources there.
# As splits.py, and beside it the helpers that Team.split wakes, by a third breakpoint at its call of the system, and the clock of
# the thread of the ticks inside the loops, from samples of its cycles. The world runs --headless with no --ticks and is
# interrupted. The host is loaded at a fixed address (setarch -R).
import glob,json,os,re,signal,statistics as st,subprocess,sys,time
P={a.split('=')[0]:os.path.abspath(a.split('=')[1]) for a in sys.argv[1].split(',')}; AT={b:os.path.abspath(sys.argv[2] if '@' not in p else p.split('@')[1]) for b,p in P.items()}; P={b:p.split('@')[0] for b,p in P.items()}; C=os.path.abspath(sys.argv[3]); FIRST=next(iter(P)); T=int(sys.argv[4]); SECONDS=float(sys.argv[5]); BASE=0x555555554000; PERIOD=300007
os.makedirs(C,exist_ok=True)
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
def ends(w,by):
    b=[os.path.join(r,'puck') for r,_,f in os.walk(C+'/'+by+'/'+w) if 'puck' in f and '/run/' in r+'/'][0]; a=wake=ret=None
    for l in subprocess.run(['nm','-S',b],capture_output=True,text=True).stdout.splitlines():
        f=l.split()
        if f[-1]=='Team.split': a=int(f[0],16); stop=a+0x500
    for x in subprocess.run(['objdump','-d','--no-show-raw-insn','--start-address=%d'%a,'--stop-address=%d'%stop,b],capture_output=True,text=True).stdout.splitlines():
        m=re.match(r' *([0-9a-f]+):\s+(.*)',x)
        if not m: continue
        if wake is None and 'call' in m[2] and 'fn(i64,ptr,i32,u32' in m[2]: wake=int(m[1],16)
        if m[2].startswith('ret'): ret=int(m[1],16); break
    return a,wake,ret
def run(w,by,cores,a,k,b):
    e=[]
    for x in (a,k,b): e+=['-e','mem:%#x:x:u'%(BASE+x),'-c','1']
    q=subprocess.Popen(['perf','record','-q','-e','{}'.format('mem:%#x:x:u'%(BASE+a)),'-c','1','-e','mem:%#x:x:u'%(BASE+k),'-c','1','-e','mem:%#x:x:u'%(BASE+b),'-c','1','-e','cpu/cycles,period=%d/u'%PERIOD,'--user-regs=si,dx,cx,r8','-o',C+'/perf.data','setarch','-R',P[by],'run','worlds/'+w,'--fresh','--headless','--no-gamepads','--seed','7','--cores',str(cores),'--out',C+'/'+by+'/'+w],stdout=open(C+'/log.txt','w'),stderr=subprocess.STDOUT,cwd=AT[by])
    until=time.time()+60; me=None
    while time.time()<until and not me:
        time.sleep(0.5)
        for p in kids(q.pid):
            try: n=open('/proc/%d/cmdline'%p,'rb').read().split(b'\0')
            except OSError: continue
            if n[0].decode()==P[by]: me=p if me is None else min(me,p)
        if me and not any(os.path.basename(os.readlink('/proc/%d/exe'%p))=='puck' for p in kids(q.pid) if os.path.exists('/proc/%d/exe'%p)): me=None
    seen=[]; end=time.time()+SECONDS
    while time.time()<end:
        seen.append(max(int(open(p).read()) for p in glob.glob('/sys/devices/system/cpu/cpu[0-7]/cpufreq/scaling_cur_freq'))/1e6); time.sleep(0.05)
    os.kill(me,signal.SIGINT); q.wait(60); o=open(C+'/log.txt').read()
    s=subprocess.run(['perf','script','-i',C+'/perf.data','-F','comm,tid,time,event,ip,uregs','--ns'],capture_output=True,text=True).stdout
    began={}; loops=[]; cycles=[]
    for x in s.splitlines():
        m=re.match(r'\s*(.+?)\s+(\d+)\s+(\d+)\.(\d+):\s+(\S+):\s+([0-9a-f]+)(.*)',x)
        if not m or m[1]!='ticks': continue
        t=int(m[3])*10**9+int(m[4]); ip=int(m[6],16)-BASE
        if 'cycles' in m[5]: cycles.append(t); continue
        r={n.lower():int(v,16) for n,v in re.findall(r'(\w+):0x([0-9a-f]+)',m[7])}
        if ip==a: began.setdefault(m[2],[]).append([t,r,0])
        elif ip==k and began.get(m[2]): began[m[2]][-1][2]+=r['cx']&0xffffffff
        elif ip==b and began.get(m[2]):
            u,g,woke=began[m[2]].pop(); m32=0xffffffff
            loops.append([g['r8']&0xfff,g['cx']&m32,(g['dx']&m32)-(g['si']&m32),t-u,woke,u])
    # the samples of cycles that fall into each loop
    i=0; loops.sort(key=lambda x:x[5])
    for l in loops:
        while i<len(cycles) and cycles[i]<l[5]: i+=1
        n=0; j=i
        while j<len(cycles) and cycles[j]<=l[5]+l[3]: n+=1; j+=1
        l.append(n)
    return loops,seen,re.findall(r'^.*(?:long|short) loops.*$',o,re.M),o[-300:]
if __name__=='__main__':
    R={}
    for w in sys.argv[6:]:
        for by in P: subprocess.run([P[by],'run','worlds/'+w,'--fresh','--ticks','60','--seed','7','--out',C+'/'+by+'/'+w],capture_output=True,cwd=AT[by])
        at={by:ends(w,by) for by in P}; WAYS={'one':(FIRST,1)}|{by:(by,4) for by in P}; R[w]={way:[] for way in WAYS}
        for t in range(T):
            for way,(by,cores) in WAYS.items():
                time.sleep(2); l,seen,said,tail=run(w,by,cores,*at[by]); R[w][way].append(l); print(w,way,len(l),'loops; the fastest thread of the machine %.2f GHz'%st.median(seen),said or tail.splitlines()[-2:],flush=True)
        n=min(len(x) for way in R[w] for x in R[w][way]); L={way:[x[:n] for x in R[w][way]] for way in R[w]}
        same=all([y[:3] for y in x]==[y[:3] for y in L['one'][0]] for way in L for x in L[way]); print(w,n,'loops of each run paired' if same else 'loops, NOT THE SAME IN ALL RUNS',flush=True)
        if not same: json.dump(R,open(C+'/played.json','w')); continue
        for key in sorted({tuple(x[:3:1][:2]) for x in L['one'][0]}):
            I=[i for i,x in enumerate(L['one'][0]) if tuple(x[:2])==key]; one=[st.median(x[i][3] for x in L['one'])/1e3 for i in I]
            f=lambda way:[x[i] for x in L[way] for i in I]; ghz=lambda way:sum(x[6] for x in f(way))*PERIOD/max(1,sum(x[3] for x in f(way)))
            print('  body %#x grain %d: %d calls; one core %.1f us, %.2f GHz'%(key[0],key[1],len(I),st.median(one),ghz('one')))
            for by in P:
                al=[st.median(x[i][3] for x in L[by])/1e3 for i in I]
                print('    %s: %.1f us, sum to one core %.2f, lost by %d, helpers woken %.2f, %.2f GHz'%(by,st.median(al),sum(al)/sum(one),sum(y>x for x,y in zip(one,al)),st.mean(x[4] for x in f(by)),ghz(by)))
                E=[0,5,10,15,20,30,40,60,80,120,200,400,1e9]
                for lo,hi in zip(E,E[1:]):
                    z=[(x,y) for x,y in zip(one,al) if lo<=x<hi]
                    if z: print('        one core %d-%d us: %d calls, %.1f and %.1f, median of the difference %+.1f, lost by %d'%(lo,hi,len(z),st.mean(x for x,_ in z),st.mean(y for _,y in z),st.median(y-x for x,y in z),sum(y>x for x,y in z)))
        json.dump(R,open(C+'/played.json','w'))
