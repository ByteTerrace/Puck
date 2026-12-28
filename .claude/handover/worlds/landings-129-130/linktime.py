# The suite linked by several compilers in turn on thread 2 of one core, from the tree in the working directory: python3 linktime.py <rounds> <name=puckc>...
import os,statistics as s,subprocess,sys
n=int(sys.argv[1]); P=dict(a.split('=') for a in sys.argv[2:]); T={k:[] for k in P}; M={k:[] for k in P}
E={k:v for k,v in os.environ.items() if not k.startswith('PUCK_')}|{'PUCK_CORES':'1'}
for i in range(n+1):
    for k in (list(P) if i%2 else list(P)[::-1]):
        q=subprocess.Popen(['taskset','-c','2',P[k],'link','tests/rivals/puck/rivals.puck','--platform','linux','--isa','baseline','--out-file','/home/deck/Source/Puck/out/bench/l129/linktime.out'],env=E,stdout=subprocess.DEVNULL)
        _,c,u=os.wait4(q.pid,0); assert c==0
        if i: T[k].append(u.ru_utime+u.ru_stime); M[k].append(u.ru_maxrss/1024)
for k in P: print(k,'processor %.3f [%.3f-%.3f] s, peak %.0f MiB'%(s.median(T[k]),min(T[k]),max(T[k]),s.median(M[k])))
