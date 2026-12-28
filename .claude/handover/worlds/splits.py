# What each split loop of the worlds takes in truth, on one core and on all in turn: python3 splits.py <puckc> <sources> <out folder> <turns> <world=ticks>...
# perf stops at the entry and the return of Team.split in the host by breakpoints of the processor, which costs each loop about a
# microsecond. The host is loaded at a fixed address (setarch -R). On one core the host runs the turns whole there.
import collections,json,os,re,statistics as st,subprocess,sys,time
P,W,C=[os.path.abspath(x) for x in sys.argv[1:4]]; T=int(sys.argv[4]); BASE=0x555555554000
os.makedirs(C,exist_ok=True)
def ends(w):
    d=C+'/'+w; b=[os.path.join(r,'puck') for r,_,f in os.walk(d) if 'puck' in f and '/run/' in r+'/'][0]
    for l in subprocess.run(['nm','-S',b],capture_output=True,text=True).stdout.splitlines():
        f=l.split()
        if f[-1]=='Team.split':
            a=int(f[0],16); stop=a+int(f[1],16) if len(f)>3 else a+0x500
            for x in subprocess.run(['objdump','-d','--no-show-raw-insn','--start-address=%d'%a,'--stop-address=%d'%stop,b],capture_output=True,text=True).stdout.splitlines():
                m=re.match(r' *([0-9a-f]+):\s+ret',x)
                if m: return a,int(m[1],16)
def command(w,n,cores): return ['setarch','-R',P,'run','worlds/'+w,'--fresh','--ticks',str(n),'--seed','7','--cores',str(cores),'--out',C+'/'+w]
def run(w,n,cores,a,b):
    pin=['taskset','-c','2'] if cores==1 else []
    q=subprocess.run(['perf','record','-q','-c','1','-e','mem:%#x:x:u'%(BASE+a),'-e','mem:%#x:x:u'%(BASE+b),'--user-regs=si,dx,cx,r8','-o',C+'/perf.data',*pin,*command(w,n,cores)],capture_output=True,text=True,cwd=W)
    o=q.stdout+q.stderr
    if q.returncode: print('FAULT',w,q.returncode,o[-1500:]); sys.exit(1)
    s=subprocess.run(['perf','script','-i',C+'/perf.data','-F','comm,tid,time,ip,uregs','--ns'],capture_output=True,text=True).stdout
    began={}; loops=[]
    for x in s.splitlines():
        m=re.match(r'\s*(.+?)\s+(\d+)\s+(\d+)\.(\d+):\s+([0-9a-f]+).*?ABI:\d+(.*)',x)
        if not m or m[1]!='ticks': continue
        t=int(m[3])*10**9+int(m[4]); ip=int(m[5],16)-BASE; r={k.lower():int(v,16) for k,v in re.findall(r'(\w+):0x([0-9a-f]+)',m[6])}
        if ip==a: began.setdefault(m[2],[]).append((t,r))
        elif ip==b and began.get(m[2]):
            u,r=began[m[2]].pop(); m32=0xffffffff
            loops.append((r['r8']&0xfff,r['cx']&m32,(r['dx']&m32)-(r['si']&m32),t-u))
    return loops,re.findall(r'^.*(?:long|short) loops.*$',o,re.M),re.findall(r'holds \w+|instants took \d+',o)
if __name__=='__main__':
    R={}
    for x in sys.argv[5:]:
        w,n=x.split('='); n=int(n); subprocess.run(command(w,60,0)[:-4]+['--out',C+'/'+w],capture_output=True,cwd=W); a,b=ends(w); R[w]={'one':[],'all':[]}
        for t in range(T):
            for way,cores in (('one',1),('all',4)):
                time.sleep(2); l,said,held=run(w,n,cores,a,b); R[w][way].append(l); print(w,way,len(l),'loops',said,held,flush=True)
        g={}
        for way in ('one','all'):
            for l in R[w][way]:
                for body,grain,turns,ns in l: g.setdefault((body,grain),{'one':[],'all':[]})[way].append((turns,ns))
        for (body,grain),v in sorted(g.items()):
            q=lambda z,p: sorted(z)[min(len(z)-1,int(p*len(z)))]
            k=[x[0] for x in v['one']]; f=lambda way:[x[1] for x in v[way]]
            if not v['one'] or not v['all']: print('ONLY ONE WAY',body,grain,len(v['one']),len(v['all'])); continue
            print('  body %#x grain %d: %d times a run; turns %d [%d-%d]; estimate for them %.1f us; one core %.1f [%.1f-%.1f]; all cores %.1f [%.1f-%.1f]; all to one %.2f'%(body,grain,len(k)/T,st.median(k),min(k),max(k),5*st.median(k)/grain,st.median(f('one'))/1e3,q(f('one'),.05)/1e3,q(f('one'),.95)/1e3,st.median(f('all'))/1e3,q(f('all'),.05)/1e3,q(f('all'),.95)/1e3,sum(f('all'))/len(f('all'))/(sum(f('one'))/len(f('one')))),flush=True)
        json.dump(R,open(C+'/splits.json','w'))
