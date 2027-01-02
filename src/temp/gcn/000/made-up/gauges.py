# gauges.py <seed> <count> <out> [play.txt ...]: made-up screens over a floor, with the names of panes that the original's code asks
# for, and what they are told in each tick, out of the recorded plays or made up: <out>.big and <out>.little, as screens.py does.
import random,re,struct,sys,os
sys.path.insert(0,os.path.dirname(os.path.realpath(__file__)))
from screens import B,P,pad,join,image,screen,f32
DIGITS=[b'%s_32.bti'%c for c in (b'0',b'1',b'2',b'3',b'4',b'5',b'6',b'7',b'8',b'9',b'h')]
ICONS=[b'toumei_piki.bti']+[b'%s_%s64.bti'%(a,b) for a in (b'bp',b'rp',b'yp',b'blp',b'wp') for b in (b'l',b'b',b'f')]+[b'cha_l.bti',b'cha_b.bti',b'cha_f.bti']
# '-' begins a plain pane, and what stands in brackets hangs in it.
SCREENS={b'doping.blo':'-Nall(-Nspray0(toyo_13 jb_r dr_r dr_l dr_c) -Nspray1(toyo_12 jb_y dy_r dy_l dy_c) -Njujikey(x1 x2))',
 b'orima.blo':'-life(x1 mete) -na_i(navi_i navi2_i navi3_i navi navi2 navi3 x2) -li_i(pin1 pin2 x3)',
 b'cave_pikmin.blo':'-Nx(piki c_mr c_mc c_ml x1 c_lr c_lc c_ll) -Ndayicon(-Nfinalf(x2) Pchika dc_r dc_l dc_c dcsr dcsl dcsc)',
 b'gr_pikmin.blo':'-Nx(piki c_mr c_mc c_ml x1 c_lr c_lc c_ll) -Ny(x2 dc_r dc_l dc_c dcsr dcsl dcsc c_s1 c_sr c_sl c_sc)',
 b'grand_cave_poko.blo':'-Npoko(x1 POKOS x2)',b'sun_meter.blo':'x1 -Nm(stat goal -suni(sun1 sun2) x2)',b'sensor.blo':'-Nsensor(x1 -Nhari(x2 x3) x4(x5))'}
def made(R,name):
    """A screen, and how many pictures it has."""
    text=SCREENS[name].replace('POKOS',' '.join(f'Ppoko0{i if i<10 else "A"}' for i in range(1,R.randrange(3,11)))); pics=[b'0_32.bti',b'rp_l64.bti',b'h_32.bti',b'1_32.bti']; mats=[]
    col=lambda:R.choice([0xffffffff,0xffffff00|R.randrange(256),R.randrange(1<<32)])
    def look():
        n=len(mats); ns=R.choice([1,1,2]); mats.append(dict(name=b'l%d'%n,mode=4,cull=0,nchan=1,ngen=1,nstage=ns,alpha=1,inks=[0xffffff00|R.choice([255,255,R.randrange(256)]),None],chans=[1,R.choice([0,1]),None,None],gens=[(1,4,60)],frames=[],
          texs=[R.randrange(len(pics))],font=None,konst=[None]*4,ksel=[255]*16,asel=[255]*16,orders=[(0,0,4)]+[(255,255,4)]*(ns-1),regs=[tuple(R.randrange(256) for _ in range(4)) for _ in range(4)],stages=[(15,8,10,15,0,0,0,1,0,7,4,5,7,0,0,0,1,0)]*ns,
          swaps=[(0,0)]*ns,tables=[(0,1,2,3)]*4,test=(6,1,0,3,0,0,0,0),blend=(1,4,5,5)))
        return n
    def pane(tag,kind):
        w,h=f32(R.choice([20,32,R.uniform(4,90)])),f32(R.choice([20,32,R.uniform(4,90)])); t=f32(R.uniform(-30,30)) if R.random()<.2 else 0.0
        p=dict(kind='picture' if kind else 'pane',joint=0xffff,shown=R.choice([1]*9+[0]),base=R.choice([4,4,4,R.randrange(9)]),tag=int.from_bytes(tag.encode(),'big'),word=0,size=(w,h),scale=(1.0,1.0) if R.random()<.7 else (f32(R.uniform(.3,1.5)),f32(R.uniform(.3,1.5))),
          turn=(0.0,0.0,t),at=(f32(R.uniform(-200,200)),f32(R.uniform(-150,150))),look=0xffff,seen=0xffff,below=[])
        if kind: p.update(look=look(),slots=[0xffff]*4,inks=[col() for _ in range(4)],on=R.choice([[0,0,256,0,0,256,256,256],[R.randrange(-600,600) for _ in range(8)]]))
        return p
    top=[]; rows=[top]; extra=[0]
    for w in re.findall(r'-?\w+|[()]',text):
        if w=='(': rows.append(rows[-1][-1]['below'])
        elif w==')': rows.pop()
        else:
            while R.random()<.1: extra[0]+=1; rows[-1].append(pane('z%d'%extra[0],R.random()<.8))
            rows[-1].append(pane(w.lstrip('-'),w[0]!='-'))
    return screen(608,448,R.choice([0,0,col()]),pics,[b'f0.bfn'],mats,top)
