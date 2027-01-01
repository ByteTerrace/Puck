"""The ground levels of a made-up copy: four courses, each with its ground, its stops, its water and the files that say
what is there on which day. All of it is invented here, and nothing comes from a game. `make(w)` gets all that world.py
has made so far; what each item has in its own file is beside its name."""
import math,random,struct
from worldlib import *
import rooms
ZERO=' '.join(['0']*32)
def one(kind,version,at,body,reserved=0,days=0,own=()):
    x,y,z=at
    return f'{{v0.3}}{NL}{reserved}{NL}{days}{NL}{ZERO}{NL}{x:.3f} {y:.3f} {z:.3f}{NL}0.0 0.0 0.0{NL}{{{kind}}} {{{version}}}{NL}{body}{NL}'+''.join(f'{{{k}}} 4 {v}{NL}' for k,v in own)+f'{{_eof}}{NL}'
def gens(l,start=(0,0,0)): return (f'{{v0.0}}{NL}{start[0]} {start[1]} {start[2]}{NL}{len(l)}{NL}'+''.join(l)).encode()
def foe(number,at,many=1,way=0.,spread=None,birth=0,held=0,size=0.,drop=(1,1,0,0,0.),own='{????}',days=0,reserved=0):
    return one('teki','0005',at,f'{number}{NL}{birth}{NL}{many}{NL}{way:.3f}{NL}{1 if spread is None else 0}{NL}{spread or 100.:.3f}{NL}{size:.3f}{NL}{held}{NL}{drop[0]} {drop[1]} {drop[2]} {drop[3]} {drop[4]:.3f}{NL}{own}',reserved,days)
def item(name,version,at,body='',way=0.,**k): return one('item','0002',at,f'{{{name}}} 0.0 {way:.3f} 0.0{NL}{{{version}}}{NL}{body}',**k)
def load(kind,at,body,way=0.,**k): return one('pelt','0000',at,f'{kind}{NL}0.0 {way:.3f} 0.0{NL}{{0000}}{NL}{body}',**k)
def piki(color,many,wild,at): return one('piki','0001',at,'',own=(('p000',color),('p001',many),('p002',wild)))
def attacher(boxes):
    """Shapes to stand on that hang on joints: [(joint, middle, half)], whose corners are in one list."""
    V=b''; body=b''
    for i,(j,at,half) in enumerate(boxes):
        b=platform(at,half); V+=b[4:100]; n=struct.unpack_from('>i',b,100)[0]; tr=bytearray(b[104:104+76*n])
        for k in range(n): struct.pack_into('>3i',tr,76*k,*(x+8*i for x in struct.unpack_from('>3i',tr,76*k)))
        body+=b[100:104]+bytes(tr)+b[104+76*n:]
    return struct.pack('>i',len(boxes))+b''.join(struct.pack('>h',j) for j,_,_ in boxes)+struct.pack('>i',8*len(boxes))+V+body
def bridges(w):
    for name,first,grade,steps in (('s_bridge',42.5,0,4),('slope_u',12.5,8,5),('l_bridge',42.5,0,9)):
        b=w['Body'](); r=b.joint('root',ball=(200,-50,-10,0,50,60,200)); boxes=[]
        for i in range(steps):
            z=(i-1)*20+first-10 if i else -30; y=(i-1)*grade if i else 0; z1=i*20+first-10; y1=i*grade
            for odd in (0,1):
                j=b.joint(f'room{2*i+odd:02}',r,(0,0,0)); w['tube'](b.m,'metal',j,[(5,0),(5,10+odd*3)],n=5)
                boxes.append((j,(0,y1-3,(z+z1)/2+10),(40,3,abs(z1-z)/2)) if odd else (j,(0,y+15,z+14),(40,15,4)))
        j=b.joint('final',r,(0,0,0)); w['tube'](b.m,'metal',j,[(5,0),(5,10)],n=5); end=(steps-1)*20+first
        boxes.append((j,(0,(steps-1)*grade/2-3,end/2-5),(40,3+(steps-1)*grade/2,end/2+15)))
        files=w['files']
        for f in ('bridge/','objects/bridge/'):
            files[f'user/Kando/{f}{name}/arc.szs']=yaz(rarc({name+'.bmd':build(b,w['LOOKS'],w['TX'])})); files[f'user/Kando/{f}{name}/texts.szs']=yaz(rarc({'platform.bin':attacher(boxes)}))
