# Made-up models in the layout of the console's model library, as big-endian bytes ('>') or with the numbers that a PC
# reads turned round ('<'). Nothing here comes from a game.
import struct,math
def pad(b,n=32): return b+bytes(-len(b)%n)
class Tex:
    def __init__(s,name,form,w,h,pixels,wrap=(1,1),palette=b'',pform=0,levels=1,smooth=1): s.__dict__.update(locals())
def joint(t=(0,0,0),r=(0,0,0),s=(1,1,1),kind=0,keep=0): return dict(t=t,r=r,s=s,kind=kind,keep=keep)
class Lists:
    """Lists of a material block, in which each thing stands once."""
    def __init__(s): s.of={}
    def add(s,k,b):
        l=s.of.setdefault(k,[])
        if b not in l: l.append(b)
        return l.index(b)
def stage(cin=(15,15,15,10),cop=0,cbias=0,cscale=0,cclamp=1,cout=0,ain=(7,7,7,5),aop=0,abias=0,ascale=0,aclamp=1,aout=0,order=(0,0,4),kc=None,ka=None,swap=None):
    return dict(c=(*cin,cop,cbias,cscale,cclamp,cout),a=(*ain,aop,abias,ascale,aclamp,aout),order=order,kc=kc,ka=ka,swap=swap)
def texmtx(proj=1,info=0,center=(0,0,0),scale=(1,1),rot=0,move=(0,0),effect=None):
    return (proj,info,center,scale,rot,move,effect or [1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1])
def material(**k):
    d=dict(mode=1,cull=2,inks=[(255,255,255,255),None],lights=[(1,0,255,2,1,0),(0,0,0,0,2,0),None,None],nlights=1,ambs=[(50,50,50,50),None],
      gens=[(1,4,60)],frames=[],texs=[0],konst=[],regs=[],stages=[stage((15,8,10,15),ain=(7,4,5,7))],tables=[],test=None,blend=None,zmode=(1,3,1))
    d.update(k); return d
def materials(ms,E):
    L=Lists(); init=[]
    for m in ms:
        u16=lambda l,n: [0xffff if i>=len(l) or l[i] is None else l[i] for i in range(n)]
        P=struct.pack
        S=m['stages']
        d=P('8B',m['mode'],L.add('cull',P(E+'I',m['cull'])),L.add('nchan',bytes([m['nlights']])),L.add('ngen',bytes([len(m['gens'])])),L.add('nstage',bytes([len(S)])),L.add('zloc',bytes([1])),L.add('z',bytes([*m['zmode'],255])),L.add('dither',bytes([1])))
        h=[]
        h+=u16([None if c is None else L.add('mat',bytes(c)) for c in m['inks']],2)
        h+=u16([None if c is None else L.add('chan',bytes([*c,255,255])) for c in m['lights']],4)
        h+=u16([None if c is None else L.add('amb',bytes(c)) for c in m['ambs']],2)
        h+=u16([],8)
        h+=u16([L.add('gen',bytes([*g,255])) for g in m['gens']],8)
        h+=u16([],8)
        h+=u16([None if f is None else L.add('frame',P(E+'BBH3f2fhh2f16f',f[0],f[1],0xffff,*f[2],*f[3],f[4] if f[4]<32768 else f[4]-65536,-1,*f[5],*f[6])) for f in m['frames']],10)
        h+=u16([],20)
        h+=u16([None if t is None else L.add('texno',P(E+'H',t)) for t in m['texs']],8)
        h+=u16([None if c is None else L.add('konst',bytes(c)) for c in m['konst']],4)
        d+=P(E+'%dH'%len(h),*h)
        d+=bytes([255 if i>=len(S) or S[i]['kc'] is None else S[i]['kc'] for i in range(16)])+bytes([255 if i>=len(S) or S[i]['ka'] is None else S[i]['ka'] for i in range(16)])
        h=u16([L.add('order',bytes([*s['order'],255])) for s in S],16)
        h+=u16([None if c is None else L.add('reg',P(E+'4h',*c)) for c in m['regs']],4)
        h+=u16([L.add('stage',bytes([255,*s['c'],*s['a'],255])) for s in S],16)
        h+=u16([None if s['swap'] is None else L.add('swap',bytes([*s['swap'],255,255])) for s in S],16)
        h+=u16([None if t is None else L.add('table',bytes(t)) for t in m['tables']],16)
        h+=[0xffff, 0xffff if m['test'] is None else L.add('test',bytes([*m['test'],255,255,255])), 0xffff if m['blend'] is None else L.add('blend',bytes(m['blend'])), 0xffff]
        d+=P(E+'%dH'%len(h),*h)
        assert len(d)==0x14c
        init.append(d)
    b=bytearray(0x84); struct.pack_into(E+'4sIH',b,0,tag('MAT3',E),0,len(ms))
    order=[(0xc,b''.join(init)),(0x10,struct.pack(E+'%dH'%len(ms),*range(len(ms)))),(0x14,names([m['name'] for m in ms],E) if ms and 'name' in ms[0] else struct.pack(E+'HH',0,0xffff)),(0x18,None)]
    for at,k in ((0x1c,'cull'),(0x20,'mat'),(0x24,'nchan'),(0x28,'chan'),(0x2c,'amb'),(0x34,'ngen'),(0x38,'gen'),(0x40,'frame'),(0x48,'texno'),(0x4c,'order'),(0x50,'reg'),(0x54,'konst'),(0x58,'nstage'),(0x5c,'stage'),(0x60,'swap'),(0x64,'table'),(0x6c,'test'),(0x70,'blend'),(0x74,'z'),(0x78,'zloc'),(0x7c,'dither')):
        order.append((at,b''.join(L.of[k]) if k in L.of else None))
    for at,x in order:
        if x is None: continue
        b=bytearray(pad(bytes(b),4)); struct.pack_into(E+'I',b,at,len(b)); b+=x
    return bytes(b)
