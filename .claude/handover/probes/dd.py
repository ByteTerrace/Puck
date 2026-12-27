import subprocess,re,time
from concurrent.futures import ThreadPoolExecutor
R='/home/deck/Source/Puck/.worktrees/c4/'
import os
def ok(t,k):
    f=f't{k}.puck'; open(f,'w').write(t)
    r=subprocess.run([R+'out/both/plain',f],capture_output=True,text=True).stdout
    if 'X004' not in r: return False
    o=subprocess.run([R+'bootstrap/seed/puckc','check',f],capture_output=True,text=True,env={**os.environ,'PUCK_CORES':'1'}); return 'All checks passed' in o.stdout+o.stderr
t=open('/home/deck/Source/Puck/.worktrees/check-4070/out/drawn/turns/turns-6053/t1523.puck').read()
end=time.time()+250
def cands(t):
    L=t.split('\n')
    for i in range(len(L)):
        d=0
        for j in range(i,min(len(L),i+30)):
            d+=L[j].count('{')-L[j].count('}')
            if d<0: break
            if d==0: yield '\n'.join(L[:i]+L[j+1:])
        if re.match(r'\s*(if|for) .*\{$',L[i]):
            d=0
            for j in range(i,len(L)):
                d+=L[j].count('{')-L[j].count('}')
                if L[j].strip()=='} else {' and d==1: 
                    e=j
                    dd=0
                    for m in range(j,len(L)):
                        dd+=L[m].count('{')-(L[m].count('}') if m>j else 0)
                        if dd==0: break
                    yield '\n'.join(L[:i]+L[i+1:j]+L[m+1:]); yield '\n'.join(L[:i]+L[j+1:m]+L[m+1:]); break
                if d==0: yield '\n'.join(L[:i]+L[i+1:j]+L[j+1:]); break
    for k in range(8): # drop a member everywhere
        x=re.sub(rf',? ?\bm{k} = [0-9a-zA-Z]+','',t); x=re.sub(rf'\bm{k}: u64 ?','',x); x='\n'.join(l for l in x.split('\n') if f'.m{k}' not in l); x=x.replace('S0(, ','S0('); yield x
    for m in re.finditer(r' 0x[0-9A-F]+| (v\d|v4\[0\]) (?==)',t): pass
i=t.index('\nexample {\n')+11; E=t[i:t.rindex('}')].rstrip('\n').split('\n'); print(len(E),'lines')
bad=[e for e in E if ok(t[:i]+e+'\n}\n',0)]; print(len(bad),'wrong'); t=t[:i]+bad[0]+'\n}\n'
with ThreadPoolExecutor(5) as ex:
    ch=True
    while ch and time.time()<end:
        ch=False; c=sorted(set(cands(t)),key=len); 
        for a in range(0,len(c),5):
            if time.time()>end: break
            r=list(ex.map(lambda p:ok(p[1],p[0]),enumerate(c[a:a+5])))
            if True in r: t=c[a+r.index(True)]; ch=True; break
open('min.puck','w').write(t); print('done' if not ch else 'time up',len(t)); print(t)