def make(w):
    bridges(w)
    files,seed,WILD,LOOKS,TX=w['files'],w['seed'],w['WILD'],w['LOOKS'],w['TX']
    NUMBERS={n:getattr(m,'number',None) for n,m in w['BEASTS'].items()}
    R=random.Random(f'{seed}courses'); text=''
    for c in range(4):
        W,D=R.randrange(8,12),R.randrange(8,12); a,b=R.uniform(0,6),R.uniform(0,6); tall=R.uniform(10,45)
        height=lambda x,z:round(math.sin(x/170+a)*math.cos(z/190+b)*tall+math.sin(x/61)*3,3)
        half=lambda n:n*85-60
        def spot(far=0,near=None):
            for _ in range(200):
                x,z=R.uniform(-half(W),half(W)),R.uniform(-half(D),half(D))
                if near and math.hypot(x-near[0],z-near[1])>near[2]: continue
                if all(math.hypot(x-p,z-q)>r+far for p,q,r in taken): taken.append((x,z,far)); return (x,height(x,z),z)
            return (x,height(x,z),z)
        taken=[]; spin=lambda:R.uniform(0,360)
        grid,n=ground(W,D,[],height,step=42.5,wall=120)
        # The stops: a field of them, each tied to its neighbours.
        gx,gz=W//2,D//2; pts=[]; links=[]
        for i in range(gx):
            for k in range(gz):
                x=-half(W)+(i+.5)*2*half(W)/gx+R.uniform(-30,30); z=-half(D)+(k+.5)*2*half(D)/gz+R.uniform(-30,30); pts.append((x,height(x,z),z,R.uniform(30,80))); links.append([])
        for i in range(gx):
            for k in range(gz):
                for p,q in ((1,0),(0,1)):
                    if i+p<gx and k+q<gz and ((i+k)%3 or R.random()<.7):
                        u,v=i*gz+k,(i+p)*gz+k+q; links[u].append(v)
                        if R.random()<.9: links[v].append(u)
        folder,abe=f'user/Kando/map/made{c}',f'user/Abe/map/made{c}'
        water=''
        pools=[(R.uniform(-.7,.2)*half(W),R.uniform(-.7,.2)*half(D)) for _ in range(c%3)]
        water=f'0{NL}{len(pools)}{NL}'+''.join(f'{x:.3f} -100.0 {z:.3f} {x+R.uniform(150,400):.3f} {R.uniform(-15,15):.3f} {z+R.uniform(150,400):.3f}{NL}' for x,z in pools)
        files[f'{folder}/texts.szs']=yaz(rarc({'grid.bin':grid,'waterbox.txt':water.encode(),'mapcode.bin':struct.pack('>i',n)+bytes(R.choice([0,0,0,0,16,64,1,3]) for _ in range(n))}))
        files[f'{folder}/arc.szs']=yaz(rarc({'model.bmd':rooms.room(4,4,1,[],seed*1000+900+c,TX,w['MA'])}))
        files[f'{abe}/route.txt']=route(pts,links)
        start=spot(150); L=lambda:spot(40)
        always=[item('onyn','0001',spot(150,(start[0],start[2],600)),'4 1',spin())]+[item('onyn','0001',spot(150,(start[0],start[2],700)),f'{k} 1',spin()) for k in (0,1,2)]
        once=[]; plants=[]; days={}
        always+=[item('cave','0002',L(),f'made_0.txt none {{t_0{c}}}{NL}{{_eof}}{NL}',spin())]
        always+=[item('gate','0002',L(),f'{R.choice([30.,120.,600.]):.1f} {R.randrange(2)}',spin(),reserved=R.choice([0,1,3])) for _ in range(R.randrange(3))]+[item('dgat','0001',L(),f'{R.choice([30.,120.]):.1f}',spin(),reserved=3) for _ in range(R.randrange(1,3))]
        once+=[foe(1,L(),R.randrange(1,4),spin(),R.choice([None,60.,120.]),reserved=R.choice([0,1,5]),days=R.randrange(4)) for _ in range(3)]
        once+=[load(3,L(),R.randrange(8,16),spin(),reserved=R.choice([0,1])) for _ in range(2)]+[load(0,L(),f'{R.randrange(3)} {R.choice([1,5,10])}',spin(),reserved=R.choice([0,1,5]),days=R.randrange(4)) for _ in range(3)]
        if WILD: plants+=[foe(k,L(),R.randrange(1,4),spin(),R.choice([None,50.])) for k in R.sample([46,81,47,48,49,91,50,92,51,52,80,85,86,87,88,89,90],5)]
        files[f'{abe}/defaultgen.txt']=gens(always,start); files[f'{abe}/initgen.txt']=gens(once); files[f'{abe}/plantsgen.txt']=gens(plants)
        for d in (1,3): files[f'{abe}/day/{d}.txt']=gens([foe(1,L(),2,spin(),80.)])
        text+=f'name made{c}{NL}folder {folder}{NL}abe_folder {abe}{NL}model map.szs{NL}collision map.szs{NL}waterbox map.szs{NL}mapcode map.szs{NL}farm map.szs{NL}route route.txt{NL}start {start[0]:.3f} {start[1]:.3f} {start[2]:.3f}{NL}startangle {spin():.3f}{NL}end{NL}'
        text+=f'0{NL}0{NL}1{NL}{{t_0{c}}} 3 made_0.txt{NL}3{NL}'
    files['user/Abe/stages.txt']=(f'4{NL}'+text).encode()
    files['user/Nishimura/Camera/groundCameraParms.txt']=w['eof']().encode()