def tag(t,E): return t.encode() if E=='>' else t.encode()[::-1]
def finish(b,E):
    b=bytearray(pad(bytes(b))); struct.pack_into(E+'I',b,4,len(b)); return bytes(b)
# arrays: which -> (count, kind, shift, [tuples]); shape: dict(columns=[(which,how)], parts=[(slots,[(prim,[corner tuples])])], kind)
SIZES={0:'B',1:'b',2:'H',3:'h',4:'f'}
def names(l,E):
    b=struct.pack(E+'HH',len(l),0xffff); at=4+4*len(l); tail=b''
    for t in l:
        h=0
        for c in t.encode(): h=(h*3+c)&0xffff
        b+=struct.pack(E+'HH',h,at+len(tail)); tail+=t.encode()+b'\0'
    return b+tail
def envelopes(weights,inverse,E):
    """weights: a list of [(joint, share)] for each mixture; inverse: for each joint its 3x4 frame turned round."""
    n=len(weights or []); b=bytearray(0x1c); struct.pack_into(E+'4sIH',b,0,tag('EVP1',E),0,n)
    if not n: return finish(b,E)
    for at,x in ((0xc,bytes(len(w) for w in weights)),(0x10,b''.join(struct.pack(E+'H',j) for w in weights for j,_ in w)),(0x14,b''.join(struct.pack(E+'f',s) for w in weights for _,s in w)),(0x18,b''.join(struct.pack(E+'12f',*[v for r in m for v in r]) for m in inverse))):
        b=bytearray(pad(bytes(b),4)); struct.pack_into(E+'I',b,at,len(b)); b+=x
    return finish(b,E)