bits=lambda x:struct.unpack('I',struct.pack('f',x))[0]
def reading(r): return [bits(r['sun']),r['day'],r['all'],r['floor'],r['out'],r['money']]+[x for p in r['who'] for x in p]+[r['far'],r['radar'],*r['flags']]
def walk(R,play):
    """What is told from tick to tick: out of a play's lines, or made up with much that changes."""
    r=dict(sun=f32(R.random()),day=R.randrange(30),all=R.randrange(1000),floor=R.randrange(1,16),out=R.randrange(101),money=R.randrange(12000),who=[[bits(1.0),R.randrange(50),R.randrange(19),R.randrange(12),R.randrange(12),1],[bits(1.0),R.randrange(50),R.randrange(19),R.randrange(12),R.randrange(12),0]],
      far=bits(900.0),radar=R.randrange(3),flags=[R.randrange(2),R.randrange(2),R.randrange(2),0,0,0,R.randrange(2),R.randrange(2),1,0,0]); speed=f32(R.choice([.0005,.001,.01])); life=[1.0,1.0]; busy=R.choice([.02,.1,.3]); leads=0; film=0
    lines=iter(play or []); far=900.0
    while True:
        if play:
            l=next(lines,None)
            if l is None: return
            w=[int(x,16) for x in l]; r.update(out=w[0],all=w[1],floor=w[2],money=w[3],who=[w[4:10],w[10:16]],far=w[16],radar=w[17]); r['flags'][2],r['flags'][4],r['flags'][5]=w[18:21]; r['flags'][0]=1; r['flags'][3]=0
        else:
            hit=lambda p=busy:R.random()<p
            r['sun']=f32((r['sun']+speed)%1.0)
            for k,most in (('out',101),('all',2000),('money',R.choice([99,12000,200000]))):
                if hit(): r[k]=max(0,min(most,r[k]+R.choice([-1,1,1,R.randrange(-40,40)]))) if R.random()<.9 else R.randrange(most)
            if hit(.01): r['floor']=R.randrange(1,30)
            if hit(.01): r['day']=R.randrange(1,120)
            if hit(.03): leads^=1
            for i,w in enumerate(r['who']):
                if hit(.05): life[i]=max(0.0,life[i]-R.choice([.1,.05,.3])) if R.random()<.8 else 1.0
                w[0]=bits(life[i]); w[5]=int(i==leads)
                for k,most in ((1,101),(2,19),(3,100),(4,100)):
                    if hit(): w[k]=max(0,min(most-1,w[k]+R.choice([-1,1,1,R.randrange(-9,9)])))
            if hit(.05): r['radar']=R.choice([0,0,1,1,2,2,2,3,4,5])
            far=max(-130000.0 if hit(.01) else -20.0,min(900.0,far+R.uniform(-60,55))); far=max(far,-20.0) if not hit(.01) else far; r['far']=bits(f32(far if r['radar']==2 else 900.0))
            r['flags'][3]=int(hit(.02)); r['flags'][5]=int(hit(.02)); r['flags'][9]=int(hit(.02)); r['flags'][10]=int(hit(.02))
            for k in (0,1,2,4,6,7,8):
                if hit(.01): r['flags'][k]^=1
        if film: film-=1
        elif R.random()<.01: film=R.randrange(1,20)
        yield film>0,reading(r)
def case(R,play):
    is_cave=1 if play else R.randrange(2); want=[b'doping.blo',b'orima.blo',b'cave_pikmin.blo',b'grand_cave_poko.blo',b'sensor.blo'] if is_cave else [b'sun_meter.blo',b'doping.blo',b'orima.blo',b'gr_pikmin.blo',b'sensor.blo']
    parts=[]; at=0
    def put(x):
        nonlocal at
        x=pad(x,32); o=at; parts.append(x); at+=len(x); return o
    from screens import font
    files=[(n,made(R,n)) for n in want]+[(n,image(R.choice([16,32,64]),R.choice([16,32]),R.choice([0,2,3,6,14]),R.randrange(2))) for n in DIGITS+ICONS]+[(b'f0.bfn',font(R))]
    words=[is_cave,R.randrange(1<<32),len(files)]
    for n,x in files: words+=[put(B(n+bytes(32-len(n)))),put(x)]
    g=walk(R,play); film,first=next(g); words+=first; rows=[]; fade=10
    most=len(play) if play else R.choice([60,150,300])
    for t,(film,r) in enumerate(g):
        if t>=most: break
        way=1 if t<fade else 0
        if t>=most-8: way=3 if t==most-8 else 2
        rows+=[way,int(film),*r]
    words+=[len(rows)//(len(first)+2)]+rows
    return P('I',len(words))+P('%dI'%len(words),*words)+join(parts)
if __name__=='__main__':
    seed,count,out=int(sys.argv[1]),int(sys.argv[2]),sys.argv[3]; plays=[]
    for f in sys.argv[4:]:
        l=[x.split()[2:] for x in open(f,errors='replace') if x.startswith('gauge 0')]
        for i in range(0,len(l)-50,400): plays.append(l[i:i+400])
    l=[]
    for i in range(count):
        R=random.Random(seed*100003+i); c=case(R,plays[i] if i<len(plays) else None); l+=[P('I',len(c)),c]
    x=P('I',count)+join(l); open(out+'.big','wb').write(x.b); open(out+'.little','wb').write(x.l)
