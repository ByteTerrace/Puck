# each step of the validation of a landing alone, with an empty cache, on all cores: wall, processor time, most memory
import os,sys,time,json,shutil,signal
T='/home/deck/Source/Puck/.worktrees/l136'; D='/home/deck/Source/Puck/.worktrees/l136/out/bench/steps/'; os.makedirs(D,exist_ok=True)
P='bootstrap/seed/puckc'; ENV={k:v for k,v in os.environ.items() if not k.startswith('PUCK_')}
S=json.load(open(D+'steps.json')); out=json.load(open(D+'times.json')) if os.path.exists(D+'times.json') else {}
for name,args,limit in S:
    if name in out: continue
    c='out/steps-cache'; shutil.rmtree(T+'/'+c,ignore_errors=True)
    t=time.monotonic(); pid=os.fork()
    if pid==0:
        os.chdir(T); os.setsid(); f=os.open(D+name+'.txt',os.O_WRONLY|os.O_CREAT|os.O_TRUNC,0o644); os.dup2(f,1); os.dup2(f,2); os.execvpe(P,[P]+args+['--cache-at',c],ENV)
    cut=False
    while True:
        p,s,u=os.wait4(pid,os.WNOHANG)
        if p: break
        if time.monotonic()-t>limit and not cut: cut=True; os.killpg(pid,signal.SIGKILL)
        time.sleep(0.01)
    out[name]=dict(args=args,code=os.waitstatus_to_exitcode(s),cut=cut,wall=time.monotonic()-t,cpu=u.ru_utime+u.ru_stime,mib=u.ru_maxrss/1024)
    json.dump(out,open(D+'times.json','w'),indent=1); print(name,{k:(round(v,2) if isinstance(v,float) else v) for k,v in out[name].items() if k!='args'},flush=True)
shutil.rmtree(T+'/out/steps-cache',ignore_errors=True); print('steps done')