def model(joints,tree,arrays,shapes,mats,texs,draws=None,way=2,E='>',weights=None,inverse=None):
    P=struct.pack; out=[]
    # INF1
    b=bytearray(0x18); struct.pack_into(E+'4sIHHIII',b,0,tag('INF1',E),0,way,0xffff,1,0,0x18)
    for k,v in tree: b+=P(E+'HH',k,v)
    out.append(finish(b+P(E+'HH',0,0),E))
    # VTX1: the lists are for the chip, which reads big-endian whatever the rest is.
    b=bytearray(0x40); struct.pack_into(E+'4sII',b,0,tag('VTX1',E),0,0x40)
    for w in sorted(arrays): n,k,sh,_=arrays[w]; b+=P(E+'IIIB3x',w,n,k,sh)
    b+=P(E+'IIIB3x',255,1,0,0)
    for w in sorted(arrays):
        n,k,sh,l=arrays[w]
        at={9:0xc,10:0x10}.get(w, 0x18+(w-11)*4 if w<13 else 0x20+(w-13)*4)
        b=bytearray(pad(bytes(b))); struct.pack_into(E+'I',b,at,len(b))
        for t in l: b+= bytes(t) if w in(11,12) else P('>%d%s'%(len(t),SIZES[k]),*t)
    out.append(finish(b,E))
    out.append(envelopes(weights,inverse,E))
    draws=draws or [(0,i) for i in range(len(joints))]
    b=bytearray(0x14); struct.pack_into(E+'4sIHHII',b,0,tag('DRW1',E),0,len(draws),0xffff,0x14,0x14+len(draws)+len(draws)%2)
    b+=bytes(k for k,_ in draws)+bytes(len(draws)%2)+b''.join(P(E+'H',v) for _,v in draws); out.append(finish(b,E))
    n=len(joints); b=bytearray(0x18); struct.pack_into(E+'4sIHHIII',b,0,tag('JNT1',E),0,n,0xffff,0x18,0x18+n*64,0x18+n*64+n*2+n%2*2)
    for j in joints: b+=P(E+'HBB3f3hH3ff3f3f',j['kind'],j['keep'],255,*j['s'],*[v if v<32768 else v-65536 for v in j['r']],0xffff,*j['t'],*(j.get('ball') or (1000,-500,-500,-500,500,500,500)))
    b+=P(E+'%dH'%n,*range(n))+bytes(n%2*2)+(names([j['name'] for j in joints],E) if 'name' in joints[0] else P(E+'HH',0,0xffff)); out.append(finish(b,E))
    # SHP1
    cols=b''; cat={}; mt=[]; mi=b''; di=b''; lists=b''; data=b''; part=0
    for s in shapes:
        key=tuple(s['columns'])
        if key not in cat: cat[key]=len(cols); cols+=b''.join(P(E+'II',*c) for c in key)+P(E+'II',255,0)
        data+=P(E+'BBHHHHHf3f3f',s['kind'],255,len(s['parts']),cat[key],part,part,0xffff,1000,-500,-500,-500,500,500,500)
        for slots,prims in s['parts']:
            mi+=P(E+'HHI',slots[0] if slots[0]!=0xffff else 0,len(slots),len(mt)); mt+=slots
            l=b''
            for op,cs in prims:
                l+=P('>BH',op,len(cs))
                for c in cs:
                    for (w,how),v in zip(key,c): l+=P('>B',v) if how!=3 else P('>H',v)
            l=pad(l); di+=P(E+'II',len(l),len(lists)); lists+=l; part+=1
    n=len(shapes); b=bytearray(0x2c); struct.pack_into(E+'4sIH',b,0,tag('SHP1',E),0,n)
    for at,x,al in ((0xc,data,4),(0x10,P(E+'%dH'%n,*range(n)),4),(0x18,cols,32),(0x1c,P(E+'%dH'%len(mt),*mt),32),(0x20,lists,32),(0x24,mi,4),(0x28,di,4)):
        b=bytearray(pad(bytes(b),al)); struct.pack_into(E+'I',b,at,len(b)); b+=x
    out.append(finish(b,E))
    out.append(finish(materials(mats,E),E))
    out.append(finish(textures(texs,E),E))
    body=b''.join(out)
    return P(E+'4s4sII',tag('J3D2',E),tag('bmd3',E),32+len(body),len(out))+b'SVR3'+bytes([255]*12)+body
