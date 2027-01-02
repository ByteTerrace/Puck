# cards.py make <kind> <seed> <out> | cards.py hold <kind> <seed> <picture>: a made-up model of many small squares, each with a material of its
# own, and what the graphics chip makes of the middle of each, worked out here on its own, against the viewer's picture.
# steps: the sixteen steps with any setting; places: pictures at all sizes, edges and turns, without levels; lamps: light.
import sys,random,struct,math
from bmd import *
import chips_pictures as CP
NX,NY=18,10; GAP=12; HALF=5
what,kind,seed=sys.argv[1],sys.argv[2],int(sys.argv[3]); R=random.Random(seed*7+len(kind))
f32=lambda x:struct.unpack('f',struct.pack('f',x))[0]
col=lambda:tuple(R.choice([0,255,128,R.randrange(256),R.randrange(256),R.randrange(256)]) for _ in range(4))
texs=[]; cells=[]
if kind=='places':
    for i in range(8):
        form=[0,1,2,3,4,5,6,14][i]; w,h=R.choice([8,16,32]),R.choice([8,16,32]); fr=R.uniform(.4,.9); ph=[R.uniform(0,6) for _ in range(4)]
        texs.append(Tex(f't{i}',form,w,h,px(form,w,h,lambda x,y:tuple(int(127+127*math.sin(ph[k]+x*fr*(k+1)*.4+y*fr*.5*(3-k))) for k in range(3))+(255,)),wrap=(R.randrange(3),R.randrange(3)),smooth=R.choice([1,1,0])))
else:
    for i in range(8): c=col(); texs.append(Tex(f't{i}',6,8,8,px(6,8,8,lambda x,y:c)))
def steps():
    st=[]
    for _ in range(R.randrange(1,17)):
        op=lambda:R.choice([0,0,0,1,1,8,9,10,11,12,13,14,15])
        st.append(stage(tuple(R.randrange(16) for _ in range(4)),op(),R.randrange(3),R.randrange(4),R.randrange(2),R.randrange(4),tuple(R.randrange(8) for _ in range(4)),op(),R.randrange(3),R.randrange(4),R.randrange(2),R.randrange(4),
          order=(R.choice([0,0,0,255]),R.choice([*range(8),255]),R.choice([4,5,4,5,255])),kc=R.choice([*range(8),*range(12,32)]),ka=R.choice([*range(8),*range(16,32)]),swap=(R.randrange(4),R.randrange(4))))
    return st
for n in range(NX*NY):
    if kind=='steps':
        m=material(cull=0,inks=[None,None],lights=[(0,1,0,2,2,0)]*4,nlights=2,gens=[(1,4,60)],texs=list(range(8)),konst=[col() for _ in range(4)],regs=[tuple(R.randrange(-1024,1024) for _ in range(4)) for _ in range(4)],stages=steps(),
          tables=[tuple(R.randrange(4) for _ in range(4)) for _ in range(4)],test=(R.randrange(1,8),R.randrange(256),R.randrange(4),R.randrange(1,8),R.randrange(256)) if R.random()<.5 else None)
        # A cut at the end, for the card shows eight bits.
        cells.append((m,[col(),col()],None,None))
    elif kind=='places':
        fr=texmtx(1,0,(.5,.5,0),(f32(R.uniform(.3,2)),f32(R.uniform(.3,2))),R.randrange(65536),(f32(R.uniform(-2,2)),f32(R.uniform(-2,2)))) if R.random()<.7 else None
        m=material(cull=0,inks=[(255,)*4,None],lights=[(0,0,0,2,2,0)]*4,gens=[(1,4,0x1e if fr else 60)],frames=[fr] if fr else [],texs=[R.randrange(8)],stages=[stage((15,15,15,8),order=(0,0,4))])
        a=R.uniform(0,6.28); s=R.uniform(.1,.9); u0,v0=R.uniform(-3,3),R.uniform(-3,3)
        cells.append((m,[(255,)*4]*2,[(f32(u0+s*(x*math.cos(a)-y*math.sin(a))),f32(v0+s*(x*math.sin(a)+y*math.cos(a)))) for x,y in((-1,-1),(1,-1),(1,1),(-1,1))],None))
    else:
        ch=lambda:(R.choice([1,1,1,0]),R.randrange(2),R.choice([1,2,3,0x80,0x83,255]),R.randrange(3),R.randrange(3),R.choice([0,0,1]))
        m=material(cull=0,inks=[col(),col()],lights=[ch() for _ in range(4)],nlights=2,gens=[],texs=[],stages=[stage((15,15,15,10),order=(255,255,R.choice([4,5])))],regs=[])
        a,b=R.uniform(0,6.28),R.uniform(-1,1); c=math.sqrt(1-b*b); cells.append((m,[col(),col()],None,(f32(math.cos(a)*c),f32(b),f32(math.sin(a)*c))))
