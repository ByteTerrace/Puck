# The Titan Dweevil with what it holds. Its weapons hold 6000 each, so there are copies with strong Pikmin for it.
most=1
mixes=False
ARMS=('elec','fire','gas','water')
def leg(n,hip,knee,foot): return [(n+'1jnt','kosi',hip,5),(n+'2jnt',n+'1jnt',[knee[k]-hip[k] for k in range(3)],5),(n+'3jnt',n+'2jnt',[foot[k]-knee[k] for k in range(3)],8)]
def joints():
    l=[('root',None,(0,0,0),6),('kosi','root',(0,60,0),16)]
    for s,x in (('l',1),('r',-1)):
        for k in (1,2): l.append((f'{s}antenna{k}','kosi' if k==1 else f'{s}antenna1',(4*x,10,6),3))
        for k in (1,2,3): l.append((f'{s}arm{k}','kosi' if k==1 else f'{s}arm{k-1}',(7*x,3,5),3))
    for n,x,z in (('lhand',1,1),('rfoot',-1,-1),('lfoot',1,-1),('rhand',-1,1)): l+=leg(n,(10*x,0,10*z),(36*x,34,36*z),(58*x,-58,58*z))
    for n,x,y,z in (('elec',22,-14,8),('fire',-22,-14,8),('gas',0,-8,-26),('water',0,12,26),('loozy',0,26,0)): l.append(('otakara_'+n,'kosi',(x,y,z),5))
    for n,at in (('elec',(4,-6,4)),('fire',(-6,-4,6)),('gas',(0,-10,-4)),('water',(0,8,6))): l.append((f'otakara_{n}_eff','otakara_'+n,at,3))
    at={n:i for i,(n,*_) in enumerate(l)}
    return [(n,None if u is None else at[u],tuple(t),r) for n,u,t,r in l],at
def turn(n): return [(f'pre{n}',True,[(2,.15)],30),(f'do{n}',True,[(2,.1)],30),(f'put{n}',False,[],16)]
SPEC=[('appear',False,[(k,.08+.1*(k-2)) for k in range(2,11)],60),('appear2',False,[],20),('wait1',True,[]),('preF',True,[(2,.15),(3,.5)],30),('doF',True,[(2,.1)],30),('putF',False,[],16),
    *turn('FR'),*turn('FL'),*turn('FB'),*turn('W'),*turn('G'),*turn('E'),('drop',False,[],24),('wait2',True,[]),('flick',False,[(2,.5)]),('dead',False,[(k,.1+.06*(k-2)) for k in range(2,12)]+[(100,.8)],60),('move1',True,[]),('move2',True,[])]
def make(w):
    R=w.R; J,at=joints(); b=w.body(J)
    for i,n in enumerate(('mat_body','mat_eye1','mat_eye2')): w.LOOKS[n]=w.LOOKS['stem']; w.dome(b.m,n,1,4,4,1,n=6,k=2)
    w.model(b); w.moves(b,SPEC); w.files['enemy/data/BigTreasure/oootakara_model.btk']=w.still('btk',80); w.files['enemy/data/BigTreasure/oootakara_model.brk']=w.still('brk',80)
    def limb(n,c): return (5,c[:3]+'1','st__',(0,0,0),at[n+'1jnt'],0,[(5,c[:3]+'2','st__',(0,0,0),at[n+'2jnt'],0,[(14,c[0]+('f' if 'foot' in n else 'h')+'sp','____',(0,0,0),at[n+'3jnt'],0,[])])])
    held=[(28,c,'st__',(0,0,0),at['otakara_'+n],0,[]) for c,n in (('elec','elec'),('fire','fire'),('gasi','gas'),('mizu','water'))]
    w.coll((130,'cent','____',(0,40,0),0,0,[(18,'tam1','st__',(0,4,6),at['kosi'],0,[]),(18,'tam2','st__',(0,4,-6),at['kosi'],0,[]),*held,*[limb(*l) for l in (('rhand','rht'),('lhand','lht'),('rfoot','rft'),('lfoot','lft'))]]))
    c=lambda *l:float(R.choice(l)); meek=R.random()<.5
    # Where it is meek it hardly shoots, so that Pikmin live to beat everything off.
    w.parm([('fp00',c(200,600,3000)),('fp31',0.0),('fp01',40.0),('fp33',60.0),('fp34',40.0),('fp06',c(50,80)),('fp08',.1),('fp28',c(20,45)),('fp09',c(200,350)),('fp10',c(40,80)),('fp11',c(250,400)),('fp12',c(150,300)),('fp25',100.0),('fp13',c(90,180)),('fp14',c(150,300)),('fp26',3.0),('fp15',c(3,6)),('fp16',0.0 if meek else R.choice([.5,1.0])),('fp17',c(60,100)),('fp18',R.choice([.5,1.0])),('fp19',50.0),('fp24',c(5,10)),('ip01',R.choice([8,300])),('ip02',300),('ip03',R.choice([8,300])),('fp37',R.choice([.05,.5]))],
        [('fp01',c(3,5)),('fp06',c(40,90)),*[(k,9.0 if meek else R.choice([.5,6.0])) for k in ('fp10','fp11','fp31','fp12','fp13')],*[(k,.2 if meek else c(3,6)) for k in ('fp20','fp21','fp22','fp23')],('fe06',R.choice([.5,1.5])),('fe16',1.0),('fe07',R.choice([6,16])),('fg40',R.choice([.5,2.0]))])