def head(t,pal,img,E):
    return struct.pack(E+'BBHHBBBBHIBBBBBBbbBBhI',t.form,1,t.w,t.h,t.wrap[0],t.wrap[1],1 if t.palette else 0,t.pform,len(t.palette)//2,pal,1 if t.levels>1 else 0,0,0,0,5 if t.levels>1 else t.smooth,t.smooth,0,(t.levels-1)*8,t.levels,0,0,img)
def textures(ts,E):
    n=len(ts); b=bytearray(0x20); struct.pack_into(E+'4sIHHI',b,0,tag('TEX1',E),0,n,0xffff,0x20)
    body=b''; at0=0x20+n*32; heads=b''
    for i,t in enumerate(ts):
        own=0x20+i*32; pal=0
        if t.palette: pal=at0+len(body)-own; body+=pad(t.palette)
        img=at0+len(body)-own; body+=pad(t.pixels)
        heads+=head(t,pal,img,E)
    b+=heads+body
    names=struct.pack(E+'HH',n,0xffff); at=4+4*n; tail=b''
    for t in ts: names+=struct.pack(E+'HH',0,at+len(tail)); tail+=t.name.encode()+b'\0'
    struct.pack_into(E+'I',b,0x10,len(b)); return bytes(b)+names+tail
def bti(t): return head(t,32 if t.palette else 0,32+len(pad(t.palette)),'>')+pad(t.palette)+t.pixels
# ---- Pictures: f(x,y) -> (r,g,b,a) put in the tiles of a form
def px(form,w,h,f):
    T={0:(8,8),1:(8,4),2:(8,4),3:(4,4),4:(4,4),5:(4,4),6:(4,4),8:(8,8),9:(8,4),10:(4,4),14:(8,8)}[form]
    out=bytearray()
    for ty in range(0,h,T[1]):
        for tx in range(0,w,T[0]):
            c=[f(min(tx+x,w-1),min(ty+y,h-1)) for y in range(T[1]) for x in range(T[0])]
            g=lambda p:(p[0]*77+p[1]*150+p[2]*29)>>8
            if form==0: out+=bytes((g(c[i])>>4)<<4|g(c[i+1])>>4 for i in range(0,64,2))
            elif form==1: out+=bytes(g(p) for p in c)
            elif form==2: out+=bytes((p[3]>>4)<<4|g(p)>>4 for p in c)
            elif form==3: out+=b''.join(bytes([p[3],g(p)]) for p in c)
            elif form==4: out+=b''.join(struct.pack('>H',to565(p)) for p in c)
            elif form==5: out+=b''.join(struct.pack('>H',(0x8000|(p[0]>>3)<<10|(p[1]>>3)<<5|p[2]>>3) if p[3]>=224 else (p[3]>>5)<<12|(p[0]>>4)<<8|(p[1]>>4)<<4|p[2]>>4) for p in c)
            elif form==6: out+=b''.join(bytes([p[3],p[0]]) for p in c)+b''.join(bytes([p[1],p[2]]) for p in c)
            elif form==8: out+=bytes(c[i][0]<<4|c[i+1][0] for i in range(0,64,2))
            elif form==9: out+=bytes(p[0] for p in c)
            elif form==10: out+=b''.join(struct.pack('>H',p[0]) for p in c)
            elif form==14:
                for by in (0,4):
                    for bx in (0,4):
                        q=[c[(by+y)*8+bx+x] for y in range(4) for x in range(4)]; solid=[p for p in q if p[3]>127]; hole=len(solid)<16
                        if not solid: out+=struct.pack('>HHI',0,0xffff,0xffffffff); continue
                        lo=min(solid,key=g); hi=max(solid,key=g); a,b=to565(hi),to565(lo)
                        if hole:
                            if a>b: a,b=b,a
                            pal=[un565(a),un565(b)]; pal.append(tuple((x+y)//2 for x,y in zip(*pal)))
                        else:
                            if a<b: a,b=b,a
                            if a==b: out+=struct.pack('>HHI',a,b,0); continue
                            u,v=un565(a),un565(b); pal=[u,v,tuple((5*x+3*y)>>3 for x,y in zip(u,v)),tuple((3*x+5*y)>>3 for x,y in zip(u,v))]
                        bits=0
                        for p in q: bits=bits<<2|(3 if p[3]<=127 else min(range(len(pal)),key=lambda i:sum((x-y)**2 for x,y in zip(pal[i],p))))
                        out+=struct.pack('>HHI',a,b,bits)
    return bytes(out)
def to565(p): return (p[0]>>3)<<11|(p[1]>>2)<<5|p[2]>>3
def un565(v): r,g,b=v>>11,v>>5&63,v&31; return (r<<3|r>>2,g<<2|g>>4,b<<3|b>>2)
def levels(form,w,h,f,n):
    out=b''
    for l in range(n):
        k=1<<l
        def small(x,y):
            q=[f((x*k+i)%w,(y*k+j)%h) for i in range(0,k,max(1,k//2)) for j in range(0,k,max(1,k//2))]; return tuple(sum(c)//len(q) for c in zip(*q))
        out+=px(form,max(w>>l,1),max(h>>l,1),small)
    return out
