import subprocess,time,json,os,re
A='/home/deck/Source/Puck/.worktrees/rivals-linux/out/rivals/'; O='/home/deck/Source/Puck/out/bench/rivals-perf/'
os.makedirs(O,exist_ok=True); R={}
# perf counts in steps of 100 ms from its start on. A row prints its line right behind its seven repeats of 0.2 s, so the steps
# from 1.3 s to 0.1 s before the line hold nothing but repeats: no start, no input, no run before them.
for row,size in (('find','1MiB'),('list_sum','16KiB'),('crc32','1MiB'),('big_product','4096bit')):
    for p,f in (('puck','puck-zen4'),('cpp','rivals-cpp')):
        out=O+row+'-'+p+'.perf'
        t0=time.monotonic()
        q=subprocess.Popen(['perf','stat','-I','100','-x,','-e','cycles:u,instructions:u,task-clock','-o',out,'taskset','-c','4',A+f,'--only',row],stdout=subprocess.PIPE,text=True)
        end=None
        for l in q.stdout:
            w=l.split()
            if w[0]==row and w[1]==size: end=time.monotonic()-t0; line=l.strip()
        q.wait(); s={}
        for l in open(out):
            c=l.strip().split(',')
            if len(c)>4 and c[0].strip().replace('.','').isdigit():
                t=float(c[0])
                if end-1.3<=t-0.1 and t<=end-0.1: s.setdefault(c[3].split(':')[0],[]).append(float(c[1]))
        cyc,ins,ms=(sum(s[k]) for k in ('cycles','instructions','task-clock')); med=float(line.split()[3]); ghz=cyc/ms/1e6
        R[row+' '+size+' '+p]=dict(line=line,steps=len(s['cycles']),ghz=ghz,ipc=ins/cyc,cycles=med*ghz,instructions=med*ghz*ins/cyc,per_step=[i/c for i,c in zip(s['instructions'],s['cycles'])])
        print(row,size,p,line,'steps',len(s['cycles']),'GHz %.3f IPC %.3f cycles %.4f instructions %.4f'%(ghz,ins/cyc,med*ghz,med*ghz*ins/cyc),'ipc %.3f..%.3f'%(min(R[row+' '+size+' '+p]['per_step']),max(R[row+' '+size+' '+p]['per_step'])),flush=True)
json.dump(R,open(O+'perf.json','w'),indent=1)
