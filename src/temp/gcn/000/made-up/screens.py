# screens.py <seed> <count> <out>: made-up flat screens (.blo) with their materials, fonts and movements (.bck, .bpk, .btk, .brk,
# .btp, .bva, .bxk), as <out>.big and, with the numbers that a PC reads turned round, <out>.little. Nothing here comes from a game.
import random,struct,sys
class B:
    """Bytes both ways round."""
    def __init__(s,b=b'',l=None): s.b=b; s.l=b if l is None else l
    def __add__(s,o): return B(s.b+o.b,s.l+o.l)
    def __len__(s): return len(s.b)
def P(f,*v): return B(struct.pack('>'+f,*v),struct.pack('<'+f,*v))
def join(l):
    return B(b''.join(x.b for x in l),b''.join(x.l for x in l))
def pad(x,n=4): return x+B(bytes(-len(x)%n))
def tag(t): return P('I',int.from_bytes(t,'big'))
f32=lambda x:struct.unpack('f',struct.pack('f',x))[0]
def block(name,body,n=32):
    body=pad(body+B(bytes(-(len(body)+8)%n)),4); return tag(name)+P('I',len(body)+8)+body
def refs(name,names,kind=2):
    """The names of what a screen takes from its folder."""
    at=2+2*len(names); body=B(); offs=[]
    for n in names: offs.append(at+len(body)); body+=B(bytes([kind,len(n)])+n)
    return block(name,P('HHI',len(names),0xffff,16)+P('H',len(names))+join([P('H',o) for o in offs])+body)
def key_code(n):
    k=0
    for c in n: k=(k*3+c)&0xffffffff
    return k&0xffff
def names(ns):
    at=4+4*len(ns); body=b''; t=P('HH',len(ns),0xffff)
    for n in ns: t+=P('HH',key_code(n),at+len(body)); body+=n+b'\0'
    return t+B(body)
def image(w,h,form=1,clear=1,palette=0):
    """Only the head of a picture, which is all that a screen asks for."""
    return B(bytes([form,clear]))+P('HH',w,h)+B(bytes([0,0,palette,2]))+P('HI',16 if palette else 0,32)+B(bytes([0,0,0,0,1,1,0,0,1,0]))+P('hI',0,32)
def ink(c): return P('I',c)

# ---- Materials
def materials(ms):
    L={}
    def add(k,b):
        l=L.setdefault(k,[])
        for i,x in enumerate(l):
            if x.b==b.b: return i
        l.append(b); return len(l)-1
    def many(k,l,n): return [0xffff if i>=len(l) or l[i] is None else add(k,l[i]) for i in range(n)]
    init=B()
    for m in ms:
        d=B(bytes([m['mode'],add('cull',P('I',m['cull'])) if m['cull'] is not None else 255,add('nchan',B(bytes([m['nchan']]))),add('ngen',B(bytes([m['ngen']]))),
          add('nstage',B(bytes([m['nstage']]))) if m['nstage'] is not None else 255,add('dither',B(b'\1')),m['alpha'],0]))
        h=many('ink',[None if c is None else ink(c) for c in m['inks']],2)
        h+=many('chan',[None if c is None else B(bytes([0,c,0,0])) for c in m['chans']],4)
        h+=many('gen',[B(bytes([*g,0])) for g in m['gens']],8)
        h+=many('frame',[None if f is None else B(bytes([f[0],f[1],255,255]))+P('3f5f',*f[2],*f[3]) for f in m['frames']],10)
        h+=many('texno',[None if t is None else P('H',t) for t in m['texs']],8)
        h+=[0xffff if m['font'] is None else add('font',P('H',m['font']))]
        h+=many('konst',[None if c is None else ink(c) for c in m['konst']],4)
        d+=join([P('H',x) for x in h])+B(bytes(m['ksel']))+B(bytes(m['asel']))
        h=many('order',[None if o is None else B(bytes([*o,0])) for o in m['orders']],16)
        h+=many('reg',[None if c is None else P('4h',*c) for c in m['regs']],4)
        h+=many('stage',[None if s is None else B(bytes([255,*s,255])) for s in m['stages']],16)
        h+=many('swap',[None if s is None else B(bytes([*s,0,0])) for s in m['swaps']],16)
        h+=many('table',[None if s is None else B(bytes(s)) for s in m['tables']],4)
        h+=[0xffff if m['test'] is None else add('test',B(bytes(m['test']))),0xffff if m['blend'] is None else add('blend',B(bytes(m['blend']))),0xffff]
        d+=join([P('H',x) for x in h]); assert len(d)==0xe8; init+=d
    at=0x68; off=[]; body=B()
    def put(b):
        nonlocal body
        body=pad(body); off.append(at+len(body)); body+=b
    put(init); put(join([P('H',i) for i in range(len(ms))])); put(names([m['name'] for m in ms])); off.append(0)
    for k in ('cull','ink','nchan','chan','ngen','gen','frame','texno','font','order','reg','konst','nstage','stage','swap','table','test','blend','dither'):
        if k in L: put(join(L[k]))
        else: off.append(0)
    return block(b'MAT1',P('HH',len(ms),0xffff)+join([P('I',o) for o in off])+body)

