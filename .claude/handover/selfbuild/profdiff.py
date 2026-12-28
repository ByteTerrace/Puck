
import subprocess,re
import sys
C='/home/deck/Source/Puck/out/bench/prof/rec-'
def g(c):
    r={}
    for l in subprocess.run(['perf','report','-i',C+c,'--stdio','-F','period,symbol','--percent-limit','0'],capture_output=True,text=True).stdout.splitlines():
        m=re.match(r'\s*(\d+)\s+\[(.)\] (.*)',l)
        if m: k=re.sub(r"'.*",'',m[3].strip()); r[k]=r.get(k,0)+int(m[1])
    return r
a,b=g(sys.argv[1]),g(sys.argv[2]); A,B=sum(a.values()),sum(b.values()); print('cycles',A,B,B/A)
d=sorted(((b.get(k,0)-a.get(k,0),k) for k in set(a)|set(b)),key=lambda x:-abs(x[0]))
for x,k in d[:40]: print('%+.3f%% %s %.3f%% -> %.3f%%'%(100*x/A,k,100*a.get(k,0)/A,100*b.get(k,0)/A))
print('sum of gains over 0.02%%: %.2f%%, of losses %.2f%%'%(100*sum(x for x,_ in d if x<-A*2e-4)/A,100*sum(x for x,_ in d if x>A*2e-4)/A))
