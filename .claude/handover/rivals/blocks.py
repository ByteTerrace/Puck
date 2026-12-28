# The share of each size of find that lies between two addresses, from samples of cycles: python3 blocks.py <out> <name=program:from:behind>...
import subprocess,sys,time,os,collections
S=['16KiB','1MiB','64MiB']; O=sys.argv[1]
for a in sys.argv[2:]:
    b,r=a.split('='); p,lo,hi=r.rsplit(':',2); lo,hi=int(lo,16),int(hi,16); f=O+'/blk.data'; m=[]
    q=subprocess.Popen(['perf','record','-q','-k','CLOCK_MONOTONIC','-o',f,'-e','cpu/cycles,period=1000003/u','taskset','-c','2',p,'--only','find'],stdout=subprocess.PIPE,stderr=subprocess.DEVNULL,text=True)
    for l in q.stdout: m.append((time.clock_gettime(time.CLOCK_MONOTONIC),l.split()))
    q.wait(); base=None; I=collections.Counter(); N=collections.Counter()
    for l in subprocess.run(['perf','script','-i',f,'--show-mmap-events','-F','time,ip'],capture_output=True,text=True).stdout.splitlines():
        if 'PERF_RECORD_MMAP' in l:
            if os.path.basename(p) in l and 'x' in l.split()[-2]: x=l.split('[')[1].split('(')[0]; base=int(x,16)-int(l.split('@ ')[1].split()[0],16)
            continue
        w=l.split()
        if len(w)<2 or base is None: continue
        t=float(w[0][:-1]); k=next((i for i,x in enumerate(m) if t<x[0]),None)
        if k is None: continue
        N[k]+=1; I[k]+=lo<=int(w[1],16)-base<hi
    for k in range(3):
        s=I[k]/N[k]; ns=float(m[k][1][3]); print(b,S[k],'share of the block %.3f'%s,'cycles a byte %.3f'%(ns*3.5),'cycles a block %.1f'%(ns*3.5*s*256/8.49),'cycles for 32 bytes, all told %.1f'%(ns*3.5*32))
    os.remove(f)
