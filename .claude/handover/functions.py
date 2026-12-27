# functions.py <folder> <label> <ticks> <seconds until the world plays> <world>: cycles and instructions an instant of
# each function of a world, by perf, for compilers without `profile`. The compiler is <folder>/bin/<label>, run at the root
# of its sources on thread 2. dis-<label>-<address>.txt has the shares by instruction. The run before has to have made the plan.
import subprocess,sys,time,re,collections,bisect
S,b,ticks,wait,W=sys.argv[1],sys.argv[2],int(sys.argv[3]),float(sys.argv[4]),sys.argv[5]
D=f'{S}/fn-{b}.data'
p=subprocess.Popen(['perf','record','-q','-e','cycles:u,instructions:u','-F','4000','-o',D,'taskset','-c','2',f'{S}/bin/{b}','run','worlds/'+W,'--fresh','--ticks',str(ticks),'--seed','7','--out',f'{S}/per-{b}'],stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
time.sleep(wait)
kid=lambda q:[int(x) for x in subprocess.run(['pgrep','-P',str(q)],capture_output=True,text=True).stdout.split()]
al=[p.pid]
for q in al: al+=kid(q)
dumps={}
for k in al:
    for l in open(f'/proc/{k}/maps'):
        a=l.split()
        if 'x' in a[1] and '[v' not in l:
            s,e=[int(x,16) for x in a[0].split('-')]
            try:
                with open(f'/proc/{k}/mem','rb') as f: f.seek(s); dumps[s]=(f.read(e-s),a[5] if len(a)>5 else 'made')
            except OSError: pass
p.wait()
cnt={'cycles:u':collections.Counter(),'instructions:u':collections.Counter()}
for l in subprocess.run(['perf','script','-i',D,'-F','event,ip,period'],capture_output=True,text=True).stdout.splitlines():
    f=l.split()
    per=int(f[0]); ev=f[1].rstrip(':'); ip=int(f[2],16)
    if ev in cnt: cnt[ev][ip]+=per
tot={e:sum(c.values()) for e,c in cnt.items()}; print(b,'totals',{e:t//ticks for e,t in tot.items()},'per instant, start included')
rows=[]
for s,(d,n) in dumps.items():
    if not any(s<=a<s+len(d) for a in cnt['cycles:u']): continue
    share=sum(v for a,v in cnt['cycles:u'].items() if s<=a<s+len(d))/tot['cycles:u']
    print('map %x %s %d bytes %.1f%%'%(s,n.split('/')[-1],len(d),share*100))
    if share<.03: continue
    open(f'{S}/m.bin','wb').write(d); ins=[]
    for l in subprocess.run(['objdump','-D','-b','binary','-mi386:x86-64','--no-show-raw-insn',f'{S}/m.bin'],capture_output=True,text=True).stdout.splitlines():
        m=re.match(r' *([0-9a-f]+):\t(.*)',l)
        if m: ins.append((int(m[1],16),m[2]))
    st=[0]+[a for i,(a,t) in enumerate(ins) if t.startswith('push') and '%rbp' in t and i+1<len(ins) and 'mov    %rsp,%rbp' in ins[i+1][1]]
    f=collections.defaultdict(lambda:[0,0])
    for j,e in enumerate(('cycles:u','instructions:u')):
        for a,v in cnt[e].items():
            if s<=a<s+len(d): f[st[bisect.bisect(st,a-s)-1]][j]+=v
    for a,(c,i) in f.items():
        k=bisect.bisect(st,a); size=(st[k] if k<len(st) else len(d))-a; rows.append((c,i,s,a,size))
    with open(f'{S}/dis-{b}-{s:x}.txt','w') as o:
        for a,t in ins: o.write('%6.2f %6.2f %x: %s\n'%(100*cnt['cycles:u'].get(a+s,0)/tot['cycles:u'],100*cnt['instructions:u'].get(a+s,0)/tot['instructions:u'],a,t))
rows.sort(reverse=True)
for c,i,s,a,z in rows[:16]: print('map %x at %6x size<=%5d cycles %8d instructions %8d per instant'%(s,a,z,c//ticks,i//ticks))