# ---- Panes
def pane(p):
    return tag(b'PAN2')+P('IHHBBHQQ9f',0x48,0,p['joint'],p['shown'],p['base'],0,p['tag'],p['word'],*p['size'],*p['scale'],*p['turn'],*p['at'])+B(bytes(4))
def one(p):
    k=p['kind']
    if k=='pane': return pane(p)
    if k=='picture': return block(b'PIC2',pane(p)+P('HHHH4H8h4I',0,p['seen'],p['look'],0,*p['slots'],*p['on'],*p['inks']),4)
    if k=='window': return block(b'WIN2',pane(p)+B(bytes(16))+P('4HBB4HHHH4H4I',*p['edges'],p['turned'],0,*p['area'],p['seen'],p['look'],0,*p['slots'],*p['inks']),4)
    s=p['text']
    return block(b'TBX2',pane(p)+P('HHHhhHHBBIIBBHHH',0,p['seen'],p['look'],p['apart'],p['line'],*p['letter'],*p['bind'],p['inks'][0],p['inks'][1],p['tied'],0,0,p['room'],len(s))+B(s),4)
def tree(p):
    o=one(p)
    if p['below']: o+=tag(b'BGN1')+P('I',8)+join([tree(q) for q in p['below']])+tag(b'END1')+P('I',8)
    return o
def screen(w,h,colour,pictures,fonts,mats,panes):
    b=block(b'INF1',P('HHI',w,h,colour),16)
    b+=refs(b'TEX1',pictures)
    b+=refs(b'FNT1',fonts)
    if mats: b+=materials(mats)
    b+=join([tree(p) for p in panes])+tag(b'EXT1')+P('I',8)
    return tag(b'SCRN')+tag(b'blo2')+P('II',32+len(b),0)+B(bytes(16))+b

# ---- Movements
def file(kind,name,body):
    b=block(name,body); return tag(b'J3D1')+tag(kind)+P('II',32+len(b),1)+B(b'SVR1'+bytes([255]*12))+b
class Pool:
    """Values of a list, each row where it stands already or at the end."""
    def __init__(s,f): s.f=f; s.l=[]
    def put(s,v): s.l+=v; return len(s.l)-len(v)
    def body(s): return P('%d%s'%(len(s.l),s.f),*s.l)
def track(R,pool,frames,value,steep):
    """A value that stays, or goes from key to key: (keys, place, kind)."""
    n=R.choice([1,1,2,2,3,5]); w=pool.f=='h'
    if R.random()<.06: return (0,0,0)
    if n==1: return (1,pool.put([value()]),0)
    times=sorted(R.sample(range(frames+1),min(n,frames+1))) if R.random()<.8 else [0,frames]
    n=len(times); kind=R.choice([0,0,1]); v=[]
    for t in times:
        s=lambda: steep() if R.random()<.7 else 0
        v+=[t if w else float(t),value(),s()]+([s()] if kind else [])
    if n==1: v=v[1:2]; kind=0
    return (n,pool.put(v),kind)
