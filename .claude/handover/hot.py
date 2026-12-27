import subprocess,time,re,collections,sys
O='out/counts'; world,ticks,wait=sys.argv[1],sys.argv[2],float(sys.argv[3])
p=subprocess.Popen(['perf','record','-q','-o',O+'/perf2.data',O+'/'+(sys.argv[4] if len(sys.argv)>4 else 'bin')+'/commands','run','worlds/'+world,'--fresh','--ticks',ticks,'--seed','7','--out',O+'/w-x'],stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
time.sleep(wait)
kid=lambda q:[int(x) for x in subprocess.run(['pgrep','-P',str(q)],capture_output=True,text=True).stdout.split()]
al=[p.pid]
for q in al: al+=kid(q)
dumps=[]
for k in al:
    for l in open(f'/proc/{k}/maps'):
        a=l.split()
        if 'x' in a[1] and len(a)<6:
            s,e=[int(x,16) for x in a[0].split('-')]
            try:
                with open(f'/proc/{k}/mem','rb') as f: f.seek(s); dumps.append((s,f.read(e-s)))
            except OSError: pass
p.wait()
c=collections.Counter(int(x,16) for x in subprocess.run(['perf','script','-i',O+'/perf2.data','-F','ip'],capture_output=True,text=True).stdout.split()); n=sum(c.values())
print(world,n,'samples; made code %.1f%%'%(100*sum(m for a,m in c.items() if any(s<=a<s+len(d) for s,d in dumps))/n))
for s,d in dumps:
    open(O+'/jit.bin','wb').write(d); ins=[]
    if sum(m for a,m in c.items() if s<=a<s+len(d))<n*.05: continue
    for l in subprocess.run(['objdump','-D','-b','binary','-mi386:x86-64','--no-show-raw-insn',O+'/jit.bin'],capture_output=True,text=True).stdout.splitlines():
        m=re.match(r' *([0-9a-f]+):\t(.*)',l)
        if m: ins.append((int(m[1],16),m[2]))
    sha=[i for i,(a,t) in enumerate(ins) if 'sha256rnds2' in t or 'sha256msg' in t]
    if sha:
        lo,hi=ins[sha[0]][0]-100,ins[sha[-1]][0]+60
        print('SHA region %x..%x: %.1f%%'%(lo,hi,100*sum(m for a,m in c.items() if lo<=a-s<=hi)/n))
    top=[a-s for a,m in c.most_common(400) if s<=a<s+len(d)][:14]
    for i,(a,t) in enumerate(ins):
        if a in top: print('%5.1f%%  %x: %s   | before: %s'%(100*c[a+s]/n,a,t,ins[i-1][1]))
