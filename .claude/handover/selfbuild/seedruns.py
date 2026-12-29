
# puckc seed --make by two compilers on one tree, in turn: python3 memrun.py <what> ; times of wait4, the peak is ru_maxrss
import os,sys,json,time,shutil,hashlib,statistics as st
W='/home/deck/Source/Puck/.worktrees/'; T=W+sys.argv[1]; P=dict(a.split('=',1) for a in sys.argv[3:]); C='/home/deck/Source/Puck/.worktrees/l136/out/bench/'+sys.argv[2]+'/'; os.makedirs(C,exist_ok=True)
ENV={k:v for k,v in os.environ.items() if not k.startswith('PUCK_')}
def run(v,mode,extra={},say=None):
    out='out/fresh'; shutil.rmtree(T+'/'+out,ignore_errors=True)
    env=dict(ENV,**extra); argv=[P[v],'seed','--make',out]
    if mode=='one': argv=['taskset','-c','4']+argv+['--cores','1']
    t=time.monotonic(); pid=os.fork()
    if pid==0:
        os.chdir(T); f=os.open(say or '/dev/null',os.O_WRONLY|os.O_CREAT|os.O_TRUNC,0o644); os.dup2(f,1); os.dup2(f,2); os.execvpe(argv[0],argv,env)
    time.sleep(2); ghz=int(open('/sys/devices/system/cpu/cpu4/cpufreq/scaling_cur_freq').read())/1e6
    _,s,u=os.wait4(pid,0); wall=time.monotonic()-t
    h=[hashlib.sha256(open(T+'/'+out+'/'+n,'rb').read()).hexdigest()[:12] for n in ('puckc','puckc.exe')]; shutil.rmtree(T+'/'+out)
    return dict(code=os.waitstatus_to_exitcode(s),wall=wall,user=u.ru_utime,sys=u.ru_stime,cpu=u.ru_utime+u.ru_stime,peak_mib=u.ru_maxrss/1024,minor=u.ru_minflt,major=u.ru_majflt,vol=u.ru_nvcsw,invol=u.ru_nivcsw,ghz=ghz,made=h)
if __name__=='__main__':
    R={}; V=list(P)
    print({v:hashlib.sha256(open(P[v],'rb').read()).hexdigest()[:12] for v in V},flush=True)
    for mode in ('one','all'):
        R[mode]={v:[] for v in V}
        for v in V: run(v,mode)
        for t in range(6):
            o=V[t%len(V):]+V[:t%len(V)]
            for v in (o if t<3 else o[::-1]): R[mode][v].append(run(v,mode))
            json.dump(R,open(C+'times.json','w'),indent=1)
        print('==',mode,'codes',{x['code'] for v in V for x in R[mode][v]},'made',{tuple(x['made']) for v in V for x in R[mode][v]})
        for k in ('cpu','user','sys','wall','peak_mib','minor'):
            a=sorted(x[k] for x in R[mode][V[0]])
            for v in V:
                b=sorted(x[k] for x in R[mode][v]); print('  %-9s %-5s %.5g (%.5g..%.5g) x%.4f %s'%(k,v,st.median(b),b[0],b[-1],st.median(b)/st.median(a),'CLEAR' if b[0]>a[-1] or b[-1]<a[0] else 'overlap'),flush=True)
    print(sys.argv[2]+' done')