def sectioned(head,parts):
    """The offsets and then what stands there. [head] is what goes before them, without the eight bytes of the block's own head."""
    at=8+len(head)+4*len(parts); off=[]; body=B()
    for p in parts:
        if p is None: off.append(0); continue
        body=pad(body); off.append(at+len(body)); body+=p
    return head+join([P('I',o) for o in off])+body
def bck(R,frames,count,span):
    S,T,M=Pool('f'),Pool('h'),Pool('f'); rows=B(); bits=R.choice([0,0,1,2])
    for _ in range(count):
        for a in range(3):
            rows+=P('3H',*track(R,S,frames,lambda:f32(R.uniform(.2,2)),lambda:f32(R.uniform(-.2,.2))))
            rows+=P('3H',*track(R,T,frames,lambda:R.randrange(-32768>>bits,32767>>bits),lambda:R.randrange(-900,900)))
            rows+=P('3H',*track(R,M,frames,lambda:f32(R.uniform(-span,span)),lambda:f32(R.uniform(-9,9))))
    return file(b'bck1',b'ANK1',sectioned(B(bytes([2,bits]))+P('hHHHH',frames,count,len(S.l),len(T.l),len(M.l)),[rows,S.body(),T.body(),M.body()]))
def inks_of(R,frames,count,least,most,tail=None):
    Q=[Pool('h') for _ in range(4)]; rows=B()
    for i in range(count):
        for q in Q: rows+=P('3H',*track(R,q,frames,lambda:R.randrange(least,most),lambda:R.randrange(-40,40)))
        if tail: rows+=B(bytes([tail[i],0,0,0]))
    return rows,[q.body() for q in Q]
def bpk(R,frames,which,all):
    rows,q=inks_of(R,frames,len(which),-20,280)
    return file(b'bpk1',b'PAK1',sectioned(B(bytes([2,0,0,0]))+P('hH4H',frames,len(which),0,0,0,0),[rows,P('%dH'%len(which),*range(len(which))),names([all[i] for i in which]),*q]))
def brk(R,frames,which,slots,which_k,slots_k,all):
    rows,q=inks_of(R,frames,len(which),-1100,1100,slots); rows_k,k=inks_of(R,frames,len(which_k),-20,280,slots_k)
    return file(b'brk1',b'TRK1',sectioned(B(bytes([2,0]))+P('hHH8H',frames,len(which),len(which_k),*[0]*8),
      [rows,rows_k,P('%dH'%len(which),*range(len(which))),P('%dH'%len(which_k),*range(len(which_k))),names([all[i] for i in which]),names([all[i] for i in which_k]),*q,*k]))
def btk(R,frames,which,slots,all):
    S,T,M=Pool('f'),Pool('h'),Pool('f'); rows=B(); bits=R.choice([0,0,1])
    for _ in which:
        for a in range(3):
            rows+=P('3H',*track(R,S,frames,lambda:f32(R.uniform(.2,3)),lambda:f32(R.uniform(-.2,.2))))
            rows+=P('3H',*track(R,T,frames,lambda:R.randrange(-32768>>bits,32767>>bits),lambda:R.randrange(-900,900)))
            rows+=P('3H',*track(R,M,frames,lambda:f32(R.uniform(-2,2)),lambda:f32(R.uniform(-.1,.1))))
    b=sectioned(B(bytes([2,bits]))+P('hHHHH',frames,len(which)*3,len(S.l),len(T.l),len(M.l)),
      [rows,P('%dH'%len(which),*range(len(which))),names([all[i] for i in which]),B(bytes(slots)),P('%df'%(3*len(which)),*[.5]*(3*len(which))),S.body(),T.body(),M.body(),None,None]+[None]*9)
    return file(b'btk1',b'TTK1',b)
