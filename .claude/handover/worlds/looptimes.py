import os,re,subprocess,sys,time,json,signal,statistics as st,struct
import loops as L
C=L.C; R=L.R
N={('wilds',211):'Rivers.go 1',('wilds',289):'Rivers.go 2',('wilds',88):'Wilds.judge',('wilds',658):'Wilds.tick',('wilds',199):'Wilds.make',('wilds',606):'Primes.divisor',
('ambertide',211):'Rivers.go 1',('ambertide',289):'Rivers.go 2',('ambertide',771):'Tides.go_on',('ambertide',438):'Minds.exposed',('ambertide',37):'Courts (one of three)',('ambertide',230):'Tides.begin_coast',
('millipede',297):'Millipede.tick',('millipede',235):'Waves.flow',
('cells',127):'Cells.counts',('cells',1024):'Cells.evolve',('nightshift',417):'Moths.tick',('nightshift',866):'SpatialGrid.rebuild',('nightshift',414):'Watch.nursery',('nightshift',370):'Watch.tick'}
def child(p):
    for d in os.listdir('/proc'):
        if d.isdigit():
            try:
                if int(open('/proc/'+d+'/stat').read().rsplit(')',1)[1].split()[1])==p.pid: return int(d)
            except OSError: pass
    return p.pid
def scan(pid):
    m=open('/proc/%d/mem'%pid,'rb',0); out=[]
    for l in open('/proc/%d/maps'%pid):
        f=l.split()
        if 'x' not in f[1] or (len(f)>5 and ('puckc' in f[5] or '.so' in f[5] or f[5].startswith('[v'))): continue
        a,b=[int(x,16) for x in f[0].split('-')]; m.seek(a); t=m.read(b-a)
        for k in L.pat.finditer(t):
            i=k.start(); s=i+7+struct.unpack('<i',k[1])[0]
            if not 0<=s<len(t): continue
            out.append(dict(lea=a+i,call=a+i+7,ret=a+i+13,steps=a+s))
    srt=sorted(set(x['steps'] for x in out))
    for x in out:
        nx=min([y for y in srt if y>x['steps']]+[x['steps']+1024]); nx=min(nx,x['steps']+1024); m.seek(x['steps']); t=m.read(nx-x['steps']); e=[k.start() for k in re.finditer(rb'\xc3(?=\xcc|$)',t) if (x['steps']+k.start()+1)%16==0 or t[k.start()+1:k.start()+2]==b'\xcc']; x['size']=(e[0]+1) if e else len(t.rstrip(b'\xcc\x00'))
    return out
def record(w,flat,one,secs,want,comp=R+'l94/bootstrap/seed/puckc',tree=R+'l94',pin=False):
    out='t'
    c=L.cmd('l94',w,200000000,out); c[2]=comp
    if not flat:
        i=c.index('--ticks'); c[i:i+2]=['--headless']
    p=subprocess.Popen((['taskset','-c','4'] if one else [])+c,stdout=open(C+'t.txt','w'),stderr=subprocess.STDOUT,cwd=tree,env=L.env(1 if one else None))
    res={}
    try:
        time.sleep(2.5); pid=child(p); S=scan(pid)
        if pin:
            x=next(y for y in S if any(ww==w and abs(z-y['size'])<=1 and n in want for (ww,z),n in N.items()))
            subprocess.run(['perf','record','-q','-c','1','-e','mem:0x%x:x:u'%x['call'],'-p',str(pid),'-o',C+'w.data','--','sleep','1'],capture_output=True)
            tids=set(re.findall(r'^\s*(\d+)\s*$',subprocess.run(['perf','script','-i',C+'w.data','-F','tid'],capture_output=True,text=True).stdout,re.M))
            if len(tids)!=1: raise SystemExit('callers '+str(tids))
            subprocess.run(['taskset','-p','-c','4',tids.pop()],check=True,capture_output=True)
        for x in S:
            name=next((n for (ww,z),n in N.items() if ww==w and abs(z-x['size'])<=1),'size %d'%x['size'])
            if want and name not in want: continue
            q=subprocess.run(['perf','record','-q','-k','CLOCK_MONOTONIC','-c','1','-e',','.join('mem:0x%x:x:u'%x[k] for k in('lea','call','ret')),'--user-regs=dx,cx,si','-p',str(pid),'-o',C+'p.data','--','sleep',str(secs)],capture_output=True,text=True)
            t=subprocess.run(['perf','script','-i',C+'p.data','-F','tid,time,ip,uregs','--ns'],capture_output=True,text=True).stdout
            ev=[]
            for l in t.splitlines():
                g=re.search(r'(\d+)\s+(\d+\.\d+):\s+([0-9a-f]+)',l)
                if not g: continue
                r=dict(re.findall(r'(\wX|SI|DX|CX):0x([0-9a-f]+)',l)); ev.append((int(g[1]),round(float(g[2].split('.')[0])*0)+int(g[2].replace('.','')),int(g[3],16),r))
            runs=[]; 
            for a,b,c in zip(ev,ev[1:],ev[2:]):
                if (a[2],b[2],c[2])==(x['lea'],x['call'],x['ret']): runs.append((c[1]-b[1]-(b[1]-a[1]),int(b[3].get('DX','0'),16),int(b[3].get('CX','0'),16),b[1]-a[1]))
            res[name]=runs
            if not ev: res[name]=[]; 
            if len(ev) and not runs: print('no pairs',t[:400],q.stderr[:200])
    finally:
        p.send_signal(signal.SIGKILL); p.wait()
    time.sleep(1)
    return res
if __name__=='__main__':
    ws=sys.argv[2:] or ['wilds','ambertide','millipede','nightshift']; secs=float(sys.argv[1]); A={}
    for w in ws:
        for flat in (True,False):
            for one in (True,False):
                r=record(w,flat,one,secs if flat else secs*2,None); A['%s %s %s'%(w,'flat' if flat else 'clocked','one' if one else 'all')]=r
                for n,v in r.items():
                    if not v: print(w,'flat' if flat else 'clocked','one' if one else 'all',n,'not reached',flush=True); continue
                    d=sorted(x[0] for x in v); T=sorted(x[1] for x in v); Q=lambda s,f:s[min(len(s)-1,int(len(s)*f))]
                    print(w,'flat' if flat else 'clocked','one' if one else 'all',n,'loops',len(v),'us p10 %.2f median %.2f mean %.2f p90 %.2f'%(Q(d,.1)/1e3,Q(d,.5)/1e3,st.mean(d)/1e3,Q(d,.9)/1e3),'turns p10 %d median %d p90 %d'%(Q(T,.1),Q(T,.5),Q(T,.9)),'grain',sorted(set(x[2] for x in v))[:4],'overhead %d ns'%st.median(x[3] for x in v),flush=True)
        json.dump(A,open(C+'times.json','w'))
