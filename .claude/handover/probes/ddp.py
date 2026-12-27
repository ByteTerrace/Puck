import subprocess,re,time
from concurrent.futures import ThreadPoolExecutor
R='/home/deck/Source/Puck/.worktrees/c3/'
import os
def ok(t,k):
    f=f'p{k}.puck'; open(f,'w').write(t)
    r=subprocess.run([R+'out/both/polish',f],capture_output=True,text=True).stdout
    if 'X004' not in r: return False
    o=subprocess.run([R+'bootstrap/seed/puckc','check',f],capture_output=True,text=True,env={**os.environ,'PUCK_CORES':'1'}); return 'All checks passed' in o.stdout+o.stderr
t=open('/home/deck/Source/Puck/.worktrees/c3/../check-4070/out/drawn/t4/turns-8101/t3188.puck').read(); i=t.index('\nexample {\n')+11; E=t[i:t.rindex('}')].rstrip('\n').split('\n'); B=[e for e in E if ok(t[:i]+e+'\n}\n',0)]; print(len(E),len(B)); t=t[:i]+B[0]+'\n}\n'
end=time.time()+220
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
    for k in range(10): # drop a member everywhere
        x=re.sub(rf',? ?\bm{k} = [0-9a-zA-Z]+','',t); x=re.sub(rf'\bm{k}: u64 ?','',x); x='\n'.join(l for l in x.split('\n') if f'.m{k}' not in l); x=x.replace('S0(, ','S0('); yield x
    for m in ('d','k','c','is0','is1','v0_in','v1_in','v2_in','v3_in'):
        x=re.sub(rf', {m}: (u32 in 0\.\.4|S0|bool)','',t); x=re.sub(rf', {m} = (S0\([^)]*\)|\w+)','',x); yield x
        x=re.sub(rf'\({m}: S0, ','(',t); x=re.sub(rf'\({m} = (S0\([^)]*\)|\w+), ','(',x); yield x
    for m in re.finditer(r'pass0\(a = (\w+), b = \w+, times = 2\)',t): yield t[:m.start()]+m[1]+t[m.end():]
    for m in re.finditer(r'if (\w+) then (\w+) else (\w+)',t): yield t[:m.start()]+m[2]+t[m.end():]; yield t[:m.start()]+m[3]+t[m.end():]
    for m in re.finditer(r'0x[0-9A-F]+',t): yield t[:m.start()]+'2'+t[m.end():]; yield t.replace(m[0],'3')
    for m in re.finditer(r'\bm\d = 1\b',t): yield t[:m.end()-1]+'0'+t[m.end():]
    yield t.replace('0..4 {','0..2 {'); yield t.replace('0..4 {','0..3 {')
    yield t.replace('  var bad: u32 = 0\n','').replace('  if v4[0].m9 != is4_0.m9 { bad = bad | 16 }\n','').replace('return wrap(bad * 256 + u)','return if v4[0].m9 == is4_0.m9 then 0 else 1')
print(ok(t,0))
with ThreadPoolExecutor(7) as ex:
    ch=True
    while ch and time.time()<end:
        ch=False; c=sorted(set(cands(t)),key=len); 
        for a in range(0,len(c),7):
            if time.time()>end: break
            r=list(ex.map(lambda p:ok(p[1],p[0]),enumerate(c[a:a+7])))
            if True in r: t=c[a+r.index(True)]; ch=True; break
open('minp.puck','w').write(t); print('done' if not ch else 'time up',len(t)); print(t)