def btp(R,frames,which,slots,all,pictures):
    V=[]; rows=B()
    for s in slots:
        n=R.randrange(1,frames+1); rows+=P('HHBBH',n,len(V),s,255,0xffff); V+=[R.randrange(pictures) for _ in range(n)]
    return file(b'btp1',b'TPT1',sectioned(B(bytes([2,255]))+P('hHH',frames,len(which),len(V)),[rows,P('%dH'%len(V),*V),P('%dH'%len(which),*range(len(which))),names([all[i] for i in which])]))
def bva(R,frames,count):
    V=[]; rows=B()
    for _ in range(count): n=R.randrange(1,frames+1); rows+=P('HH',n,len(V)); V+=[R.randrange(2) for _ in range(n)]
    return file(b'bva1',b'VAF1',sectioned(B(bytes([2,255]))+P('hHH',frames,count,len(V)),[rows,B(bytes(V))]))
def bxk(R,frames,groups):
    rows,q=inks_of(R,frames,len(groups),-20,280); ix=B(); l=[]
    for g in groups: ix+=P('HHI',len(g),0xffff,len(l)); l+=g
    return file(b'bxk1',b'VCK1',sectioned(B(bytes([2,0]))+P('hHHHHHH',frames,len(groups),0,0,0,0,0),[rows,None,ix,None,P('%dH'%len(l),*l),None,*q]))

# ---- Fonts
def font(R):
    """A font of made-up letters: how wide each is, where it stands on its pictures, and by which ways it is found."""
    a,d=R.randrange(8,26),R.randrange(0,9); w=R.randrange(6,30); cw,ch=R.randrange(6,33),R.randrange(6,33); across,down=R.randrange(1,8),R.randrange(1,8)
    size=32*R.randrange(1,4); n=0x5f
    inf=block(b'INF1',P('6H',0,a,d,w,R.randrange(10,40),R.choice([0,3,n-1])),32)
    wid=block(b'WID1',P('HH',0,n-1)+B(bytes(v for _ in range(n) for v in (R.randrange(0,4),R.randrange(4,w+6)))),32)
    way=R.randrange(3)
    if way==0: maps=[block(b'MAP1',P('4H',0,32,126,0)+P('H',0),32)]
    elif way==1:
        l=list(range(n)); R.shuffle(l); maps=[block(b'MAP1',P('4H',2,32,126,n)+P('%dH'%n,*l),32)]
    else:
        at=R.randrange(40,100); l=sorted(R.sample(range(at,127),R.randrange(1,127-at))); maps=[block(b'MAP1',P('4H',0,32,at-1,0)+P('H',0),32),
          block(b'MAP1',P('4H',3,at,126,len(l))+join([P('HH',c,R.randrange(n)) for c in l]),32)]
    cut=R.choice([n,n,40]); gl=[]
    for lo,hi in ([(0,n-1)] if cut==n else [(0,cut-1),(cut,n-1)]):
        pages=(hi-lo)//(across*down)+1
        gl.append(block(b'GLY1',P('4HI6H',lo,hi,cw,ch,size,1,across,down,R.choice([128,256,512]),R.choice([64,128,256]),0xffff)+B(bytes(size*pages)),32))
    bl=[inf,*gl,*maps,wid]; b=join(bl)
    return P('Q',int.from_bytes(b'FONTbfn1','big'))+P('II',32+len(b),len(bl))+B(bytes(16))+b

