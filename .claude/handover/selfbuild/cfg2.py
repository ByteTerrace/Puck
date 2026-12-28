
import re,sys
sys.path.insert(0,'/home/deck/Source/Puck/out/bench/suite')
from place import f,loops,isn
def real(T,at,nx,h,j,e):
    # can the jump back at j be reached from the head h without leaving h..e?
    seen=set(); q=[h]
    while q:
        x=q.pop()
        if x in seen or not (h<=x<e) or x not in T: continue
        seen.add(x)
        if x==j: return True
        t=T[x]
        if re.match(r'(ret|ud)',t): continue
        m=re.match(r'j(\w+)\s+([0-9a-f]+) ',t)
        if m: q.append(int(m[2],16))
        if not re.match(r'jmp',t): q.append(nx.get(x,-1))
    return False
for i in ('upper','baseline'):
  P={}
  for v in tuple(sys.argv[1:]):
    b=f('/home/deck/Source/Puck/out/bench/suite/'+i+'-'+v); re_=[];fa=[]
    for k in b:
        ins=b[k][1]; at=[x for x,_ in ins]; T=dict(ins); nx=dict(zip(at,at[1:])); heads={}
        for x,t in ins:
            m=re.match(r'j\w+\s+([0-9a-f]+) ',t)
            if not m: continue
            h=int(m[1],16)
            if not (b[k][0]<=h<=x): continue
            e=nx.get(x,x+2)
            if e-h>64: continue
            r=real(T,at,nx,h,x,e); a,_=heads.get(h,(False,0)); heads[h]=(a or r,max(e-h,_) if r or not a else _)
        for h,(r,n) in heads.items():
            p=0; j=at.index(h)-1
            while j>=0 and isn(T[at[j]]): p+=at[j+1]-at[j]; j-=1
            (re_ if r else fa).append((k,at.index(h),h,n,p,h//64!=(h+n-1)//64, any(re.match('ud',T[x]) for x in at if h<=x<h+n)))
    P[v]=(re_,fa)
    print('==',i,v,'short heads: real loops',len(re_),'padded',sum(z[4]>0 for z in re_),'crossing a line',sum(z[5] for z in re_),'with a stop inside',sum(z[6] for z in re_),'| no loops',len(fa),'padded',sum(z[4]>0 for z in fa))
    print('   real loops that cross:',[(z[0],hex(z[2]),z[3],'stop inside' if z[6] else '') for z in re_ if z[5]])
    print('   no loop but padded:',[(z[0],hex(z[2]),z[4]) for z in fa if z[4]])
