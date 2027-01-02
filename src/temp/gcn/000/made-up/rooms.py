# Made-up rooms: own shapes and own pictures, in the layout that the cave maker's parts have. A square is 170 wide.
import math,random
from bmd import *
C=170
def noise(seed,n):
    r=random.Random(seed); g=[[r.random() for _ in range(n)] for _ in range(n)]
    def at(x,y):
        x%=n; y%=n; i,j=int(x),int(y); u,v=x-i,y-j; u=u*u*(3-2*u); v=v*v*(3-2*v)
        q=lambda a,b:g[b%n][a%n]
        return (q(i,j)*(1-u)+q(i+1,j)*u)*(1-v)+(q(i,j+1)*(1-u)+q(i+1,j+1)*u)*v
    return at
def cloud(seed,w,base=4,o=4):
    l=[noise(seed*31+k,base<<k) for k in range(o)]
    return lambda x,y:sum(f(x/w*(base<<k),y/w*(base<<k))/2**k for k,f in enumerate(l))/(2-2**(1-o))
mix=lambda a,b,t:tuple(int(x+(y-x)*max(0,min(1,t))) for x,y in zip(a,b))
def pictures():
    a,b,c,d,e=(cloud(s,128) for s in range(5)); fine=cloud(9,128,16,3)
    def soil(x,y):
        t=a(x,y)*.6+fine(x,y)*.5; p=mix((70,50,36),(142,108,76),(t-.25)*1.7)
        q=b(x*3,y*3)
        if q>.63: p=mix(p,(150,134,112),min(1,(q-.63)*22)*.75)
        q=c(x,y)
        if q<.42: p=mix(p,(58,42,34),min(1,(.42-q)*9)*.6)
        return (*p,255)
    def strata(x,y):
        t=math.sin((y+18*a(x,y))*2*math.pi/32)*.25+.5+(fine(x,y)-.5)*.7; v=int(255*max(0,min(1,t))); return (v,v,v,255)
    def moss(x,y): v=int(255*max(0,min(1,(d(x*2,y*2)-.48)*5))); return (v,v,v,255)
    def blade(x,y):
        for k in range(5):
            x0=6+k*13; top=8+(k*29)%22; bend=(k%3-1)*9; t=(63-y)/(63-top)
            if 0<=t<=1 and abs(x-(x0+bend*t*t))<4.2*(1-t)+.6: return (*mix((34,84,30),(150,206,84),t*.9+.05*k),255)
        return (60,110,40,0)
    def shine(x,y):
        r=math.hypot(x-31.5,y-31.5)/32; s=math.exp(-((x-20)**2+(y-18)**2)/60); v=int(min(255,255*(.18+.5*max(0,1-r)*(1-y/64)+s+(.25 if .8<r<.95 else 0)))); return (v,v,v,v)
    pal=[(206,40,44),(230,70,56),(248,240,220),(226,212,190),(120,22,34),(255,214,120)]
    def spots(x,y):
        for (cx,cy,rr) in ((14,14,8),(44,10,6),(30,34,10),(56,40,7),(10,50,6),(44,56,8)):
            q=min(math.hypot(x-cx+i*64,y-cy+j*64) for i in(-1,0,1) for j in(-1,0,1))
            if q<rr: return (2 if q<rr-1.5 else 3,)
        return (4 if fine(x*2,y*2)>.66 else 1 if (a(x*2,y*2)>.5) else 0,)
    def ripples(x,y): v=abs(math.sin((a(x*2,y*2)+b(y*2,x*2))*7)); v=int(255*(1-v)**2); return (v,v,v,min(255,60+v))
    def beam(x,y): v=int(255*(1-abs(x-15.5)/16)**2*(1-y/63)); return (v,v,v,v)
    def tile(x,y):
        line=x%32<2 or y%32<2; k=(x//32*7+y//32*3)%4; p=mix((96,104,112),(150,160,164),k/4+(fine(x,y)-.5)*.5); return (*(mix(p,(40,44,50),.8) if line else p),255)
    P=b''.join(struct.pack('>H',to565(p)) for p in pal)
    return [Tex('soil',14,128,128,levels(14,128,128,soil,6),levels=6),Tex('strata',1,128,128,levels(1,128,128,strata,5),levels=5),
      Tex('moss',0,64,64,px(0,64,64,moss)),Tex('blade',5,64,64,px(5,64,64,blade),wrap=(0,0)),Tex('shine',2,64,64,px(2,64,64,shine),wrap=(0,0)),
      Tex('spots',8,64,64,px(8,64,64,spots),palette=P,pform=1),Tex('ripples',3,64,64,px(3,64,64,ripples),wrap=(1,2)),
      Tex('beam',3,32,64,px(3,32,64,beam),wrap=(0,0)),Tex('tile',4,128,128,px(4,128,128,tile)),Tex('glass',6,32,32,px(6,32,32,lambda x,y:(90+x*3,160+y*2,200,255)))]
SOIL,STRATA,MOSS,BLADE,SHINE,SPOTS,RIPPLES,BEAM,TILE,GLASS=range(10)
LIT=(1,1,3,2,1,0); DIM=(0,1,0,0,2,0); GLOW=(1,1,3,2,1,0)
O=(0,0,4); ENV=(1,1,0x1e)
Z,PREV,C0,C1,T,TA,RAS,RASA,ONE,K=15,0,2,4,8,9,10,11,12,14
def looks():
    lit=dict(inks=[None,None],lights=[LIT,DIM,DIM,DIM])
    top=stage((Z,PREV,RAS,Z),cscale=1,ain=(7,7,7,5),order=(255,255,4))
    return dict(
      floor=material(**lit,gens=[(1,4,60),(1,4,0x1e)],frames=[texmtx(info=0,scale=(.37,.37),rot=6000)],texs=[SOIL,MOSS],konst=[(66,96,44,255)],
        stages=[stage((Z,Z,Z,T),order=(0,0,255)),stage((PREV,K,T,Z),kc=0xc,order=(1,1,255)),top]),
      tiles=material(**lit,texs=[TILE],stages=[stage((Z,T,RAS,Z),cscale=1,order=(0,0,4))]),
      wall=material(**lit,texs=[STRATA],regs=[(52,42,44,255),(168,132,100,255)],stages=[stage((C0,C1,T,Z),order=(0,0,255)),top]),
      dark=material(**lit,texs=[STRATA],regs=[(20,17,22,255),(58,48,50,255)],stages=[stage((C0,C1,T,Z),order=(0,0,255)),stage((Z,PREV,RAS,Z),order=(255,255,4))]),
      rock=material(**lit,texs=[STRATA],regs=[(70,76,84,255),(150,156,160,255)],stages=[stage((C0,C1,T,Z),order=(0,0,255)),top]),
      blade=material(**lit,mode=2,cull=0,texs=[BLADE],test=(6,128,0,3,255),stages=[stage((Z,T,RAS,Z),cscale=1,ain=(7,7,7,4))]),
      cap=material(**lit,texs=[SPOTS],konst=[(70,20,16,255)],stages=[stage((Z,T,RAS,K),cscale=0,kc=0xc)]),
      stem=material(**lit,texs=[None],konst=[(214,200,170,255)],gens=[],stages=[stage((Z,K,RAS,Z),cscale=1,kc=0xc,order=(255,255,4))]),
      metal=material(**lit,gens=[ENV],frames=[texmtx(info=7|0x80)],texs=[SHINE],konst=[(120,110,96,255)],regs=[(255,232,190,255)],
        stages=[stage((Z,K,RAS,Z),kc=0xc,cscale=1,order=(255,255,4)),stage((Z,T,C0,PREV),order=(0,0,255))]),
      water=material(**lit,mode=4,gens=[(1,4,0x1e),(1,4,0x21)],frames=[texmtx(scale=(1.3,1.3),move=(.2,.1)),texmtx(scale=(.8,.8),rot=9000)],texs=[RIPPLES,RIPPLES],konst=[(40,110,120,120),(255,255,255,255)],
        blend=(1,4,5,15),zmode=(1,3,0),stages=[stage((Z,T,RAS,K),kc=0xc,ain=(7,7,7,6),ka=0x1c,order=(0,0,4)),stage((Z,T,C0,PREV),order=(1,1,255),ain=(7,7,7,0))],regs=[(120,150,140,0)]),
      beam=material(**lit,mode=4,cull=0,texs=[BEAM],konst=[(255,240,190,255)],blend=(1,4,1,15),zmode=(1,3,0),stages=[stage((Z,T,K,Z),kc=0xc,cscale=3,cclamp=1,ain=(7,7,7,4),order=(0,0,255))]),
      glass=material(**lit,texs=[GLASS,SHINE],gens=[(1,4,60),ENV],frames=[texmtx(info=7|0x80)],mode=4,blend=(1,4,5,15),stages=[stage((Z,T,RAS,Z),ain=(7,7,7,6),ka=3,order=(0,0,4)),stage((PREV,ONE,T,Z),order=(1,1,255),ain=(7,7,7,0))]))
class Mesh:
    def __init__(s,packs): s.joints=[joint()]; s.faces=[]; s.packs=packs
    def joint(m,**k): m.joints.append(joint(**k)); return len(m.joints)-1
    def fan(s,look,pts,j=0,op=0xA0): s.faces.append((j,look,op,pts))
    def strip(s,look,pts,j=0): s.fan(look,pts,j,0x98)
    def grid(s,look,f,nx,ny,j=0):
        for y in range(ny): s.strip(look,[p for x in range(nx+1) for p in (f(x/nx,y/ny),f(x/nx,(y+1)/ny))],j)
def norm(v): l=math.sqrt(sum(x*x for x in v)) or 1; return tuple(x/l for x in v)
def grey(v): v=max(0,min(255,int(v))); return (v,v,min(255,v+4),255)
def dome(m,look,j,r,h,turns,n=14,k=5,under=False):
    def f(u,v):
        a=u*2*math.pi; b=v*math.pi/2; s=math.sin(b) if not under else v; c=math.cos(b) if not under else -.12*(1-v)
        nrm=norm((math.cos(a)*s/r,c/h if not under else -1/h,math.sin(a)*s/r)); return ((math.cos(a)*s*r,c*h,math.sin(a)*s*r),nrm,grey(200+55*c),(u*turns,v*turns/2))
    m.grid(look,f if under else (lambda u,v:f(1-u,v)),n,k,j)
def tube(m,look,j,prof,n=10,turns=2,lo=150,hi=255):
    L=prof[-1][1]
    def f(u,v):
        i=min(int(v*(len(prof)-1)+1e-6),len(prof)-2); t=v*(len(prof)-1)-i; r=prof[i][0]*(1-t)+prof[i+1][0]*t; y=prof[i][1]*(1-t)+prof[i+1][1]*t
        sl=(prof[i+1][0]-prof[i][0])/((prof[i+1][1]-prof[i][1]) or 1); a=(1-u)*2*math.pi
        return ((math.cos(a)*r,y,math.sin(a)*r),norm((math.cos(a),-sl,math.sin(a))),grey(lo+(hi-lo)*y/(L or 1)),(u*turns,y/90))
    m.grid(look,lambda u,v:f(u,1-v),n,len(prof)-1,j)
def around(texs,mats,seed,E='>'):
    # A wide ground at height 0 and a sky on four sides that hides nothing.
    m=Mesh(1); S=4000
    m.grid('tiles',lambda u,v:((-S+2*S*u,0,-S+2*S*v),(0,1,0),(255,255,255,255),(u*31,v*31)),16,16)
    for k in range(4):
        a=k*math.pi/2
        def f(u,v):
            x,z=(-300+600*u),-300; return ((x*math.cos(a)-z*math.sin(a),-20+300*(1-v),x*math.sin(a)+z*math.cos(a)),(0,1,0),(255,255,255,255),(u*4,v*2))
        m.grid('sky',f,3,2)
    sky=dict(mats['rock']); sky['zmode']=(1,3,0); sky['regs']=[(20,50,110,255),(90,150,230,255)]; sky['cull']=0
    return build(m,texs,dict(mats,sky=sky),seed,E)
def room(w,d,kind,doors,seed,texs,mats,E='>',bare=False):
    R=random.Random(seed); m=Mesh(1); W,D=w*C/2,d*C/2; style=seed%3; H=130 if kind!=2 else 95
    cl=cloud(seed+70,64,4,3); ground='tiles' if style==1 and kind!=2 else 'floor'
    op=[]                                                  # openings: way, middle, half
    for way,off in doors: op.append((way,-(W if way in(0,2) else D)+C*(off+.5),48))
    near=lambda x,z:min([math.hypot(x-(c if way in(0,2) else (W if way==1 else -W)),z-(c if way in(1,3) else (D if way==2 else -D))) for way,c,_ in op] or [999])
    edge=lambda x,z:min(W-abs(x),D-abs(z))
    def height(x,z):
        if ground=='tiles' or kind==2: return 0
        t=max(0,min(1,(min(edge(x,z),near(x,z)-60)-20)/80)); return (cl(x/9+32,z/9+32)-.5)*26*t
    def floor_at(x,z):
        e=2; g=norm((height(x-e,z)-height(x+e,z),2*e,height(x,z-e)-height(x,z+e)))
        return ((x,height(x,z),z),g,grey(130+125*min(1,max(edge(x,z),75-near(x,z))/70)),(x/128,z/128))
    n=4
    for cz in range(0 if bare else d):
        for cx in range(w):
            x0,z0=-W+cx*C,-D+cz*C
            m.grid(ground,lambda u,v:floor_at(x0+u*C,z0+v*C),n,n)
    # Walls: each side from left to right as one looks at it from inside, with holes where the doors are.
    for way in range(4):
        L=(W if way in(0,2) else D); dist=(D if way in(0,2) else W)
        def put(t,y,out,n_out=.18):
            bump=10*(cl(t/7+way*40,y/5)-.5)*min(1,y/40)
            o=dist-6+out+bump if y>0 else dist-6
            return {0:((t,y,-o),(0,0,1)),2:((t,y,o),(0,0,-1)),1:((o,y,t),(-1,0,0)),3:((-o,y,t),(1,0,0))}[way]
        cuts=sorted((c-h,c+h) for q,c,h in op if q==way); spans=[]; at=-L
        for a,b in cuts: spans.append((at,a)); at=b
        spans.append((at,L))
        flip=way in(0,1)
        for a,b in spans:
            if b-a<1: continue
            k=max(1,round((b-a)/45))
            def f(u,v):
                t=a+(b-a)*(1-u if not flip else u); y=(1-v)*H; p,nn=put(t,y,y*.16); nn=norm((nn[0],-.16,nn[2])); return (p,nn,grey(120+110*(1-v)**.7),(t/110,y/110))
            m.grid('wall',(lambda u,v:f(1-u,v)) ,k,4)
            def rim(u,v):
                t=a+(b-a)*(1-u if not flip else u); p,nn=put(t,H,H*.16+v*16); p=(p[0],H+9*v,p[2]); return (p,(0,1,0),grey(150-110*v),(t/110,v))
            m.grid('dark',(lambda u,v:rim(1-u,1-v)),k,2)
        for q,c,h in op:
            if q!=way: continue
            # A frame of two posts and a beam.
            for s in(-1,1):
                p,_=put(c+s*(h+3),0,-4); j=m.joint(t=p,s=(1,1,1),r=(0,R.randrange(65536),0)); tube(m,'rock' if style!=1 else 'metal',j,[(14,0),(10.5,26),(9.5,56),(11,80),(10,90),(1,94)],8)
            p,_=put(c,82,-4); rot=(0,0,16384) if way in(0,2) else (16384,0,0)
            j=m.joint(t=p,r=rot,s=(1,(h+14)/50,1)); tube(m,'rock' if style!=1 else 'metal',j,[(1,-54),(8,-50),(9,0),(8,50),(1,54)],8)
    def spot(margin):
        for _ in range(40):
            x,z=R.uniform(-W+margin,W-margin),R.uniform(-D+margin,D-margin)
            if near(x,z)>95: return x,z
    if kind==1:
        if min(w,d)>=4:                                    # a pool
            a,b=W*.34,D*.34
            m.grid('water',lambda u,v:((( -a+2*a*u),7,(-b+2*b*v)),(0,1,0),(255,255,255,255),(u*3,v*3)),6,6)
            for k in range(22):
                t=k/22*2*math.pi; x=math.copysign(abs(math.cos(t))**.5,math.cos(t))*a*1.05; z=math.copysign(abs(math.sin(t))**.5,math.sin(t))*b*1.05; r=R.uniform(10,20)
                j=m.joint(t=(x,height(x,z)-3,z),r=(R.randrange(4000),R.randrange(65536),0),s=(1,R.uniform(.5,1),R.uniform(.8,1.2))); dome(m,'rock',j,r,r*.9,1,8,3)
        for k in range(1+w*d//5):                          # mushrooms, with a cap on a joint of its own
            p=spot(55)
            if not p: continue
            x,z=p; s=R.uniform(.7,1.9); lean=R.randrange(-1800,1800)
            j=m.joint(t=(x,height(x,z)-2,z),r=(lean,R.randrange(65536),lean//2),s=(s,s*R.uniform(.9,1.2),s)); tube(m,'stem',j,[(8,0),(5.5,10),(5,24),(6,34)],8)
            m.joints[j]['at']=1; c=m.joint(t=(0,30,0),r=(lean,0,0),s=(1,1,1)); m.joints[c]['under']=j
            dome(m,'cap',c,24,17,2); dome(m,'stem',c,23.5,8,1,14,1,under=True)
        for k in range(w*d//3):
            p=spot(40)
            if p:
                x,z=p; r=R.uniform(8,26); j=m.joint(t=(x,height(x,z)-r*.2,z),r=(R.randrange(6000),R.randrange(65536),R.randrange(6000)),s=(1,R.uniform(.5,.9),R.uniform(.7,1.3))); dome(m,'rock',j,r,r,1,9,4)
        if style==2:                                       # a shaft of light
            m.grid('beam',lambda u,v:((-40+80*u+30*(1-v)*(u-.5),260*(1-v),0),(0,0,1),(255,255,255,255),(u,1-(1-v))),1,1); 
            m.grid('beam',lambda u,v:((0,260*(1-v),-40+80*u+30*(1-v)*(u-.5)),(0,0,1),(255,255,255,255),(u,1-(1-v))),1,1)
        if style==1:
            p=spot(70)
            if p: j=m.joint(t=(p[0],0,p[1]),r=(0,R.randrange(65536),0)); tube(m,'metal',j,[(30,0),(30,8),(22,12),(20,40),(26,46),(26,56),(14,60)],14); dome(m,'glass',m.joint(t=(p[0],58,p[1])),15,20,1,12,5)
    for k in range(4+w*d*3 if ground=='floor' else 3):     # grass, mostly along the walls
        p=spot(12)
        if not p: continue
        x,z=p
        if kind==1 and edge(x,z)>60 and R.random()<.6: continue
        a=R.uniform(0,math.pi); h=R.uniform(14,34); y=height(x,z)-1
        for b in(a,a+math.pi/2):
            u,v=math.cos(b)*h*.55,math.sin(b)*h*.55
            m.fan('blade',[((x-u,y+h,z-v),(0,1,0),grey(230),(0,0)),((x+u,y+h,z+v),(0,1,0),grey(230),(1,0)),((x+u,y,z+v),(0,1,0),grey(150),(1,1)),((x-u,y,z-v),(0,1,0),grey(150),(0,1))],0,0x80)
    return build(m,texs,mats,seed,E)
def turn_right(f):
    """A front goes round as a clock does, so its corners have to come in that order."""
    j,l,op,pts=f; score=0
    for i in range(2,len(pts)):
        a,b,c=(pts[0],pts[i-1],pts[i]) if op!=0x98 else ((pts[i-2],pts[i-1],pts[i]) if i%2==0 else (pts[i-1],pts[i-2],pts[i]))
        u=[y-x for x,y in zip(a[0],b[0])]; v=[y-x for x,y in zip(a[0],c[0])]
        n=(u[1]*v[2]-u[2]*v[1],u[2]*v[0]-u[0]*v[2],u[0]*v[1]-u[1]*v[0]); score+=sum(x*(p+q+r) for x,p,q,r in zip(n,a[1],b[1],c[1]))
    if score<=0: return f
    if op==0x98: pts=[pts[i^1] if i^1<len(pts) else pts[i] for i in range(len(pts))]
    else: pts=pts[::-1]
    return (j,l,op,pts)
def build(m,texs,mats,seed,E):
    m.faces=[turn_right(f) for f in m.faces]
    names=list(dict.fromkeys(f[1] for f in m.faces)); order={n:i for i,n in enumerate(names)}
    clear=('water','beam','glass'); names.sort(key=lambda n:(n in clear,order[n])); used=[]
    for n in names:
        for t in mats[n]['texs']:
            if t is not None and t not in used: used.append(t)
    my=[{**mats[n],'texs':[None if t is None else used.index(t) for t in mats[n]['texs']]} for n in names]
    flt=seed&1; pos,nrm,clr,uv={},{},{},{}
    def ix(d,v): return d.setdefault(v,len(d))
    qp=(lambda p:tuple(struct.unpack('>f',struct.pack('>f',x))[0] for x in p)) if flt else (lambda p:tuple(max(-32768,min(32767,round(x*16))) for x in p))
    shapes=[]; tree=[(0x10,0),(1,0)]
    for mi,n in enumerate(names):
        groups={}
        for j,l,op,pts in m.faces:
            if l==n: groups.setdefault(j,[]).append((op,pts))
        js=list(groups); parts=[]
        # Ten joints at most to a part, as the chip has room for ten frames.
        for at in range(0,len(js),10):
            slots=js[at:at+10]; prims=[]
            for k,j in enumerate(slots):
                for op,pts in groups[j]: prims.append((op,[(k*3,ix(pos,qp(p)),ix(nrm,tuple(round(x*16384) for x in q)),ix(clr,tuple(c)),ix(uv,tuple(max(-32768,min(32767,round(x*1024))) for x in t))) for p,q,c,t in pts]))
            parts.append((slots,prims))
        shapes.append(dict(kind=3,columns=[(0,1),(9,3),(10,3),(11,3),(13,3)],parts=parts))
        tree+=[(0x11,mi),(1,0),(0x12,mi),(1,0)]
    tree+=[(2,0)]*(2*len(names))
    for j,q in enumerate(m.joints):
        if j and 'under' not in q:
            tree.append((0x10,j)); kids=[c for c,x in enumerate(m.joints) if x.get('under')==j]
            if kids: tree.append((1,0)); tree+=[(0x10,c) for c in kids]; tree.append((2,0))
    tree.append((2,0))
    arr={9:(1,4,0,list(pos)) if flt else (1,3,4,list(pos)),10:(0,3,14,list(nrm)),11:(1,5,0,list(clr)),13:(1,3,10,list(uv))}
    return model(m.joints,tree,arr,shapes,my,[texs[t] for t in used],way=(0,1,2)[seed%3],E=E)
if __name__=='__main__':
    import time; t=time.time(); X=pictures(); print('pictures',time.time()-t); M=looks()
    b=room(4,5,1,[(0,1),(1,2),(2,0)],7,X,M); print(len(b),time.time()-t); open('/root/w/fake/one.bmd','wb').write(b)
