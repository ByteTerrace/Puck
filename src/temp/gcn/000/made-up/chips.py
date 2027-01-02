# chips.py <seed> <count> <details of the port> <words of the original>: what the graphics chip makes of the lists and the
# pictures of made-up models, worked out from what they were made of, against what the port has read out of their files.
# The joints are those of the original. A place may differ by a few of the last of its 24 bits, for nobody knows how the
# chip rounds there.
import sys,struct,math
import models
seed,count=int(sys.argv[1]),int(sys.argv[2]); S=models.specs(seed,count)
D=open(sys.argv[3],'rb').read()+bytes(400000); W=struct.unpack(f'<{len(D)//4}I',D[:len(D)//4*4]); at=0
def take(n=1):
    global at
    v=W[at:at+n]; at+=n; return v
f=lambda w:struct.unpack('<f',struct.pack('<I',w))[0]; b=lambda x:struct.unpack('<I',struct.pack('<f',x))[0]
frames=[]; cur=None
for l in open(sys.argv[4]):
    l=l.strip()
    if l==str(len(frames)) and len(l)<8: cur=[]; frames.append(cur)
    elif l.startswith('joints'): cur=None
    elif cur is not None and len(l)==8: cur.append(f(int(l,16)))
from chips_pictures import *
def digest(c):
    d=2166136261
    for p in c: d=((d^(p[0]|p[1]<<8|p[2]<<16|p[3]<<24))*16777619)&0xffffffff
    return d
corners=off=bad=pics=badpics=0; worst=0
def wrong(*a):
    global bad
    bad+=1
    if bad<6: print('model',n,*a)
for n,s in enumerate(S):
    fault,runs=take(2); M=frames[n]
    order=[]; mat=0
    for k,v in s['tree']:
        if k==0x11: mat=v
        if k==0x12: order.append((v,mat))
    want=[]
    for sh,mt in order:
        q=s['shapes'][sh]; slots=[0]*10; tri=[]
        for sl,prims in q['parts']:
            for i,x in enumerate(sl):
                if x!=0xffff: slots[i]=x
            for op,cs in prims:
                c=[]
                for raw in cs:
                    r=dict(zip([w for w,_ in q['columns']],raw)); c.append((slots[r.get(0,0)//3],r))
                k=op&0xf8
                if k==0x80: ix=[j for i in range(0,len(c)-3,4) for j in(i,i+1,i+2,i,i+2,i+3)]
                elif k==0x90: ix=range(len(c)//3*3)
                elif k==0x98: ix=[j for i in range(len(c)-2) for j in((i,i+1,i+2) if i%2==0 else (i+1,i,i+2))]
                else: ix=[j for i in range(1,len(c)-1) for j in(0,i,i+1)]
                tri+=[c[i] for i in ix]
        if tri: want.append((mt,tri))
    if runs!=len(want): wrong('runs',runs,len(want)); break
    for mt,tri in want:
        look,cnt=take(2)
        if (look,cnt)!=(mt,len(tri)): wrong('run',look,cnt,mt,len(tri)); sys.exit(1)
        for j,r in tri:
            c=take(16); corners+=1; A=s['arrays']; F=M[12*j:12*j+12]
            cn,k,sh,l=A[9]; p=[x/(1 if k==4 else 1<<sh) for x in l[r[9]]]
            cn,k,sh,l=A[10]; q=[x/(1 if k==4 else 1<<sh) for x in l[r[10]]]
            P=[sum(F[4*i+a]*p[a] for a in range(3))+F[4*i+3] for i in range(3)]; R=[F[4*i:4*i+3] for i in range(3)]; X=lambda u,v:[u[1]*v[2]-u[2]*v[1],u[2]*v[0]-u[0]*v[2],u[0]*v[1]-u[1]*v[0]]; K=[X(R[1],R[2]),X(R[2],R[0]),X(R[0],R[1])]; det=sum(x*y for x,y in zip(R[0],K[0])); N=[sum(x*y for x,y in zip(k,q))*(1 if det>0 else -1) for k in K]; m=math.sqrt(sum(x*x for x in N)) or 1
            size=[sum(abs(F[4*i+a]*p[a]) for a in range(3))+abs(F[4*i+3])+1e-9 for i in range(3)]
            e=max(abs(f(c[i])-P[i])/size[i] for i in range(3)); ne=max(abs(f(c[3+i])-N[i]/m) for i in range(3)); worst=max(worst,e,ne if m>1e-3 else 0)
            if e>1e-6 or (ne>2e-5 and m>1e-3): wrong('corner',e,ne,m)
            for i,w in enumerate((11,12)):
                x=ink(A[w][3][r[w]],A[w][1]) if w in r else [255]*4
                if c[6+i]!=x[0]|x[1]<<8|x[2]<<16|x[3]<<24: wrong('ink',w,hex(c[6+i]),x)
            for i in range(4):
                x=[0,0]
                if 13+i in r: cn,k,sh,l=A[13+i]; x=[y/(1 if k==4 else 1<<sh) for y in l[r[13+i]]]+[0]
                if [f(w) for w in c[8+2*i:10+2*i]]!=x[:2]: wrong('place',i,[f(w) for w in c[8+2*i:10+2*i]],x)
    looks,=take(); nums=[take(8) for _ in range(looks)]; pc,=take(); P=[take(3) for _ in range(pc)]; T=s['texs']
    for m,row in zip(s['mats'],nums):
        for i in range(8):
            t=m['texs'][i] if i<len(m['texs']) else None
            if t is None:
                if row[i]!=0xffff: wrong('no picture',row[i])
                continue
            pics+=1; t=T[t]; d,size,how=P[row[i]] if row[i]<pc else (0,0,0)
            if not hasattr(t,'sum'): t.sum=digest(picture(t))
            if (d,size,how)!=(t.sum,t.w|t.h<<16,t.levels|t.wrap[0]<<8|t.wrap[1]<<16|t.smooth<<24): badpics+=1; wrong('picture',t.name,t.form,t.w,t.h,hex(d),hex(t.sum),hex(how))
print(len(S),'models,',corners,'corners,',pics,'pictures,',bad,'wrong, at most',worst,'apart, words left',len(W)-at if 0 else '')