# ---- A whole case
def case(R):
    few=R.random()<.3
    pics=[b'p%d.bti'%i for i in range(R.randrange(1,9))]; sizes=[(R.choice([4,8,16,20,32,64,100,128]),R.choice([4,8,16,24,32,64])) for _ in pics]
    images=[image(w,h,R.choice([0,1,2,3,6,14]),R.randrange(2)) for w,h in sizes]
    lost=R.randrange(len(pics)) if R.random()<.15 and len(pics)>1 else None
    fonts=[b'f%d.bfn'%i for i in range(R.randrange(0,3))]
    col=lambda:R.choice([0xffffffff,0xffffff00|R.randrange(256),R.randrange(1<<32),R.randrange(1<<32)])
    may=lambda x,p=.25: None if R.random()<p else x
    num=lambda a:f32(R.choice([0,R.uniform(-a,a),R.uniform(-a,a),float(R.randrange(-9,9))]))
    def look(i):
        nt=R.choice([0,1,1,1,2,3,4]); ng=R.choice([nt,nt,nt,R.randrange(0,5)]); ns=R.choice([1,1,2,3,4,5,8,9,16,None]) if R.random()<.5 else (1 if ng==1 else min(ng+1,16))
        st=[may((*[R.randrange(16) for _ in range(4)],R.choice([0,0,1,8,9,10,15]),R.randrange(4),R.randrange(4),R.randrange(2),R.randrange(4),*[R.randrange(8) for _ in range(4)],R.choice([0,0,1,8,11,14]),R.randrange(4),R.randrange(4),R.randrange(2),R.randrange(4)),.1) for _ in range(ns or 1)]
        return dict(name=b'look%d'%i,mode=R.choice([1,4]),cull=may(R.randrange(3)),nchan=R.choice([0,1,1,2]),ngen=ng,nstage=ns,alpha=R.choice([0,1,1,1]),inks=[may(col(),.1),may(col())],chans=[may(R.randrange(4)) for _ in range(4)],
          gens=[(R.choice([0,1]),R.choice([4,4,5]),R.choice([60,30+3*g])) for g in range(ng)],frames=[may((R.randrange(2),R.randrange(3),(num(1),num(1),0.0),(num(3),num(3),num(400),num(2),num(2))),.4) for _ in range(ng)],
          texs=[None if R.random()<.05 else R.randrange(len(pics)) for _ in range(nt)],font=may(R.randrange(len(fonts)),.1) if fonts else None,konst=[may(col()) for _ in range(4)],
          ksel=[R.choice([255,R.randrange(32)]) for _ in range(16)],asel=[R.choice([255,R.randrange(32)]) for _ in range(16)],orders=[may((R.choice([255,R.randrange(8)]),R.choice([255,R.randrange(8)]),R.choice([4,255]))) for _ in st],
          regs=[may(tuple(R.choice([R.randrange(256),R.randrange(-1024,1024)]) for _ in range(4))) for _ in range(4)],stages=st,swaps=[may((R.randrange(4),R.randrange(4)),.5) for _ in st],
          tables=[may(tuple(R.randrange(4) for _ in range(4))) for _ in range(4)],test=may((R.randrange(8),R.randrange(256),R.randrange(4),R.randrange(8),R.randrange(256),0,0,0)),blend=may((1,R.choice([4,1]),R.choice([1,5]),R.randrange(16))))
    mats=[look(i) for i in range(R.randrange(1,12))]
    joints=R.randrange(1,12); corners=R.randrange(1,20); marks=R.randrange(1,8); total=[0]; flat=[]
    def one_pane(depth):
        total[0]+=1; kind=R.choice(['pane','picture','picture','picture','window','text']) ; n=total[0]
        p=dict(kind=kind,joint=R.choice([0xffff,R.randrange(joints)]),shown=R.choice([1,1,1,1,0]),base=R.randrange(9),tag=int.from_bytes(b'P%07d'%n if R.random()<.5 else b'p%d'%n,'big'),word=R.choice([0,int.from_bytes(b'w%d'%n,'big')]),
          size=(num(300) if R.random()<.05 else f32(R.uniform(0,400)),f32(R.choice([R.uniform(0,300),float(R.randrange(200))]))),scale=(1.0,1.0) if R.random()<.5 else (f32(R.uniform(.1,2)),f32(R.uniform(.1,2))),
          turn=(0.0,0.0,0.0) if R.random()<.5 else (R.choice([0.0,num(360)]),R.choice([0.0,num(360)]),num(400)),at=(num(400),num(300)),look=may(R.randrange(len(mats)),.08),seen=R.choice([0xffff,R.randrange(marks)]),below=[])
        if p['look'] is None: p['look']=0xffff
        p['slots']=[R.choice([0xffff,R.randrange(corners)]) for _ in range(4)]; p['inks']=[col() for _ in range(4)]
        p['on']=[0,0,256,0,0,256,256,256] if R.random()<.4 else [R.randrange(-600,600) for _ in range(8)]
        p['edges']=[R.randrange(len(mats)) if R.random()<.95 else 0xffff for _ in range(4)]; p['turned']=R.randrange(256); p['area']=[R.randrange(0,40),R.randrange(0,40),R.randrange(0,200),R.randrange(0,200)]
        p['apart']=R.randrange(-3,6); p['line']=R.randrange(5,40); p['letter']=(R.randrange(4,40),R.randrange(4,40)); p['bind']=(R.randrange(3),R.randrange(3))
        t=b''
        for _ in range(R.randrange(0,40)):
            r=R.random()
            if r<.84: t+=bytes([R.randrange(32,127)])
            elif r<.9: t+=b'\n'
            elif r<.93: t+=bytes([R.choice([8,9,13,0x1c,0x1d,0x1e,0x1f])])
            else: t+=b'\x1b'+R.choice([b'CC[%08X]'%col(),b'GC[%08X]'%col(),b'CC[%06x]'%R.randrange(1<<24),b'CC',b'CC[12]',b'FX[%d]'%R.randrange(4,40),b'FY[%d]'%R.randrange(4,40),b'FX',b'SH[%d]'%R.randrange(-4,9),b'SV[%d]'%R.randrange(5,40),b'CU[%d]'%R.randrange(9),
              b'CD[%d]'%R.randrange(9),b'CL[%d]'%R.randrange(9),b'CR',b'LU',b'LD',b'ST[%d]'%R.randrange(0,90),b'GM[0]',b'GM[1]',b'GM',b'HM',b'ZZ',b'\x01',b'FX[a]',b'FX[9'])
        p['tied']=R.randrange(2); p['text']=t; p['room']=R.choice([0xffff,0xffff,len(t)+1,max(len(t)-5,0),0])
        flat.append(p)
        while depth<6 and total[0]<(4 if few else 40) and R.random()<.5: p['below'].append(one_pane(depth+1))
        return p
    top=[one_pane(0) for _ in range(R.randrange(1,3 if few else 9))]
    flags=R.choice([0x40000,0x40000,0x20000,0x100000])
    b=screen(R.choice([640,608,100]),R.choice([480,448,77]),R.choice([0,0,col()]),pics,fonts,mats,top)
    # which slots each material has, after the flags
    for m in mats:
        want=max(m['nstage'] if m['nstage'] is not None else 0,sum(t is not None for t in m['texs']),flags>>16); m['most']=next(x for x in (1,2,4,8,16) if want<=x)
        # the pictures that come to stand there: those up to the first one that is missing
        k=0
        while k<min(len(m['texs']),want,8,m['most']) and m['texs'][k] is not None and m['texs'][k]!=lost: k+=1
        m['there']=k
    moves=[]; every=[m['name'] for m in mats]
    def some(p=.5): return [i for i in range(len(mats)) if R.random()<p] or [0]
    frames=R.randrange(2,40)
    if R.random()<.7: moves.append((0,bck(R,frames,joints,200)))
    for _ in range(R.choice([0,0,1,2])): moves.append((R.choice(flat)['tag'],bck(R,frames,joints,60)))
    if R.random()<.6: moves.append((0,bpk(R,frames,some(),every)))
    if R.random()<.6:
        w=some(); moves.append((0,btk(R,frames,w,[R.randrange(8) for _ in w],every)))
    if R.random()<.5:
        w,k=some(),some(); moves.append((0,brk(R,frames,w,[R.randrange(4) for _ in w],k,[R.randrange(4) for _ in k],every)))
    if R.random()<.4 and lost is None:
        w=some(); moves.append((0,btp(R,frames,w,[R.randrange(4) for _ in w],every,len(pics))))
    if R.random()<.4: moves.append((0,bva(R,frames,marks)))
    if R.random()<.4:
        g=[R.sample(range(corners),R.randrange(1,corners+1)) for _ in range(R.randrange(1,5))]; moves.append((0,bxk(R,frames,g)))
    # What is done to the panes before each picture: (what, pane, four numbers).
    times=[]; steps=R.choice([1,3,6])
    for t in range(steps):
        now=[f32(R.choice([float(t*3),R.uniform(-1,frames+3),float(R.randrange(frames+1))])) for _ in moves]; acts=[]
        for _ in range(R.choice([0,2,6]) if t else R.choice([0,0,4])):
            i=R.randrange(len(flat)); p=flat[i]; k=R.choice([7,*range(14)]); a=[num(200),num(200),num(200),num(200)]; w=[0,0,0,0]
            if k==0: w=[R.randrange(256),0,0,0]
            elif k==1: w=[R.randrange(2),0,0,0]
            elif k==3: w=[0,0,R.randrange(3),0]
            elif k==8: w=[R.randrange(9),0,0,0]
            elif k==9: w=[R.randrange(2),R.randrange(2),0,0]
            elif k==10:
                if p['kind']!='picture' or p['look']==0xffff: continue
                m=mats[p['look']]
                if not (m['ngen'] and m['there']): continue
                w=[R.randrange(len(pics)-(lost is not None)),0,0,0]
            elif k==11:
                if p['kind']=='pane' : continue
                if p['kind']=='window':
                    if 0xffff in p['edges']: continue
                elif p['look']==0xffff: continue
                elif p['kind']=='picture':
                    m=mats[p['look']]; g=m['ngen']
                    if (2 if g==1 else g+2)>m['most']: continue
                w=[R.choice([0,col()]),R.choice([0xffffffff,col()]),0,0]
            elif k==12:
                if p['kind']!='picture': continue
                w=[col() for _ in range(4)]
            if k in (0,2,3,4) and R.random()<.1: i=0x7fffffff
            acts.append((k,i,a,w))
        times.append((now,acts))
    imgs=[(n,x) for i,(n,x) in enumerate(zip(pics,images)) if i!=lost]; fs=[(n,font(R)) for n in fonts]
    # The case: a head of words with offsets, and what stands there.
    parts=[]; at=0
    def put(x):
        nonlocal at
        x=pad(x,32); o=at; parts.append(x); at+=len(x); return o
    words=[flags,put(b),len(b),len(moves)]
    for t,m in moves: words+=[t>>32,t&0xffffffff,put(m)]
    words+=[len(imgs)+len(fs)]
    for n,x in imgs+fs: words+=[put(B(n+bytes(16-len(n)))),put(x)]
    words+=[len(times)]
    for now,acts in times:
        words+=[struct.unpack('I',struct.pack('f',x))[0] for x in now]+[len(acts)]
        for k,i,a,w in acts: words+=[k,i,*[struct.unpack('I',struct.pack('f',x))[0] for x in a],*w]
    return P('I',len(words))+P('%dI'%len(words),*words)+join(parts)
if __name__=='__main__':
    seed,count,out=int(sys.argv[1]),int(sys.argv[2]),sys.argv[3]; l=[]
    for i in range(count): c=case(random.Random(seed*100003+i)); l+=[P('I',len(c)),c]
    x=P('I',count)+join(l); open(out+'.big','wb').write(x.b); open(out+'.little','wb').write(x.l)
