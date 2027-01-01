# The large Bulborbs: what this file makes, the orange and the hairy one take too.
remains={'Chappy':dict(size=24,min=6,max=12)}
most=2
JOINTS=[('root',None,(0,0,0),10),('kosi',0,(0,22,0),16),('body',1,(0,6,-6),12),('head',1,(0,4,18),12),('ago',3,(0,-6,8),7),('kamu1',4,(0,0,12),4),('kamu2',4,(7,0,10),4),('kamu3',4,(-7,0,10),4),('kamu4',4,(4,4,6),4),('kamu5',4,(-4,4,6),4),('asiL',0,(12,8,0),4),('asiR',0,(-12,8,0),4)]
def numbers(R): return [('fp00',float(R.choice([150,300,600]))),('fp31',0.0),('fp17',float(R.choice([15,40,120]))),('fp18',1.0),('fp16',.35),('fp24',12.0),('fp22',60.0),('fp20',70.0),('fp01',20.0),('fp33',30.0),('fp34',30.0),('fp19',90.0),('fp06',float(R.randrange(40,110))),('fp37',R.choice([.05,.5,.9])),('fp10',float(R.choice([60,150]))),('fp11',float(R.choice([20,60]))),('fp12',float(R.choice([150,300]))),('fp25',float(R.choice([60,120,400])))]
def own(R): return [('fp01',float(R.choice([30,60]))),('fp02',float(R.choice([100,300]))),('fp03',float(R.choice([60,120,300])))]
SPEC=[('attack',False,[(2,.4),(3,.7),4]),('dead',False,[2]),('flick',False,[2]),('move1',True,[]),('type1',True,[3,4],90),('type5',True,[]),('wait2',False,[]),('waitact1',True,[],24),('waitact2',False,[2,3])]
COLL=(44,'cent','____',(0,20,0),0,0,[(24,'body','st__',(0,4,0),1,0,[]),(18,'head','st__',(0,3,0),3,0,[]),(8,'asil','____',(0,0,0),10,0,[]),(8,'asir','____',(0,0,0),11,0,[])])
def moving(w):
    # Its movements with one that only the bear has, always the same for one copy, whoever asks for them.
    z=type(w)('Chappy'); return z.moves(z.body(JOINTS),SPEC+[('type2',False,[(2,.3),(3,.4),(4,.8)])],'Chappy')
def make(w):
    b=w.body(JOINTS); w.model(b); moving(w); w.coll(COLL); w.parm(numbers(w.R),own(w.R))
    for n in ('moyou_565.1','swallow_565.1'): w.files[f'enemy/data/Chappy/{n}.bti']=w.bti(w.TX[2])
