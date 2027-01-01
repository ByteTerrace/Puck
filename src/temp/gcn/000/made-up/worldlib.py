# worldlib.py: what world.py writes its made-up files with. All of it is invented here, and nothing comes from a game.
import math,struct
from bmd import *
import rooms
from rooms import Mesh,norm,grey
NL='\r\n'
def yaz(b):
    out=bytearray(b'Yaz0'+struct.pack('>I',len(b))+bytes(8)); i=0; last={}
    while i<len(b):
        bits=0; body=bytearray()
        for k in range(8):
            if i>=len(b): break
            key=b[i:i+3]; j=last.get(key,-9999); last[key]=i; n=0
            if i-j<=4096 and len(key)==3:
                while n<273 and i+n<len(b) and b[j+n]==b[i+n]: n+=1
            if n>=3:
                x=(i-j-1)>>8; y=(i-j-1)&255; body+=bytes([(n-2)<<4|x,y]) if n<18 else bytes([x,y,n-18]); i+=n
            else: bits|=128>>k; body.append(b[i]); i+=1
        out.append(bits); out+=body
    return bytes(out)
def rarc(members):
    """An archive of {'folder/name': bytes}."""
    tree={}
    for n,b in members.items():
        t=tree; *ds,l=n.split('/')
        for d in ds: t=t.setdefault(d,{})
        t[l]=b
    text=bytearray(b'.\0..\0'); data=bytearray(); nodes=[]; entries=[]
    def name(n): at=len(text); text.extend(n.encode()+b'\0'); return at
    def walk(t,n,parent):
        me=len(nodes); nodes.append([name(n),0,0]); first=len(entries); rows=[]
        for k in t: rows.append([k,t[k]])
        nodes[me][1]=len(rows)+2; nodes[me][2]=first; entries.extend([None]*(len(rows)+2))
        for i,(k,v) in enumerate(rows):
            if isinstance(v,dict): at=name(k); entries[first+i]=(0xffff,2,at,walk(v,k,me),16)
            else: at=name(k); entries[first+i]=(first+i,0x11,at,len(data),len(v)); data.extend(v+bytes(-len(v)%32))
        entries[first+len(rows)]=(0xffff,2,0,me,16); entries[first+len(rows)+1]=(0xffff,2,2,parent if parent is not None else 0xffffffff,16)
        return me
    walk(tree,'root',None)
    nb=b''.join(struct.pack('>4sIHHI',b'ROOT' if i==0 else b'DIRS',n,0,c,f) for i,(n,c,f) in enumerate(nodes))
    eb=b''.join(struct.pack('>HHBBHIII',i,0,k,0,a,d,s,0) for i,k,a,d,s in entries)
    nb+=bytes(-len(nb)%32); eb+=bytes(-len(eb)%32); text+=bytes(-len(text)%32)
    first=0x20+len(nb); strs=first+len(eb); total=strs+len(text)
    h=b'RARC'+struct.pack('>IIIIIII',0x20+total+len(data),0x20,total,len(data),len(data),0,0)
    info=struct.pack('>IIIIIIHBB',len(nodes),0x20,len(entries),first,len(text),strs,len(entries),1,0)+bytes(4)
    return h+info+nb+eb+bytes(text)+bytes(data)
def image(files,path):
    tree={}
    for n,b in files.items():
        t=tree; *ds,l=n.split('/')
        for d in ds: t=t.setdefault(d,{})
        t[l]=b
    ents=[];strs=bytearray();blob=bytearray()
    def walk(t,parent):
        for n in sorted(t,key=str.lower):
            so=len(strs); strs.extend(n.encode()+b'\0'); i=len(ents)
            if isinstance(t[n],dict): ents.append([1,so,parent,0]); walk(t[n],i); ents[i][3]=len(ents)
            else: ents.append([0,so,len(blob),len(t[n])]); blob.extend(t[n]+bytes(-len(t[n])%32))
    ents.append([1,0,0,0]); walk(tree,0); ents[0][3]=len(ents)
    size=len(ents)*12+len(strs); start=(0x2440+size+0x7fff)&~0x7fff
    for e in ents:
        if not e[0]: e[2]+=start
    fst=b''.join(struct.pack('>III',k<<24|s,a,b) for k,s,a,b in ents)+strs
    h=bytearray(0x440); h[:6]=b'FAKE01'; h[0x1c:0x20]=bytes.fromhex('c2339f3d'); struct.pack_into('>II',h,0x424,0x2440,len(fst))
    im=h+bytes(0x2000)+fst; im+=bytes(start-len(im))+blob
    open(path,'wb').write(im)

