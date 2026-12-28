
# puckc seed --make by two compilers on one tree, in turn: python3 memrun.py <what> ; times of wait4, the peak is ru_maxrss
import os,sys,json,time,shutil,hashlib,statistics as st
W='/home/deck/Source/Puck/.worktrees/'; T=W+'l116'; P={'A':T+'/out/A/puckc','B':W+'mem/out/B/puckc'}; C='/home/deck/Source/Puck/out/bench/mem/'; os.makedirs(C,exist_ok=True)
ENV={k:v for k,v in os.environ.items() if not k.startswith('PUCK_')}
def run(v,mode,extra={},say=None):
    out='out/fresh'; shutil.rmtree(T+'/'+out,ignore_errors=True)
    env=dict(ENV,**extra); argv=[P[v],'seed','--make',out]
    if mode=='one': env['PUCK_CORES']='1'; argv=['taskset','-c','4']+argv
    t=time.monotonic(); pid=os.fork()
    if pid==0:
        os.chdir(T); f=os.open(say or '/dev/null',os.O_WRONLY|os.O_CREAT|os.O_TRUNC,0o644); os.dup2(f,1); os.dup2(f,2); os.execvpe(argv[0],argv,env)
    time.sleep(2); ghz=int(open('/sys/devices/system/cpu/cpu4/cpufreq/scaling_cur_freq').read())/1e6
    _,s,u=os.wait4(pid,0); wall=time.monotonic()-t
    h=[hashlib.sha256(open(T+'/'+out+'/'+n,'rb').read()).hexdigest()[:12] for n in ('puckc','puckc.exe')]; shutil.rmtree(T+'/'+out)
    return dict(code=os.waitstatus_to_exitcode(s),wall=wall,user=u.ru_utime,sys=u.ru_stime,cpu=u.ru_utime+u.ru_stime,peak_mib=u.ru_maxrss/1024,minor=u.ru_minflt,major=u.ru_majflt,vol=u.ru_nvcsw,invol=u.ru_nivcsw,ghz=ghz,made=h)
if __name__=='__main__':
    R={}
    for mode in ('one','all'):
        R[mode]={'A':[],'B':[]}
        for v in 'AB': run(v,mode)   # not counted: the files come into the page cache
        for t in range(6):
            for v in ('AB' if t<3 else 'BA'): R[mode][v].append(run(v,mode))
            json.dump(R,open(C+'times.json','w'),indent=1)
        print('==',mode,'codes',{x['code'] for v in 'AB' for x in R[mode][v]},'made',{tuple(x['made']) for v in 'AB' for x in R[mode][v]},'clock',min(x['ghz'] for v in 'AB' for x in R[mode][v]),max(x['ghz'] for v in 'AB' for x in R[mode][v]))
        for k in ('cpu','user','sys','wall','peak_mib','minor','major','vol','invol'):
            a,b=(sorted(x[k] for x in R[mode][v]) for v in 'AB'); ma,mb=st.median(a),st.median(b)
            print('  %-9s A %.5g (%.5g..%.5g)  B %.5g (%.5g..%.5g)  x%.3f  %s'%(k,ma,a[0],a[-1],mb,b[0],b[-1],mb/ma if ma else 0,'CLEAR' if b[0]>a[-1] or b[-1]<a[0] else 'overlap'),flush=True)
    for mode in ('one','all'):
        for v in 'AB': run(v,mode,{'PUCK_MEMORY':'1'},C+'memory-'+mode+'-'+v+'.txt')
    print('mem done')