def centre(n): return ((n%NX-(NX-1)/2)*GAP,(n//NX-(NY-1)/2)*GAP)
LAMP=dict(far=90.0,main=(250,200,150,255),cut=48.0,sub=(60,120,200,255),cut2=75.0,shine=(200,255,180,255),amb=(40,30,50,255))
if what=='make':
    pos=[];nrm=[];c0=[];c1=[];uv=[];shapes=[];tree=[(0x10,0),(1,0)]
    for n,(m,inks,on,nn) in enumerate(cells):
        x,z=centre(n); i=len(pos); pos+=[(x-HALF,0,z-HALF),(x+HALF,0,z-HALF),(x+HALF,0,z+HALF),(x-HALF,0,z+HALF)]; nrm.append(nn or (0,1,0)); c0.append(inks[0]); c1.append(inks[1]); uv+=on or [(.3,.3)]*4
        shapes.append(dict(kind=0,columns=[(9,3),(10,3),(11,3),(12,3),(13,3)],parts=[([0],[(0x80,[[i+k,n,n,n,i+k] for k in range(4)])])])); tree+=[(0x11,n),(1,0),(0x12,n),(2,0)]
    tree+=[(2,0)]
    b=model([joint()],tree,{9:(1,4,0,pos),10:(0,4,0,nrm),11:(1,5,0,c0),12:(1,5,0,c1),13:(1,4,0,uv)},shapes,[c[0] for c in cells],texs,E='>')
    open(sys.argv[4],'wb').write(b)
    par=lambda d:'{\n'+''.join(f'{{{k}}} 4 {v}\n' for k,v in d)+'{_eof}\n}\n'; ink=lambda c:par([(f'u80{i}',v) for i,v in enumerate(c)]); num=lambda *v:par([(f'f00{i}',x) for i,x in enumerate(v)])
    L=LAMP; open(sys.argv[4]+'.ini','w').write('{0001}\n1\n'+num(L['far'])+ink(L['main'])+num(L['cut'])+ink(L['sub'])+num(L['cut2'])+ink(L['shine'])+ink(L['amb'])+ink((0,0,0,0))+num(1e3,2e3)+ink((0,0,0,0)))
    sys.exit()
# ---- The camera of the viewer
from PIL import Image
im=Image.open(sys.argv[4]).convert('RGB'); W,H=im.size
lo=[centre(0)[i]-HALF for i in(0,1)]; hi=[centre(NX*NY-1)[i]+HALF for i in(0,1)]; wide,deep=hi[0]-lo[0],hi[1]-lo[1]
far=max(wide*.62,deep*1.05)+120; eye=(0,far,far*.42); unit=lambda v:[x/math.sqrt(sum(y*y for y in v)) for x in v]; dot=lambda a,b:sum(x*y for x,y in zip(a,b)); X=lambda u,v:[u[1]*v[2]-u[2]*v[1],u[2]*v[0]-u[0]*v[2],u[0]*v[1]-u[1]*v[0]]
ahead=unit([-e for e in eye]); right=unit(X(ahead,[0,1,0])); up=X(right,ahead); OPEN=.4663
def pixel(p):
    d=[a-b for a,b in zip(p,eye)]; w=dot(d,ahead); return ((dot(d,right)/w/OPEN*H/W+1)*W/2,(1-dot(d,up)/w/OPEN)*H/2)
def ground(px_,py):
    """Where the ray through the middle of a pixel meets the ground."""
    a=((px_+.5)/W*2-1)*OPEN*W/H; b=(1-(py+.5)/H*2)*OPEN; d=[ahead[i]+right[i]*a+up[i]*b for i in range(3)]; t=-eye[1]/d[1]; return [eye[i]+d[i]*t for i in range(3)]
# ---- The chip
def steadies(m,k):
    if k<8: return [255*(8-k)//8]*4
    c=m['konst'][k&3]
    return list(c) if k<16 else [c[(k-16)//4]]*4
def run(m,light,tex):
    """All steps of a material, by the description of the chip's own registers."""
    regs=[list(m['regs'][3] or (0,)*4) if len(m['regs'])>3 else [0]*4]+[list(m['regs'][i] or (0,)*4) if len(m['regs'])>i else [0]*4 for i in range(3)]
    for s in m['stages']:
        g,t,ch=s['order']; sw=s['swap'] or (0,0); tab=lambda i:(m['tables'][i] if len(m['tables'])>i else None) or (0,1,2,3)
        T=tex(t,g) if t<8 and g<8 else [255]*4; T=[T[i] for i in tab(sw[1])]
        L={4:light[0],5:light[1]}.get(ch,[0]*4); L=[L[i] for i in tab(sw[0])]
        kc=steadies(m,s['kc'] if s['kc'] is not None else 12); ka=steadies(m,s['ka'] if s['ka'] is not None else 28)[3]
        def cs(i,q):
            if i<8: r=regs[i//2]; return r[3] if i%2 else r[q]
            return [T[q],T[3],L[q],L[3],255,128,kc[q],0][i-8]
        def as_(i): return [regs[0][3],regs[1][3],regs[2][3],regs[3][3],T[3],L[3],ka,0][i]
        def one(src,op,bias,scale,cut,a_,b_,c_,d_,all_):
            a,b,c=a_&255,b_&255,c_&255
            if op<8:
                c+=c>>7; lerp=a*(256-c)+b*c; sh={0:0,1:1,2:2,3:0}[scale]
                lerp=(lerp<<sh)+(0 if scale==3 else 127 if op&1 else 128); lerp>>=8; lerp=-lerp if op&1 else lerp
                v=((d_+{0:0,1:128,2:-128}[bias])<<sh)+lerp
                if scale==3: v>>=1
            else:
                v=d_+(c if all_() else 0)
            return max(0,min(255,v)) if cut else max(-1024,min(1023,v))
        C=s['c']; A=s['a']; new=[]
        for q in range(3):
            v=[cs(C[i],q) for i in range(4)]
            def told(op=C[4]):
                w=(op-8)//2; a=[cs(C[0],i)&255 for i in range(3)]; b=[cs(C[1],i)&255 for i in range(3)]
                n=1 if w==0 else 2 if w==1 else 3; x=sum(a[i]<<8*i for i in range(n)); y=sum(b[i]<<8*i for i in range(n))
                if w==3: x,y=a[q],b[q]
                return x==y if op&1 else x>y
            new.append(one(C,C[4],C[5],C[6],C[7],*v,told))
        va=[as_(A[i]) for i in range(4)]
        def tolda(op=A[4]):
            w=(op-8)//2; a=[cs(C[0],i)&255 for i in range(3)]; b=[cs(C[1],i)&255 for i in range(3)]
            n=1 if w==0 else 2 if w==1 else 3; x=sum(a[i]<<8*i for i in range(n)); y=sum(b[i]<<8*i for i in range(n))
            if w==3: x,y=va[0]&255,va[1]&255
            return x==y if op&1 else x>y
        al=one(A,A[4],A[5],A[6],A[7],*va,tolda)
        regs[C[8]][:3]=new; regs[A[8]][3]=al
    return [x&255 for x in regs[0]]
def passes(k,v,r): return [False,v<r,v==r,v<=r,v>r,v!=r,v>=r,True][k]
def lights(m,inks,nn,p):
    out=[]; eyeward=[-x for x in ahead]
    for c in range(2):
        own=[x/255 for x in inks[c]]; reg=[x/255 for x in (m['inks'][c] or (255,)*4)]; amb0=[x/255 for x in LAMP['amb']] if c==0 else [0]*4; res=[]
        for part in range(2):
            on,ms,mask,df,at,asrc=m['lights'][c*2+part]; mat=own if ms else reg
            if not on: res.append(mat); continue
            s=list(own if asrc else amb0)
            for bit,ink,y,cut in((0,LAMP['main'],1,LAMP['cut']),(1,LAMP['sub'],-1,LAMP['cut2']),(7,LAMP['shine'],0,0)):
                if not mask>>bit&1: continue
                # The lamps hang over and under where the camera looks.
                toward=unit([-p[0],y*LAMP['far'],-p[2]]) if y else [0,1,0]; att=1
                if at==1:
                    if y:
                        cr=math.cos(math.radians(cut)); co=max(0,toward[1]*y); att=max(0,co*(co-cr)/(1-cr))
                    else: continue_=True; att=None
                if at==0:
                    half=unit([a+b for a,b in zip(toward,eyeward)]); k=max(0,dot(nn,half)) if dot(nn,toward)>=0 else 0
                    if y: att=None
                    else: att=k*k/(20-19*k*k)
                if att is None: return None
                d=1 if at==0 or df==0 else dot(nn,toward) if df==1 else max(0,dot(nn,toward))
                s=[a+b/255*att*d for a,b in zip(s,ink)]
            res.append([a*max(0,min(1,b)) for a,b in zip(mat,s)])
        out.append(res[0][:3]+[res[1][3]])
    return out
def sample(t,u,v):
    if not hasattr(t,'rows'): t.rows=CP.picture(t)
    w,h=t.w,t.h
    def at(i,n,k):
        if k==0: return max(0,min(n-1,i))
        if k==1: return i%n
        i%=2*n; return i if i<n else 2*n-1-i
    g=lambda x,y:t.rows[at(y,h,t.wrap[1])*w+at(x,w,t.wrap[0])]
    if not t.smooth: return g(math.floor(u*w),math.floor(v*h))
    x,y=u*w-.5,v*h-.5; i,j=math.floor(x),math.floor(y); s,q=x-i,y-j
    return [a*(1-s)*(1-q)+b*s*(1-q)+c*(1-s)*q+d*s*q for a,b,c,d in zip(g(i,j),g(i+1,j),g(i,j+1),g(i+1,j+1))]
bad=seen=gone=skipped=0; worst=0
BACK=im.getpixel((2,2))
for n,(m,inks,on,nn) in enumerate(cells):
    x,z=centre(n); px_,py=[int(v) for v in pixel((x+1.3,0,z+.7))]; got=im.getpixel((px_,py)); p=ground(px_,py)
    if kind=='lamps':
        # Light is worked out at the corners and goes straight on between them.
        s,q=(p[0]-x+HALF)/(2*HALF),(p[2]-z+HALF)/(2*HALF); k=[lights(m,inks,nn,c) for c in((x-HALF,0,z-HALF),(x+HALF,0,z-HALF),(x+HALF,0,z+HALF),(x-HALF,0,z+HALF))]
        if None in k: skipped+=1; continue
        w=(1-s,s-q,q,0) if s>=q else (1-q,0,s,q-s); li=[[sum(w[c]*k[c][ch][i] for c in range(4))*255 for i in range(4)] for ch in range(2)]
        want=li[m['stages'][0]['order'][2]-4]; near=2
    else:
        li=[list(c) for c in inks]
        def tex(t,g):
            T=texs[m['texs'][t]]
            if kind=='steps': return CP.picture(T)[0]
            s,q=(p[0]-x+HALF)/(2*HALF),(p[2]-z+HALF)/(2*HALF); a,b,c,d=on
            u,v=[a[i]+(b[i]-a[i])*s+(c[i]-b[i])*q if s>=q else a[i]+(d[i]-a[i])*q+(c[i]-d[i])*s for i in(0,1)]
            if m['frames']:
                F=m['frames'][0]; r=(F[4]>>5)/2048*2*math.pi; co,si=math.cos(r),math.sin(r); sx,sy=F[3]; cx,cy=F[2][:2]
                u,v=sx*co*u-sx*si*v+(-sx*co*cx+sx*si*cy)+cx+F[5][0],sy*si*u+sy*co*v+(-sy*si*cx-sy*co*cy)+cy+F[5][1]
            return sample(T,u,v)
        if kind=='places':
            want=tex(0,0); near=3
            # Beside the edge of a texel the last bit of a place says which of the two it is.
            _P=p; T=texs[m['texs'][0]]
            if not T.smooth:
                for dx,dz in((.01,0),(-.01,0),(0,.01),(0,-.01)):
                    p=[_P[0]+dx,0,_P[2]+dz]; o=tex(0,0)
                    if max(abs(a-b) for a,b in zip(got,o))<max(abs(a-b) for a,b in zip(got,want)): want=o
        else:
            want=run(m,li,tex); near=1; t=m['test'] or (7,0,0,7,0); a,b=passes(t[0],want[3],t[1]),passes(t[3],want[3],t[4])
            if not [a and b,a or b,a!=b,a==b][t[2]]: want=list(BACK); gone+=1
    seen+=1; e=max(abs(a-b) for a,b in zip(got,want)); worst=max(worst,e)
    if e>near:
        bad+=1
        if bad<6: print('square',n,'seen',got,'wanted',[round(v,1) for v in want[:3]],len(m['stages']),'steps')
print(kind,seed,':',seen,'squares,',bad,'wrong,',gone,'with a hole,',skipped,'left out, at most',round(worst,1),'apart')