# ---- Movements
def bca(joints,frames,pose,loop=2):
    """A movement of so many frames: pose(joint, frame) gives (scale, turn in 65536ths, place)."""
    S=[];R=[];T=[]; rows=b''
    def put(l,v):
        v=list(v)
        if all(x==v[0] for x in v): v=v[:1]
        n=len(v)
        for i in range(len(l)-n+1):
            if l[i:i+n]==v: return n,i
        l.extend(v); return n,len(l)-n
    f4=lambda x:struct.unpack('>f',struct.pack('>f',x))[0]
    for j in range(joints):
        p=[pose(j,f) for f in range(frames)]
        for a in range(3):
            s=put(S,[f4(q[0][a]) for q in p]); r=put(R,[((round(q[1][a])+32768)&65535)-32768 for q in p]); t=put(T,[f4(q[2][a]) for q in p])
            rows+=struct.pack('>6H',*s,*r,*t)
    b=bytearray(0x40); body=rows
    def add(x):
        nonlocal b
        b=bytearray(pad(bytes(b))); at=len(b); b+=x; return at
    at=[add(rows),add(struct.pack('>%df'%len(S),*S)),add(struct.pack('>%dh'%len(R),*R)),add(struct.pack('>%df'%len(T),*T))]
    b=bytearray(pad(bytes(b)))
    struct.pack_into('>4sIBBHHHHHIIII',b,0,b'ANF1',len(b),loop,0,frames,joints,len(S),len(R),len(T),*at)
    return b'J3D1bca1'+struct.pack('>II',32+len(b),1)+b'SVR1'+bytes([255]*12)+bytes(b)
def motions(l,folder=''):
    """The list of movements: [(name, [(frame, kind)])]."""
    s=f'{len(l)} # movements{NL}'
    for n,keys in l: s+=f'# {n}{NL}{{{NL}\tmade/{n} \t# where{NL}\t{folder}{n}{NL}'+''.join(f'\t{f} {k}{NL}' for f,k in keys)+f'\t-1{NL}}}{NL}'
    return s.encode()
def balls(t,depth=0):
    """A tree of balls: (radius, name, other name, offset, joint, kind, [children])."""
    r,a,b,o,j,k,c=t; i='\t'*depth
    return f'{i}{len(c)} {r:.6f} {a} {b} {o[0]:.6f} {o[1]:.6f} {o[2]:.6f} {j} {k}{NL}'+''.join(balls(x,depth+1) for x in c)
def params(d): return '{'+NL+''.join(f'\t{{{k}}} {n} {v} \t# {k}{NL}' for k,n,v in d)+'\t{_eof} '+NL+'}'+NL
def f(v): return f'{v:.6f}'

# ---- Models of a body: each part hangs on one joint, and each joint has a name
class Body:
    def __init__(s): s.m=Mesh(1); s.m.joints=[]; s.place=[]
    def joint(s,name,under=None,at=(0,0,0),turn=(0,0,0),ball=None):
        j=joint(t=at,r=tuple(x&65535 for x in turn)); j['name']=name; j['ball']=ball or (20,-10,-10,-10,10,10,10)
        if under is not None: j['under']=under
        s.m.joints.append(j); return len(s.m.joints)-1
import os
SHARE=os.environ.get('SHARE')
def rest_frames(js):
    """Where each joint is at rest, from the joints that it hangs on."""
    import math
    out=[]
    for j in js:
        x,y,z=[(v-65536 if v>32767 else v)*math.pi/32768 for v in j['r']]; cx,sx,cy,sy,cz,sz=math.cos(x),math.sin(x),math.cos(y),math.sin(y),math.cos(z),math.sin(z)
        r=[[cz*cy,cz*sy*sx-sz*cx,cz*sy*cx+sz*sx],[sz*cy,sz*sy*sx+cz*cx,sz*sy*cx-cz*sx],[-sy,cy*sx,cy*cx]]
        own=[r[i]+[j['t'][i]] for i in range(3)]
        if 'under' in j:
            a=out[j['under']]; own=[[sum(a[i][k]*own[k][c] for k in range(3))+(a[i][3] if c==3 else 0) for c in range(4)] for i in range(3)]
        out.append(own)
    return out
