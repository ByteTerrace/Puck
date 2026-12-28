# The states of the loop in run_pop of several programs of the suite, from samples of cycles and instructions in tenths of a second:
# python3 popstates.py <out> <rounds> <name=program:from:behind:instructions a turn>...  addresses in hex, as objdump gives them
import subprocess,sys,time,os,json,collections,statistics as st
O=os.path.abspath(sys.argv[1])+'/'; os.makedirs(O,exist_ok=True); N=int(sys.argv[2]); S=['16KiB','1MiB','64MiB']
P={}
for a in sys.argv[3:]:
    b,r=a.split('='); p,lo,hi,n=r.rsplit(':',3); P[b]=(p,int(lo,16),int(hi,16),int(n))
EV=[('cycles',1000003),('ex_ret_instr',1000003),('ls_stlf',200003),('ls_bad_status2.stli_other',10007),('ex_ret_brn_misp',10007)]
T={}
for r in range(N):
    for b,(p,lo,hi,n) in P.items():
        time.sleep(1); f=O+'%s-%d.data'%(b,r); m=[]
        q=subprocess.Popen(['perf','record','-q','-k','CLOCK_MONOTONIC','-o',f]+sum([['-e','cpu/%s,period=%d/u'%e] for e in EV],[])+['taskset','-c','2',p,'--only','list_pop'],stdout=subprocess.PIPE,stderr=subprocess.DEVNULL,text=True)
        for l in q.stdout: m.append((time.clock_gettime(time.CLOCK_MONOTONIC),l.split()))
        assert q.wait()==0
        base=None; bins=collections.defaultdict(lambda:collections.defaultdict(float))
        for l in subprocess.run(['perf','script','-i',f,'--show-mmap-events','-F','time,period,event,ip'],capture_output=True,text=True).stdout.splitlines():
            if 'PERF_RECORD_MMAP' in l:
                if os.path.basename(p) in l and 'x' in l.split()[-2]: a=l.split('[')[1].split('(')[0]; base=int(a,16)-int(l.split('@ ')[1].split()[0],16)
                continue
            w=l.split()
            if len(w)<4 or base is None or not lo<=int(w[3],16)-base<hi: continue
            t=float(w[0][:-1]); k=next((i for i,x in enumerate(m) if t<x[0]),None)
            if k is not None: bins[k,int(t*10)][w[2].split('/')[1].split(',')[0]]+=int(w[1])
        for (k,_),c in bins.items():
            u=c['ex_ret_instr']/n
            if u>=5e6: T.setdefault((S[k],b),[]).append((c['cycles']/u,u,{e:c[e]/u for e in ('ls_stlf','ls_bad_status2.stli_other','ex_ret_brn_misp')}))
        print(b,r,[' '.join(x[1][1:4]) for x in m],flush=True); os.remove(f)
json.dump({' '.join(k):v for k,v in T.items()},open(O+'states.json','w'))
for (s,b),v in sorted(T.items()):
    h=collections.Counter(int(x[0]) for x in v); print(s,b,'tenths of a second by whole cycles a turn',sorted(h.items()))
    for name,z in (('fast, under 4',[x for x in v if x[0]<4]),('between',[x for x in v if 4<=x[0]<=7]),('slow, over 7',[x for x in v if x[0]>7])):
        if z: print('   ',name,len(z),'cycles a turn %.2f'%st.median(x[0] for x in z),{e:round(st.mean(x[2][e] for x in z),3) for e in z[0][2]})
