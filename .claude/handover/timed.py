import os,sys,time
# timed.py <label> <words>: runs the words on processor thread 2 and says wall, user, system and peak memory.
a=time.time(); p=os.fork()
if p==0:
    os.sched_setaffinity(0,{2}) if os.environ.get('ONE') else None
    f=os.open('out/counts/timed.txt',os.O_WRONLY|os.O_CREAT|os.O_TRUNC); os.dup2(f,1); os.dup2(f,2); os.execv(sys.argv[2],sys.argv[2:])
_,s,r=os.wait4(p,0)
print('%s: exit %d, %.2f s wall, %.2f user, %.2f system, %d MB'%(sys.argv[1],os.waitstatus_to_exitcode(s),time.time()-a,r.ru_utime,r.ru_stime,r.ru_maxrss/1024),flush=True)