def shared_model(m,tree,shapes,my,texs,way,lists,ix,f4):
    """The same body with each corner at its place at rest, and shared by its joint with itself: 3 parts of 4 and 1 of 4."""
    fr=rest_frames(m.joints); inv=[]
    for f_ in fr: r=[[f_[j][i] for j in range(3)] for i in range(3)]; inv.append([r[i]+[-sum(r[i][k]*f_[k][3] for k in range(3))] for i in range(3)])
    P,N=list(lists[0]),list(lists[1]); pos,nrm={},{}
    for sh in shapes:
        for slots,prims in sh['parts']:
            for n,(op,cs) in enumerate(prims):
                out=[]
                for c in cs:
                    f_=fr[slots[c[0]//3]]; p=P[c[1]]; q=N[c[2]]
                    w=tuple(sum(f_[i][k]*p[k] for k in range(3))+f_[i][3] for i in range(3)); v=tuple(max(-32768,min(32767,round(sum(f_[i][k]*q[k] for k in range(3))))) for i in range(3))
                    out.append((c[0],ix(pos,f4(w)),ix(nrm,v))+tuple(c[3:]))
                prims[n]=(op,out)
    arr={9:(1,4,0,list(pos)),10:(0,3,14,list(nrm)),11:(1,5,0,list(lists[2])),13:(1,3,10,list(lists[3]))}
    return model(m.joints,tree,arr,shapes,my,texs,way=way,draws=[(1,i) for i in range(len(m.joints))],weights=[[(i,.75),(i,.25)] for i in range(len(m.joints))],inverse=inv)
def build(body,looks,texs,way=2):
    m=body.m; m.faces=[rooms.turn_right(x) for x in m.faces]
    order=list(dict.fromkeys(x[1] for x in m.faces)); used=[]
    for n in order:
        for t in looks[n]['texs']:
            if t is not None and t not in used: used.append(t)
    my=[{**looks[n],'name':n,'texs':[None if t is None else used.index(t) for t in looks[n]['texs']]} for n in order]
    pos,nrm,clr,uv={},{},{},{}
    def ix(d,v): return d.setdefault(v,len(d))
    f4=lambda p:tuple(struct.unpack('>f',struct.pack('>f',x))[0] for x in p)
    shapes=[]; mine={}
    for mi,n in enumerate(order):
        groups={}
        for j,l,op,pts in m.faces:
            if l==n: groups.setdefault(j,[]).append((op,pts))
        js=list(groups); parts=[]
        for at in range(0,len(js),10):
            slots=js[at:at+10]; prims=[]
            for k,j in enumerate(slots):
                for op,pts in groups[j]: prims.append((op,[(k*3,ix(pos,f4(p)),ix(nrm,tuple(round(x*16384) for x in q)),ix(clr,tuple(c)),ix(uv,tuple(max(-32768,min(32767,round(x*1024))) for x in t))) for p,q,c,t in pts]))
            parts.append((slots,prims))
        shapes.append(dict(kind=3,columns=[(0,1),(9,3),(10,3),(11,3),(13,3)],parts=parts))
    tree=[]
    def grow(j,first):
        tree.append((0x10,j)); kids=[c for c,x in enumerate(m.joints) if x.get('under')==j]
        if kids or first:
            tree.append((1,0))
            if first:
                for mi in range(len(order)): tree.extend([(0x11,mi),(1,0),(0x12,mi),(2,0)])
            for c in kids: grow(c,False)
            tree.append((2,0))
    grow(0,True)
    if SHARE: return shared_model(m,tree,shapes,my,[texs[t] for t in used],way,(pos,nrm,clr,uv),ix,f4)
    arr={9:(1,4,0,list(pos)),10:(0,3,14,list(nrm)),11:(1,5,0,list(clr)),13:(1,3,10,list(uv))}
    return model(m.joints,tree,arr,shapes,my,[texs[t] for t in used],way=way)

# ---- Ground of a room
def ground(w,d,doors,height,step=42.5,wall=60):
    """Triangles of a floor and of walls with gaps where the doors are, and the lists of a grid over them."""
    C=170; W,D=w*C/2,d*C/2; V=[];F=[]; ix={}
    f4=lambda x:struct.unpack('>f',struct.pack('>f',x))[0]
    def v(x,y,z):
        p=(f4(x),f4(y),f4(z))
        if p not in ix: ix[p]=len(V); V.append(p)
        return ix[p]
    nx,nz=round(2*W/step),round(2*D/step)
    for i in range(nx):
        for k in range(nz):
            a=[v(-W+(i+p)*step,height(-W+(i+p)*step,-D+(k+q)*step),-D+(k+q)*step) for p,q in ((0,0),(1,0),(0,1),(1,1))]
            F.append((a[0],a[1],a[2])); F.append((a[1],a[3],a[2]))
    near=[(way,-(W if way in(0,2) else D)+C*(off+.5)) for way,off in doors]
    for way in range(4):
        L=(W if way in(0,2) else D); gaps=sorted(c for q,c in near if q==way); spans=[]; at=-L
        for c in gaps: spans.append((at,c-45)); at=c+45
        spans.append((at,L))
        for a,b in spans:
            if b-a<1: continue
            n=max(1,round((b-a)/85))
            for i in range(n):
                p,q=a+(b-a)*i/n,a+(b-a)*(i+1)/n
                def at_wall(t,y,o=6): return {0:v(t,y,-D+o),2:v(t,y,D-o),1:v(W-o,y,t),3:v(-W+o,y,t)}[way]
                l=[at_wall(p,-10),at_wall(q,-10),at_wall(p,wall),at_wall(q,wall)]
                inward={0:(0,0,1),2:(0,0,-1),1:(-1,0,0),3:(1,0,0)}[way]
                for t in ((l[0],l[1],l[2]),(l[1],l[3],l[2])):
                    x,y,z=(V[q] for q in t); e=[m-k for m,k in zip(z,x)]; g=[m-k for m,k in zip(y,x)]
                    nn=(e[1]*g[2]-e[2]*g[1],e[2]*g[0]-e[0]*g[2],e[0]*g[1]-e[1]*g[0])
                    F.append(t if sum(m*k for m,k in zip(nn,inward))>0 else (t[0],t[2],t[1]))
    def plane(at,n):
        l=math.sqrt(sum(x*x for x in n)) or 1; n=tuple(f4(x/l) for x in n); return (*n,f4(sum(x*y for x,y in zip(n,at))))
    sub=lambda a,b:tuple(x-y for x,y in zip(a,b)); cross=lambda a,b:(a[1]*b[2]-a[2]*b[1],a[2]*b[0]-a[0]*b[2],a[0]*b[1]-a[1]*b[0])
    out=struct.pack('>i',len(V))+b''.join(struct.pack('>3f',*p) for p in V)+struct.pack('>i',len(F))
    for t in F:
        a,b,c=(V[i] for i in t); n=cross(sub(c,a),sub(b,a)); u=plane(a,n)
        out+=struct.pack('>3i',*t)+struct.pack('>4f',*u)+b''.join(struct.pack('>4f',*plane(p,cross(sub(p,q),u[:3]))) for p,q in ((a,b),(b,c),(c,a)))
    lo=[min(p[k] for p in V) for k in range(3)]; hi=[max(p[k] for p in V) for k in range(3)]
    gx,gz=max(1,int((hi[0]-lo[0])/64)),max(1,int((hi[2]-lo[2])/64)); sx,sz=f4((hi[0]-lo[0])/gx),f4((hi[2]-lo[2])/gz)
    out+=struct.pack('>6f',*lo,*hi)+struct.pack('>2i2f',gx,gz,sx,sz)
    box=[(min(V[i][0] for i in t),max(V[i][0] for i in t),min(V[i][2] for i in t),max(V[i][2] for i in t)) for t in F]
    for i in range(gx):
        for k in range(gz):
            a,b,c,e=lo[0]+i*sx,lo[0]+(i+1)*sx,lo[2]+k*sz,lo[2]+(k+1)*sz
            l=[n for n,q in enumerate(box) if q[0]<=b and q[1]>=a and q[2]<=e and q[3]>=c]; out+=struct.pack('>i',len(l))+b''.join(struct.pack('>i',n) for n in l)
    return out,len(F)
def route(points,links):
    s=f'{len(points)} # places{NL}'
    for i,(x,y,z,r) in enumerate(points): s+='{'+NL+f'\t{i} # index{NL}\t{len(links[i])} # links{NL}'+''.join(f'\t{k}{NL}' for k in links[i])+f'\t{x:.6f} {y:.6f} {z:.6f} {r:.6f}{NL}}}{NL}'
    return s.encode()

def still(kind,frames):
    """A colour or picture movement that changes nothing, of so many frames."""
    if kind=='brk':
        b=bytearray(0x58); struct.pack_into('>4sIBBH',b,0,b'TRK1',0,2,0,frames); 
        for i in range(14): struct.pack_into('>I',b,0x20+4*i,0x58)
    if kind=='btk':
        b=bytearray(0x60); struct.pack_into('>4sIBBH',b,0,b'TTK1',0,2,0,frames)
        for i in range(8): struct.pack_into('>I',b,0x14+4*i,0x60)
    if kind=='bpk':
        b=bytearray(0x34); struct.pack_into('>4sIB3xh',b,0,b'PAK1',0,2,frames)
        for i in range(7): struct.pack_into('>I',b,0x18+4*i,0x34)
    b+=bytes(-len(b)%32+32); struct.pack_into('>I',b,4,len(b))
    return b'J3D1'+kind.encode()+b'1'+struct.pack('>II',32+len(b),1)+b'SVR1'+bytes([255]*12)+bytes(b)

def platform(at,half):
    """A box as a thing to stand on: corners, triangles and one box round them."""
    f4=lambda x:struct.unpack('>f',struct.pack('>f',x))[0]
    V=[tuple(f4(c+s*h) for c,h,s in zip(at,half,(i&1 and 1 or -1,i&2 and 1 or -1,i&4 and 1 or -1))) for i in range(8)]
    Q=[(1,3,7,5),(0,4,6,2),(2,6,7,3),(0,1,5,4),(4,5,7,6),(0,2,3,1)]; F=[]
    sub=lambda a,b:tuple(x-y for x,y in zip(a,b)); cross=lambda a,b:(a[1]*b[2]-a[2]*b[1],a[2]*b[0]-a[0]*b[2],a[0]*b[1]-a[1]*b[0])
    def plane(p,n):
        l=math.sqrt(sum(x*x for x in n)) or 1; n=tuple(f4(x/l) for x in n); return struct.pack('>4f',*n,f4(sum(x*y for x,y in zip(n,p))))
    out=struct.pack('>i',8)+b''.join(struct.pack('>3f',*p) for p in V); tr=b''
    for q in Q:
        mid=sub(tuple(sum(V[i][k] for i in q)/4 for k in range(3)),at)
        for t in ((q[0],q[1],q[2]),(q[0],q[2],q[3])):
            a,b,c=(V[i] for i in t); n=cross(sub(c,a),sub(b,a))
            if sum(x*y for x,y in zip(n,mid))<0: t=(t[0],t[2],t[1]); a,b,c=(V[i] for i in t); n=cross(sub(c,a),sub(b,a))
            l=math.sqrt(sum(x*x for x in n)); u=tuple(f4(x/l) for x in n)
            tr+=struct.pack('>3i',*t)+plane(a,n)+b''.join(plane(p,cross(sub(p,r),u)) for p,r in ((a,b),(b,c),(c,a))); F.append(t)
    out+=struct.pack('>i',len(F))+tr
    for k in range(3):
        for s in (1,-1): n=[0,0,0]; n[k]=s; p=list(at); p[k]+=s*half[k]; out+=plane(p,n)
    out+=struct.pack('>3f',*at)+b''.join(struct.pack('>3f',*[float(i==k) for i in range(3)]) for k in range(3))+b''.join(struct.pack('>2f',-h,h) for h in half)
    out+=plane(at,(1,0,0))+struct.pack('>4f',*at,math.sqrt(sum(h*h for h in half)))+b'\1'+struct.pack('>i',len(F))+b''.join(struct.pack('>i',i) for i in range(len(F)))+b'\0'
    return out
