# world.py <seed> <out.iso>: a made-up copy with one small cave that can be played: rooms, bodies, movements and lists.
# All of it is invented here, and nothing comes from a game.
import os,random,sys,math
from worldlib import *
seed=int(sys.argv[1]); R=random.Random(seed); files={}
# A wild copy has what the real one has more of: every kind of ground, movements with many keys, plants and eggs.
WILD=len(sys.argv)>3; Z=random.Random(seed*77)
# With `beasts` as the fourth word it has every kind that the folder beasts has a file for, each in a cave of its own and all
# mixed in the caves zoo_N. SHARE of a file: NAME.py has `remains`, what is left of it, and make(w), which writes its files.
BEASTS={}
if len(sys.argv)>4 and sys.argv[4]=='beasts':
    import importlib.util,glob,os
    for p in sorted(glob.glob(os.path.join(os.path.dirname(os.path.abspath(__file__)),'beasts','*.py'))):
        n=os.path.basename(p)[:-3]
        if len(sys.argv)>5 and n not in sys.argv[5].split(','): continue
        s=importlib.util.spec_from_file_location('beast_'+n,p); m=importlib.util.module_from_spec(s); s.loader.exec_module(m); BEASTS[n]=m
TX=rooms.pictures(); MA=rooms.looks(); LOOKS=dict(MA)
def paint(name,c): LOOKS[name]=dict(MA['stem'],konst=[(*c,255)])
paint('red',(226,60,44)); paint('blue',(60,96,230)); paint('yellow',(238,214,60)); paint('black',(90,50,130)); paint('white',(240,240,236)); paint('skin',(236,190,150)); paint('green',(90,190,80)); paint('glow',(255,240,160))
LOOKS['lambert4']=MA['cap']
for c in ('blue','red','yellow'): LOOKS['bpel1']=LOOKS[c]
paint('mitu1',(250,200,60))
eof=lambda n=40:('{_eof}'+NL)*n
# ---- Bodies. Joint 0 stands on the ground, and each movement turns the joints of its body.
def small_body(look,scale=1.,nose=True):
    b=Body(); m=b.m; s=scale
    root=b.joint('center_j',ball=(14*s,-6*s,0,-6*s,6*s,16*s,6*s)); body=b.joint('bodyjnt',root,(0,2*s,0)); head=b.joint('headjnt',body,(0,6*s,0))
    b.joint('happajnt1',head,(0,5*s,0)); h3=b.joint('happajnt3',len(m.joints)-1,(0,6*s,0))
    arm=b.joint('rhandjnt',body,(-3*s,4*s,1*s)); b.joint('lhandjnt',body,(3*s,4*s,1*s)); l=b.joint('rfootjnt',body,(-1.5*s,0,0)); r=b.joint('lfootjnt',body,(1.5*s,0,0))
    tube(m,look,body,[(1.2*s,0),(2.2*s,3*s),(1.6*s,6*s)],n=8); dome(m,look,head,2.8*s,4*s,1,n=10,k=4); dome(m,look,head,2.8*s,2*s,1,n=10,k=3,under=True)
    tube(m,'green',head,[(.3*s,3.5*s),(.3*s,11*s)],n=5)
    for j in (arm,arm+1): tube(m,look,j,[(.6*s,-3*s),(.6*s,0)],n=5)
    for j in (l,r): tube(m,look,j,[(.7*s,-2*s),(.7*s,0)],n=5)
    return b
from rooms import dome,tube
def leafy(kind):
    b=Body(); j=b.joint('root'); tube(b.m,'green',j,[(.4,0),(1.6+kind,1),(.2,3+kind)],n=6); return build(b,LOOKS,TX)
def plain(names,size=10,look='stem',h=12):
    """A body with any joints that are asked for, in a row under the first."""
    b=Body(); root=b.joint(names[0],ball=(size*1.5,-size,0,-size,size,h,size)); dome(b.m,look,root,size,h,1,n=8,k=3)
    for n in names[1:]: b.joint(n,root,(0,h*.5,0))
    return b
def bulborb():
    b=Body(); m=b.m; root=b.joint('root',ball=(40,-22,0,-26,22,34,26)); body=b.joint('kosi',root,(0,14,0)); head=b.joint('kubi',body,(0,2,12)); ago=b.joint('ago',head,(0,-4,6)); b.joint('me_L',head,(5,8,3)); b.joint('me_R',head,(-5,8,3))
    L=b.joint('asiL',root,(8,12,0)); Q=b.joint('asiR',root,(-8,12,0)); b.joint('kutiL',ago,(4,0,8)); b.joint('kamu',ago,(0,0,10))
    dome(m,'lambert4',body,14,14,2); dome(m,'stem',body,14,6,1,under=True); dome(m,'stem',head,10,9,1); dome(m,'stem',ago,8,4,1,under=True)
    for j in (L,Q): tube(m,'stem',j,[(3,-12),(2.4,0)],n=6)
    for j in (4,5): dome(m,'white',j,2.4,4,1,n=6,k=3)
    return b
def moves(b,seed,base=0.0):
    """A pose for each joint and frame: the parts sway round their places."""
    J=b.m.joints; r=random.Random(seed); amp=[(r.uniform(-4000,4000),r.uniform(-3000,3000),r.uniform(-4000,4000),r.choice([1,1,2])) for _ in J]; hop=r.uniform(0,2)
    def pose(n):
        def at(j,f):
            s=math.sin(2*math.pi*f/max(1,n-1)*amp[j][3]); t=J[j]['t']; q=J[j]['r']; q=[x-65536 if x>32767 else x for x in q]
            if j==0: return (1,1,1),(0,0,0),(t[0],t[1]+hop*abs(s),t[2])
            return (1,1,1),tuple(a+w*s for a,w in zip(q,amp[j])),t
        return at
    return pose
def movement(b,seed,n): return bca(len(b.m.joints),n,moves(b,seed)(n))
# ---- Captains and Pikmin
NAMES='akubi asibumi attack1 chatting damage dead dead2 dead3 esa fall fue furimuku gakkari gattu getup gfuri1 gfuri2 gnuke growup1 growup2 hnoboru iraira jhit jkoke job1 job2 korobu kuttuku nigeru run2 walk wait kizuku throw throwwait rolljmp hang tyakusui oboreru sizumu pickloop pick_put nuku nuku3 nukareru nukare3 kaifuku kaifuku3 kaifuku2 mizuage jump jumpb1 jumpr1 sagasu sagasu2 mizunomi suwaru neru horu dosin korobu2 gasdead gdead suwareru punch punch2 punch3'.split()
LOOPS=set('chatting dead fall fue hnoboru jhit korobu kuttuku nigeru run2 walk wait throwwait rolljmp hang oboreru pickloop mizunomi neru asibumi attack1 job2 sagasu suwaru horu'.split())
FEET=set('walk run2 nigeru asibumi jump'.split())
CHIPS=set('kuttuku job2 attack1 horu'.split())
piki={}; texts={}
def move_list(names,loops,body,place,seed,folder):
    l=[]
    for i,n in enumerate(names):
        r=random.Random(seed*100+i); k=r.choice([16,20,24,30]); keys=[]
        if n in loops: keys+=[(4,0),(k-5,1)]
        keys+=[(k//2,2),(k//2+3,3)]
        if n in FEET: keys+=[(k//4,200),(k*3//4,201)]
        if WILD and folder=='motion/': keys+=[(Z.randrange(1,k),Z.randrange(202,212)) for _ in range(Z.randrange(3))]
        if BEASTS and n in CHIPS: keys.append((k//2+1,100))
        keys=sorted(keys); l.append((n+'.bca',keys)); place[f'{folder}{n}.bca']=movement(body,seed*100+i,k+1)
    return motions(l)
cap=small_body('skin',1.1); piki['orima_model/orima1.bmd']=build(cap,LOOKS,TX); piki['orima_model/orima3.bmd']=build(small_body('blue',1.1),LOOKS,TX); piki['orima_model/syatyou.bmd']=build(small_body('white',1.1),LOOKS,TX)
for n,c in zip('piki_p2_blue piki_p2_red piki_p2_yellow piki_p2_white piki_p2_black piki_kochappy piki_ninjin'.split(),'blue red yellow white black cap skin'.split()): piki[f'piki_model/{n}.bmd']=build(small_body(c,1.1),LOOKS,TX)
for i,n in enumerate('leaf bud flower bud_red flower_red'.split()): piki[f'happa_model/{n}.bmd']=leafy(i%3)
for n in ('cursor','marker'): piki[f'cursor/{n}.bmd']=build(plain(['root'],8,'glow',3),LOOKS,TX)
for n in ('wakka_orima','wakka_luji','arrow_orima','arrow_luji'): piki[f'cursor/{n}.brk']=still('brk',30)
texts['animMgr.txt']=move_list(NAMES,LOOPS,cap,piki,11,'motion/')
texts['naviColl.txt']=balls((14,'cent','____',(0,8,0),0,0,[(8,'body','____',(0,6,0),1,0,[]),(4,'rhnd','____',(0,0,0),5,0,[])])).encode()
texts['pikiColl.txt']=balls((8,'cent','____',(0,5,0),0,0,[])).encode()
files['user/Kando/piki/pikis.szs']=yaz(rarc(piki)); files['user/Kando/piki/texts.szs']=yaz(rarc(texts))
# Copies with the Titan alone have Pikmin that can beat its weapons off.
STRONG=[(k,4,f(v)) for k,v in (('p004',900),('p012',1000),('p013',1000),('P003',30),('P004',30))] if list(BEASTS)==['BigTreasure'] else []
files['user/Abe/piki/naviParms.txt']=eof().encode(); files['user/Abe/piki/pikiParms.txt']=(params([])+params([])+params([('P016',4,f(3)),*STRONG]) if BEASTS and (int(seed)%2 or STRONG) else '').encode()+eof().encode()
files['user/Nishimura/Rumble/rumbleData.txt']=(f'14{NL}'+f'3 0.0 0.1 0.3 1.0 0.5 0.0{NL}'*14).encode()
for n in ('Shadow/shadowParms','Rumble/rumbleParms'): files[f'user/Nishimura/{n}.txt']=eof(60).encode()
files['user/Nishimura/Camera/caveCameraParms.txt']=eof().encode(); files['user/Nishimura/Camera/cameraParms.txt']=eof().encode()
# ---- Things to carry
base='user/Abe/Pellet/us/'
def bury():
    if len(sys.argv)>4 and sys.argv[4]=='flat': return dict(depth=f(0),depth_max=f(40))
    m=Z.uniform(10,50); return dict(depth=f(m*Z.choice([0,.1,.3,.5,.8,.9,1,1])),depth_max=f(m),**{f'depth_{k}':f(v) for k,v in zip('abcd',sorted(Z.uniform(8,45) for _ in range(4)))})
if WILD: files['user/Abe/item/treasureParms.txt']=params([('p000',4,f(Z.uniform(30,90))),('p001',4,f(Z.uniform(30,120))),('p002',4,f(Z.uniform(30,150))),('p003',4,f(Z.uniform(30,200)))]).encode()
def config(**k): return ''.join(f'{a} {b}{NL}' for a,b in k.items())+'end'+NL+NL
def pellet(name,body,code,**k):
    d=dict(name=name,archive=f'{name}/arc.szs',bmd=f'{name}.bmd',animmgr=f'animmgr.txt',colltree=f'colltree.txt',radius=f(12),p_radius=f(12),height=f(10),inertiascaling=f(40),particletype='simple',numparticles=4,particlesize=f(6),friction=f(.5),min=3,max=6,pikicountmax=5,pikicountmin=3,dynamics='normal',money=100,unique='yes',code=f'{code:04d}',dictionary=0)
    d.update(k); arc={f'{name}.bmd':build(body,LOOKS,TX)}
    if WILD and name.startswith('gem'):
        d.update(particletype=Z.choice(['simple','cube','cylinder']),numparticles=Z.choice([2,4,5,8]),dynamics=Z.choice(['normal','never','lod']),indirect=Z.choice(['no','no','yes','use']),code=Z.choice(['0000','0001','0002','0003']),num_pmotions=Z.choice([0,0,2]),**bury(),height=f(Z.uniform(5,40)),p_radius=f(Z.uniform(8,20)),inertiascaling=f(Z.uniform(5,60)),friction=f(Z.uniform(.1,.9)))
        if Z.random()<.3: d.pop('animmgr')
    return d,arc
lists={n:[] for n in ('numberpellet','carcass','fruit','otakara','item')}
def thing_files(name,arc,text,where):
    files[base+where]=yaz(rarc(arc))
def add(kind,name,body,code,motions_wanted=(),**k):
    d,arc=pellet(name,body,code,**k); l=move_list(['wait','carry'],{'wait','carry'},body,arc,50+len(lists[kind]),''); t=balls((d_r(d),'cent','____',(0,5,0),0,0,[])).encode(); lists[kind].append((d,arc,l,t)); return d
d_r=lambda d:float(d['radius'])
for i,(c,n) in enumerate((('blue',1),('red',1),('yellow',1))):
    pass
for n in (1,5,10,20): add('numberpellet',f'number{n}',plain(['root'],6+n/2,'bpel1',4),0,min=max(1,n//2),max=n*2,pikicountmax=n*2,pikicountmin=n,unique='no',money=0)
add('carcass','Kochappy',plain(['root'],16,'cap',10),0,min=3,max=6,unique='no',money=2)
for n,m in BEASTS.items():
    for c,k in getattr(m,'remains',{}).items(): add('carcass',c,plain(['root'],k.pop('size',12),'cap',10),0,**{**dict(min=2,max=5,unique='no',money=3),**k})
for n in ('fruit_a',): add('fruit',n,plain(['root'],9,'red',9),0,unique='no')
for i in range(16 if WILD else 6): q=i%6; add('otakara',f'gem_{i}',plain(['root'],9+3*q+(i//6)*2,'metal',8+q),0,min=2+3*q,max=4+5*q,money=80+45*i,dictionary=i+1 if i<6 else i+11,**(dict(unique='no') if BEASTS and i>7 else {}))
if 'BigTreasure' in BEASTS:
    for i,n in enumerate(('elec','fire','gas','water','loozy')): add('otakara',n,plain(['root'],10+i,'metal',10),0,min=3+i,max=9,money=100,dictionary=30+i)
for i in range(3): add('item',f'tool_{i}',plain(['root'],10,'metal',14),i+1,min=5,max=10,money=100,dictionary=i+7)
plist={}
for kind,l in lists.items():
    plist[f'{kind}_config.txt']=(f'{len(l)}{NL}'+''.join(config(**d) for d,_,_,_ in l)).encode(); tex={}
    for d,arc,ml,t in l:
        n=d['name']; files[base+f'{n}/arc.szs']=yaz(rarc(arc)); tex[f'{n}/animmgr.txt']=ml; tex[f'{n}/colltree.txt']=t; files[base+'animmgr.txt']=motions([]); files[base+'colltree.txt']=t
    files[base+dict(numberpellet='pellet').get(kind,kind)+'_texts.szs']=yaz(rarc(tex or {'none.txt':b' '}))
files[base+'pelletlist_us.szs']=yaz(rarc(plist))
# ---- Rooms
units='user/Mukki/mapunits/'; unit_text=[]
# Copies from the number 24 on have water in their rooms: a box over some of the floor, whose top is a little higher than who stands there.
def pool(w,d,kind,name):
    if seed<24 or seed>29 or not name.startswith('room'): return {}
    P=random.Random(f'{seed}{name}'); x=P.uniform(-.6,.1)*w*85; z=P.uniform(-.6,.1)*d*85
    return {'waterbox.txt':f'0{NL}1{NL}{x:.3f} -20.0 {z:.3f} {x+P.uniform(.3,.7)*w*85:.3f} {P.choice([25,40])}.0 {z+P.uniform(.3,.7)*d*85:.3f}{NL}'.encode()}
def unit(name,w,d,kind,ds,extra=[],places=[]):
    step=lambda x,z:round((math.sin(x/90+w)+math.sin(z/70+d))*3,3) if kind==1 and abs(x)<w*85-60 and abs(z)<d*85-60 else 0
    if WILD and name.startswith('room'): places=places+[(6,Z.uniform(-.7,.7)*w*85,Z.uniform(-.7,.7)*d*85,Z.uniform(0,360),Z.choice([0,20,60]),1,Z.choice([1,2,3])) for _ in range(4)]+[(2,Z.uniform(-.7,.7)*w*85,Z.uniform(-.7,.7)*d*85,0,0,1,1) for _ in range(4)]
    s=f'# {name}{NL}{{{NL}\t1 \t# version{NL}\t{name} \t# folder{NL}\t{w} {d} \t# size{NL}\t{kind} \t# kind{NL}\t0 0{NL}\t{len(ds)} \t# doors{NL}'; W,D=w*85,d*85
    at=[{0:(-W+170*(o+.5),-D),2:(-W+170*(o+.5),D),1:(W,-D+170*(o+.5)),3:(-W,-D+170*(o+.5))}[way] for way,o in ds]
    for i,(way,off) in enumerate(ds):
        s+=f'\t{i} \t# index{NL}\t{way} {off} {i} \t# door{NL}\t{len(ds)-1}{NL}'+''.join(f'\t{math.dist(at[i],at[j]):.6f} {j} 0{NL}' for j in range(len(ds)) if j!=i)
    unit_text.append(s+'}'+NL)
    grid,n=ground(w,d,ds,step)
    pts=[(x,0,z,40) for x,z in at]+[(x,step(x,z),z,r) for x,z,r in ([(0,0,60)]+extra)]; k=len(ds); links=[[k] for _ in ds]+[[i for i in range(len(pts)) if i!=k]]+[[k] for _ in extra]
    near=[min(range(k,len(pts)),key=lambda c:math.dist((pts[c][0],pts[c][2]),(pts[i][0],pts[i][2]))) for i in range(k)]
    for i,c in enumerate(near):
        if c!=k and k in links[i]: links[i]=[c]; links[k].remove(i); links[c].append(i)
    lay=f'{len(places)} # places{NL}'+''.join('{'+NL+f'\t{q} # kind{NL}\t{x:.6f} {step(x,z):.6f} {z:.6f}{NL}\t{a:.6f} {r:.6f}{NL}\t{lo} {hi}{NL}}}{NL}' for q,x,z,a,r,lo,hi in places)
    files[units+f'arc/{name}/texts.szs']=yaz(rarc({'grid.bin':grid,'mapcode.bin':struct.pack('>i',n)+bytes((Z.randrange(128)|(64 if os.environ.get("BALD") else 0) if WILD else R.choice([0,0,0,16])) for _ in range(n)),'route.txt':route(pts,links),'layout.txt':lay.encode(),**pool(w,d,kind,name)}))
    files[units+f'arc/{name}/arc.szs']=yaz(rarc({'texture.bti':bti(TX[2]),'view.bmd':rooms.room(w,d,kind,ds,seed*1000+len(unit_text),TX,MA)}))
unit('room_start_x',5,4,1,[(0,2),(1,1)],[(-200,100,50),(200,-100,40)],[(7,-180,60,90,10,1,1),(0,150,60,0,40,1,3),(2,100,-150,0,0,1,1),(6,-250,-200,0,20,1,2)])
unit('room_den_x',5,5,1,[(2,2),(3,2)],[(180,180,60),(-180,-180,60)],[(1,150,0,0,30,1,1),(0,-120,-120,0,50,1,3),(0,120,160,0,50,1,2),(2,200,-200,0,0,1,1),(4,-200,200,0,0,1,1),(1,0,0,0,10,1,1)])
unit('room_hall_x',3,4,1,[(0,1),(2,1),(1,0)],[],[(0,0,60,0,40,1,2),(2,-120,-120,0,0,1,1),(4,100,180,0,0,1,1)])
for nm,ds in (('way2_x',[(0,0),(2,0)]),('way3_x',[(0,0),(1,0),(2,0)]),('way4_x',[(0,0),(1,0),(2,0),(3,0)]),('wayl_x',[(0,0),(1,0)])): unit(nm,1,1,2,ds)
unit('cap_x',1,1,0,[(0,0)]); unit('item_cap_x',1,1,0,[(0,0)],[],[(2,0,20,0,0,1,1)])
files[units+'units/units_x.txt']=(f'{len(unit_text)}{NL}'+''.join(unit_text)).encode()
WAITS=random.Random(f'{seed}waits')
def floor(n,first,last,kinds,gems,nrooms,gates=()):
    P=[('f000',4,n),('f001',4,n),('f002',4,sum(k[1] for k in kinds)),('f003',4,len(gems)),('f004',4,len(gates) and gates[0]),('f014',4,0),('f005',4,nrooms),('f006',4,f(.3)),('f007',4,int(last)),('f008',-1,'units_x.txt'),('f009',-1,'lights.ini'),('f00A',-1,'none'),('f010',4,int(not last)),('f011',4,0),('f012',4,0),('f013',4,0),('f016',4,f(WAITS.choice([0,0,3,12]))),('f017',4,0)]
    s=params(P)+'{'+NL+f'{len(kinds)}{NL}'+''.join(f'\t{k} {w*10}{NL}\t{t}{NL}' for k,w,t in kinds)+'}'+NL
    s+='{'+NL+f'{len(gems)}{NL}'+''.join(f'\t{g} 10{NL}' for g in gems)+'}'+NL+'{'+NL+f'{len(gates[1:])}{NL}'+''.join(f'\tgate {life:.1f} {w}{NL}' for life,w in gates[1:])+'}'+NL
    return s
cave=f'# CaveInfo{NL}'+params([('c000',4,3)])+f'3{NL}'+floor(0,True,False,[('Kochappy',3,0)],['gem_0','gem_1'],2)+floor(1,False,False,[('Kochappy',2,0)],['gem_2'],3)+floor(2,False,True,[('Kochappy',1,0)],['gem_3'],1)
files[units+'caveinfo/made_0.txt']=cave.encode()
bare=f'# CaveInfo{NL}'+params([('c000',4,3)])+f'3{NL}'+floor(0,True,False,[],[],2)+floor(1,False,False,[],[],3)+floor(2,False,True,[],[],1)
files[units+'caveinfo/made_1.txt']=bare.encode()
foes=f'# CaveInfo{NL}'+params([('c000',4,3)])+f'3{NL}'+floor(0,True,False,[('Kochappy',3,0)],[],2)+floor(1,False,False,[('Kochappy',2,0)],[],3)+floor(2,False,True,[('Kochappy',1,0)],[],1)
files[units+'caveinfo/made_2.txt']=foes.encode()
if WILD:
    for c in range(6):
        some=lambda:[(p,Z.randrange(1,4),6) for p in Z.sample('Tanpopo Watage Clover HikariKinoko Ooinu_s KareOoinu_s Ooinu_l KareOoinu_l Wakame_s Wakame_l Tukushi DaiodoRed DaiodoGreen Magaret Nekojarashi Chiyogami Zenmai'.split(),4)]
        foes=lambda n:[('Kochappy',n,0)] if c%2 else []
        files[units+f'caveinfo/wild_{c}.txt']=(f'# CaveInfo{NL}'+params([('c000',4,3)])+f'3{NL}'+floor(0,True,False,foes(3)+some(),['gem_0','gem_1'] if c<3 else [f'gem_{g}' for g in range(c,c+10)],2+c%3)+floor(1,False,False,foes(2)+some(),['gem_2'],3)+floor(2,False,True,foes(1)+some(),['gem_3'],1)).encode()
ink=lambda *c:params([(f'u80{i}',4,v) for i,v in enumerate(c)]); num=lambda *v:params([(f'f00{i}',4,f(x)) for i,x in enumerate(v)])
lamp=lambda far,main,cut,sub,cut2,shine,amb,fog,a,b:num(far)+ink(*main)+num(cut)+ink(*sub)+num(cut2)+ink(*shine)+ink(*amb)+ink(*fog)+num(a,b)+ink(0,0,0,128)
files['user/Abe/cave/lights.ini']=('{'+NL+'\t{0001}'+NL+'\t1'+NL+lamp(900,(255,236,200,255),38,(60,70,110,255),60,(255,255,255,255),(44,46,62,255),(10,12,20,255),350,1500)+lamp(700,(200,180,150,255),24,(40,50,90,255),60,(200,200,200,255),(28,30,44,255),(4,5,10,255),200,900)+'}'+NL).encode()
# ---- The ground above, of which only the names count
def stage(i): return f'name made{i}{NL}folder made{i}{NL}abe_folder made{i}{NL}model map.szs{NL}collision map.szs{NL}waterbox none{NL}mapcode none{NL}farm none{NL}route none{NL}start 0.0 0.0 0.0{NL}startangle 0.0{NL}end{NL}0{NL}0{NL}1{NL}{{t_0{i}}} 3 made_0.txt{NL}3{NL}'
files['user/Abe/stages.txt']=(f'1{NL}'+stage(1)).encode()
files['user/Abe/time/time.ini']=eof().encode(); files['user/Kando/aiConstants.txt']=f'gravity 560.0{NL}end{NL}'.encode()
# ---- What stands about
ALL='body_1 start1 pmotion3 in1 out pot_ctr goal flow flag move fix gate pole kuki_jnt1 kuki_jnt2 kuki_jnt3 kuki_jnt4 happajnt1 happajnt3'.split()
def item(folder,arc_name,text_name,models,anim=None,coll=None,plats={},more={},size=20,n=12,look='metal',h=20,loops=(),stills=()):
    arc={x:still(x[-3:],30) for x in stills}; tx=dict(more); body=None
    for i,m in enumerate(models): body=plain(['root']+ALL,size,look,h); arc[m]=build(body,LOOKS,TX)
    if anim: tx[anim]=move_list([f'm{i}' for i in range(n)],{f'm{i}' for i in loops},body,arc,70+len(files),'')
    if coll: tx[coll]=balls((size*1.4,'cent','____',(0,h/2,0),0,0,[])).encode()
    for p,(a,b) in plats.items(): tx[p]=platform(a,b)
    files[f'user/Kando/{folder}/{arc_name}']=yaz(rarc(arc)); files[f'user/Kando/{folder}/{text_name}']=yaz(rarc(tx or {'none.txt':b' '}))
I='objects/'; box={'platform.bin':((0,10,0),(30,10,30))}
item(I+'barrel','arc.szs','texts.szs',['model.bmd'],'animMgr.txt','coll.txt')
item(I+'kanketusen','arc.szs','texts.szs',['kanketusen.bmd'],'animmgr.txt',None,box,size=40)
for b in ('s_bridge','slope_u','l_bridge'): item('bridge/'+b,'arc.szs','texts.szs',[b+'.bmd']); item(I+'bridge/'+b,'arc.szs','texts.szs',[b+'.bmd'])
item(I+'dungeon_hole','arc.szs','texts.szs',['dungeon_hole.bmd'],plats={'cap_platform.bin':((0,4,0),(30,4,30)),'side_platform.bin':((0,4,0),(34,4,34))},size=40)
item(I+'downfloor','arc.szs','texts.szs',[f'down_floor_{i}.bmd' for i in (1,2,3)],'animmgr.txt',None,{n:((0,-5,0),(40,5,40)) for n in ('platform.bin','platform_2.bin','platform_3.bin')},size=40)
for a,b,c,d,e,g,k in (('gate-arc','gate_soft','gate-texts','gateAnimMgr','gateColl','cent.pla','side.pla'),('e-gate-arc','e-gate','e-gate-texts','e-animmgr','e-coll','e-cent.pla','e-side.pla')):
    for r in (I+'gates','gates'): item(r,a+'.szs',c+'.szs',[b+'.bmd'],d+'.txt',e+'.txt',{g:((0,30,0),(40,30,8)),k:((60,30,0),(12,30,12))},size=40,stills=('gate_soft.brk','e-gate.btk'))
item(I+'honey','arc.szs','texts.szs',['mitu.bmd'],'honeyAnimMgr.txt',size=7,look='mitu1',h=8)
item(I+'pikihead','arc.szs','texts.szs',['pikihead.bmd'],'pikiheadAnimMgr.txt',size=3,look='red',h=5)
item(I+'plants','arc.szs','texts.szs',['model.bmd'],'plantAnimMgr.txt',look='green',stills=('model.bpk',))
item(I+'ojamarock','arc.szs','texts.szs',['rock.bmd'],'animmgr.txt',look='rock')
item(I+'treasure','arc.szs','texts.szs',['treasure.bmd'])
item(I+'ujamushi','arc.szs','texts.szs',['ujamushi_poly.bmd','ujamushi_bill.bmd'],more={'parms.txt':eof().encode()},size=3)
item(I+'weed','arc.szs','texts.szs',['weed1.bmd','stone1.bmd','stone2.bmd','stone3.bmd'],size=5)
for n in ('barrel','rock','plant','fountain','bridge','treasure'): files[f'user/Abe/item/{n}Parms.txt']=eof().encode()
def goal(folder,model,anim,coll,brks,body,tree=None):
    arc={model:build(body,LOOKS,TX),**{b:still('brk',30) for b in brks}}; ml=move_list([f'm{i}' for i in range(8)],{'m0'},body,arc,90+len(files),'')
    files[f'user/Kando/{folder}/arc.szs']=yaz(rarc(arc))
    files[f'user/Kando/{folder}/texts.szs']=yaz(rarc({anim:ml,coll:(tree or balls((60,'cent','____',(0,30,0),0,0,[(30,'body','____',(0,20,0),1,0,[])]))).encode()}))
def pot():
    b=Body(); r=b.joint('root',ball=(80,-40,0,-40,40,80,40)); y=b.joint('body_1',r,(0,30,0)); dome(b.m,'metal',y,30,26,2); dome(b.m,'metal',y,30,14,2,under=True)
    for n,p in dict(start1=(0,0,20),pmotion3=(0,10,0),in1=(0,-20,0),out=(0,20,0),pot_ctr=(0,0,0),goal=(0,-30,40),flow=(0,10,10),**{n:(0,0,0) for n in ALL if n[0] in 'fmgpkh'and n not in('pmotion3','flow','pot_ctr','goal')}).items(): b.joint(n,y,p)
    return b
def stands():
    # It stands on three legs, each a tube to its foot.
    b=pot()
    for i in range(3): a=i*2.1; b.joint(f'leg{i+1}jnt',0,(math.cos(a)*22,42,math.sin(a)*22)); b.joint(f'foot{i+1}jnt',0,(math.cos(a)*60,2,math.sin(a)*60))
    for i,n in enumerate(('kasi1jnt1','kass2jnt1','kasi3jnt1','pmotion1','pmotion2')): b.joint(n,1,(i*4,20,0))
    return b
HOME=stands(); JN=[j["name"] for j in HOME.m.joints]; LEGS=[(9,f'leg{i}','____',(0,0,0),JN.index(f'leg{i}jnt'),0,[(9,f'fot{i}','____',(0,0,0),JN.index(f'foot{i}jnt'),0,[])]) for i in (1,2,3)]
goal('onyon','goal.bmd','onyonAnimMgr.txt','onyonColl.txt',['kidou_blue.brk','kidou_red.brk','kidou_yellow.brk'],HOME,balls((90,'cent','____',(0,30,0),0,0,LEGS)))
for n in ('pod','pod_gold'): goal(n,'pot.bmd','animMgr.txt','coll.txt',[],pot())
for n in ('ufo','ufo_gold'): goal(n,'ufo.bmd','animmgr.txt','coll.txt',['ufo.brk','ufo_2.brk'],HOME)
flat=Body(); flat.joint('root'); flat.m.grid('water',lambda u,v:((-50+100*u,0,-50+100*v),(0,1,0),(255,255,255,255),(u,v)),1,1)
for n,a in (('waterbox','100x100/mizu100x100'),('waterbox2p','2p/2p')): files[f'user/Kando/map/{n}.szs']=yaz(rarc({a+'.bmd':build(flat,LOOKS,TX),a+'.btk':still('btk',30)}))
# ---- Enemies
E='enemy/data/Kochappy/'; bug=bulborb()
EN='attack dead flick move1 type1 type5 wait1 waitact1 waitact2'.split()
arc={}; ml=move_list(EN,{'move1','type5','wait1','waitact1'},bug,arc,31,'')
files[E+'model.szs']=yaz(rarc({'enemy.bmd':build(bug,LOOKS,TX)})); files[E+'anim.szs']=yaz(rarc(arc))
coll=balls((34,'cent','____',(0,14,0),0,0,[(15,'body','st__',(0,4,0),1,0,[]),(11,'head','st__',(0,3,0),2,0,[])])).encode()
basic=({'kochappy/enemyParm.txt':(params([])+params([('fp00',4,f(150)),('fp31',4,f(0)),('fp17',4,f(40)),('fp18',4,f(1)),('fp16',4,f(.35)),('fp24',4,f(6)),('fp22',4,f(45)),('fp20',4,f(50)),('fp01',4,f(14)),('fp33',4,f(20)),('fp34',4,f(20)),('fp19',4,f(60))])+eof()).encode(),'kochappy/enemyColl.txt':coll,'kochappy/enemyAnimMgr.txt':ml,'kochappy/enemyStoneInfo.txt':b'0 0\r\n'})
files[E+'kochappy_body_s3tc.1.bti']=bti(TX[2])
parms={}
def enemy(name,body,names,loops,seed,ball,nums=(),motion=True,model=True,more={}):
    E=f'enemy/data/{name}/'; arc={}; ml=move_list(names,loops,body,arc,seed,''); low=name.lower()
    files[E+'model.szs']=yaz(rarc({'enemy.bmd':build(body,LOOKS,TX)})); files[E+'anim.szs']=yaz(rarc(arc))
    parms.update({f'{low}/enemyParm.txt':(params([])+params([(k,4,f(v)) for k,v in nums])+eof()).encode(),f'{low}/enemyColl.txt':balls(ball).encode(),f'{low}/enemyAnimMgr.txt':ml,f'{low}/enemyStoneInfo.txt':b'0 0\r\n'})
PLANTS='Tanpopo Watage Clover HikariKinoko Ooinu_s KareOoinu_s Ooinu_l KareOoinu_l Wakame_s Wakame_l Tukushi DaiodoRed DaiodoGreen Magaret Nekojarashi Chiyogami Zenmai'.split()
if WILD:
    def stalk(i,h,r):
        b=Body(); m=b.m; root=b.joint('root',ball=(h,-r*2,0,-r*2,r*2,h,r*2)); mid=b.joint('kuki',root,(0,h*.4,0)); top=b.joint('hana',mid,(0,h*.5,0))
        tube(m,'green',root,[(1.5,0),(1.2,h*.4)],n=5); tube(m,'green',mid,[(1.2,0),(1,h*.5)],n=5); dome(m,LOOKSET[i%len(LOOKSET)],top,r,r*.6,1,n=7,k=2); return b
    LOOKSET=['yellow','white','red','blue','glow','cap']
    for i,n in enumerate(PLANTS):
        h=20+7*(i%6); r=6+2*(i%4); ball=(h,'cent','____',(0,h*.5,0),0,0,[(r,'hana','____',(0,0,0),2,0,[])] if i%3 else [])
        enemy(n,stalk(i,h,r),['wait1'],set(),200+i,ball,[('fp00',150),('fp01',20+i),('fp05',h)])
def stones(joint,r):
    n=r.randrange(0,7); return (f'{n}{NL}'+''.join(f'{joint} {r.randrange(2)} {r.uniform(-9,9):.2f} {r.uniform(0,20):.2f} 0.0 0.0 {r.randrange(360)}.0 0.0 1.0 1.0 1.0{NL}' for _ in range(n))).encode()
class Zoo:
    """What a file of the folder beasts writes its kind with."""
    Body=Body; tube=staticmethod(tube); dome=staticmethod(dome); plain=staticmethod(plain); bulborb=staticmethod(bulborb); balls=staticmethod(balls); files=files; parms=parms; LOOKS=LOOKS; f=staticmethod(f); rarc=staticmethod(rarc); yaz=staticmethod(yaz); build=staticmethod(build); TX=TX; bti=staticmethod(bti); still=staticmethod(still); params=staticmethod(params); eof=staticmethod(eof); motions=staticmethod(motions); movement=staticmethod(movement)
    def __init__(w,name): w.name=name; w.R=random.Random(f'{seed}{name}')
    def body(w,joints,size=14,h=24):
        """Any joints: [(name, under which, where from there, its ball)], the first on the ground."""
        b=Body(); w.first=joints[0][0]
        for i,(n,u,at,r) in enumerate(joints):
            j=b.joint(n,None if u is None else u,at,ball=(r*1.5,-r,-r,-r,r,r,r)); dome(b.m,['cap','stem','red','blue','yellow','glow'][i%6],j,r,r*.8,1,n=6,k=2)
        return b
    def model(w,body,folder=None,more={}): files[f'enemy/data/{folder or w.name}/model.szs']=yaz(rarc({'enemy.bmd':build(body,LOOKS,TX),**more}))
    def moves(w,body,spec,folder=None,lists=None,lengths=(16,20,24,30)):
        """Movements: [(name, whether it goes round, its other events)], an event a number, or (number, where in 0 to 1), and how long if it matters."""
        arc={}; l=[]
        for i,(n,loops,events,*long) in enumerate(spec):
            k=long[0] if long else w.R.choice(lengths); keys=[(4,0),(k-5,1)] if loops else []
            for e in events: keys.append((w.R.randrange(2,k-2),e) if not isinstance(e,tuple) else (max(1,min(k-1,round(e[1]*k))),e[0]))
            l.append((n+'.bca',sorted(keys))); arc[n+'.bca']=movement(body,(seed%1000)*1000+i*7+len(w.name),k+1)
        files[f'enemy/data/{folder or w.name}/anim.szs']=yaz(rarc(arc)); parms[f'{(lists or folder or w.name).lower()}/enemyAnimMgr.txt']=motions(l); return l
    def pieces(w,folder=None): parms.setdefault(f'{(folder or w.name).lower()}/enemyStoneInfo.txt',stones(getattr(w,'first','root'),random.Random(f'{seed}{w.name}stone')))
    def coll(w,tree,folder=None): parms[f'{(folder or w.name).lower()}/enemyColl.txt']=balls(tree).encode(); w.pieces(folder)
    def parm(w,nums=(),own=(),creature=(),folder=None,blocks=()):
        g=lambda l:params([(k,4,f(v) if isinstance(v,float) else v) for k,v in l]); parms[f'{(folder or w.name).lower()}/enemyParm.txt']=(g(creature)+g(nums)+g(own)+''.join(g(b) for b in blocks)+eof()).encode()
if BEASTS:
    for n,m in BEASTS.items(): m.make(Zoo(n))
    tame=[n for n,m in BEASTS.items() if getattr(m,'mixes',True)]; gems=lambda k:[f'gem_{g}' for g in Z.sample(range(16),k)]
    def spot(n,count=None):
        m=BEASTS[n]; d=getattr(m,'drops',(0,0,0,1)); d=Z.choice(d) if d else 0; held=Z.random()<getattr(m,'holds',.3)
        return (('$%d'%d if d else '')+n+(f'_gem_{Z.randrange(8,16)}' if held else ''),count or Z.randrange(1,getattr(m,'most',4)+1),getattr(m,'type',0))
    GZ=random.Random(f'{seed}gates'); bars=lambda p=.6:(GZ.randrange(1,6),*[(GZ.uniform(5,300),GZ.randrange(1,10)) for _ in range(GZ.randrange(1,4))]) if GZ.random()<p else ()
    cavetext=lambda fl:(f'# CaveInfo{NL}'+params([('c000',4,3)])+f'3{NL}'+''.join(fl)).encode()
    for n in BEASTS: files[units+f'caveinfo/one_{n}.txt']=cavetext([floor(0,True,False,[spot(n,1)],gems(2),2,bars()),floor(1,False,False,[spot(n,2)],gems(1),3,bars()),floor(2,False,True,[spot(n),spot(n)],gems(1),1)])
    if 'Queen' in BEASTS:
        for n in ('forest_1','last_2')[:1+seed%2]: files[units+f'caveinfo/{n}.txt']=files[units+'caveinfo/one_Queen.txt']
    if 'Houdai' in BEASTS and units+'caveinfo/last_2.txt' not in files: files[units+'caveinfo/last_2.txt']=files[units+'caveinfo/one_Houdai.txt']
    if 'BlackMan' in BEASTS:
        for n in ('isle_1','isle_4'): files[units+f'caveinfo/{n}.txt']=files[units+'caveinfo/one_BlackMan.txt']
    if 'SnakeCrow' in BEASTS: files[units+'caveinfo/forest_2.txt']=files[units+'caveinfo/one_SnakeCrow.txt']
    if 'KingChappy' in BEASTS: files[units+'caveinfo/forest_3.txt']=files[units+'caveinfo/one_KingChappy.txt']
    # Small floors without gates, for the barrel on the hole.
    files[units+'caveinfo/one_Barrel.txt']=cavetext([floor(k,k==0,False,[('Kochappy',1,0)],['gem_0'],1) for k in range(3)])
    for c in range(10): files[units+f'caveinfo/zoo_{c}.txt']=cavetext([floor(i,i==0,i==2,[spot(n) for n in Z.sample(tame,min(len(tame),Z.randrange(2,6)))],gems(Z.randrange(1,5)),Z.randrange(1,5),bars()) for i in range(3)])
files['enemy/common/enemyCommon.szs']=yaz(rarc({f'sekikaobj_{n}.bmd':build(plain(['root'],z,'rock',z),LOOKS,TX) for n,z in (('large',20),('small',8))}))
if BEASTS: basic['kochappy/enemyStoneInfo.txt']=stones('kosi',random.Random(f'{seed}kochappystone'))
files['enemy/parm/enemyParms.szs']=yaz(rarc({**basic,**parms}))
files['user/Kando/texCaster/arc.szs']=yaz(rarc({'tex.bti':bti(TX[2])}))
# The copies from the number 30 on have ground levels too.
if seed>=30:
    import courses; courses.make(globals())
image(files,sys.argv[2]); print(len(files),'files')
