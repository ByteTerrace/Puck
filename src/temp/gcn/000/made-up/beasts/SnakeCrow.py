# The Burrowing Snagret: a long neck out of the ground, of six joints that stretch, and a head with three mouths.
remains={'SnakeCrow':dict(size=45,min=15,max=30),'SnakeWhole':dict(size=45,min=15,max=30)}
holds=.7
most=1
JOINTS=[('root',None,(0,0,0),20),('bodyjnt3',0,(0,-10,0),14),('bodyjnt4',1,(0,24,0),14),('bodyjnt5',2,(0,24,3),13),('bodyjnt6',3,(0,22,4),12),('bodyjnt7',4,(0,20,8),11),('bodyjnt8',5,(0,16,12),11),('headjnt',6,(0,8,14),14),('kutijnt1',7,(0,0,18),8)]
MOUTHS=[('kamujnt%d'%(i+1),8,(0,4*i-4,4),4) for i in range(3)]
LOW=[('bodyjnt2',0,(0,-20,-4),10)]
LEG=[('leg_joint1',1,(0,-6,0),6),('leg_joint2',0,(0,6,4),6),('foot_joint1',0,(0,0,8),6)]
COLL=(130,'cent','____',(0,60,10),0,0,[(18,'head','st__',(0,0,4),7,0,[(9,'kuti','____',(0,0,0),8,0,[])]),(15,'bod1','st__',(0,0,0),1,0,[(15,'bod2','st__',(0,0,0),2,0,[(14,'bod3','st__',(0,0,0),3,0,[(13,'bod4','st__',(0,0,0),4,0,[(12,'bod5','st__',(0,0,0),5,0,[(12,'bod6','st__',(0,0,0),6,0,[])])])])])])])
HITS=lambda: [(0,.1),(2,.2),(3,.45),(4,.7)]
def make(w): shape(w,False)
def shape(w,hops):
    R=w.R; b=w.body(JOINTS+MOUTHS+(LEG if hops else LOW),size=20); w.model(b)
    w.moves(b,[('dead',False,[(2,.2),(3,.4),(4,.6),(5,.8)]),('appear1',False,[(2,.4),(3,.6),(4,.8)]),('appear2',False,[(2,.2),(3,.3),(4,.45),(5,.6),(6,.8)]),('dive',False,[(2,.2),(3,.4),(4,.5),(5,.6)])]
        +[(n,False,HITS()) for n in ('hit_near','hit','hit_far','hit_r','hit_l')]+[('wait1',True,[]),('waitact1',False,[(2,.6)]),('waitact2',True,[])]+([('run1',True,[(2,.2),(3,.7)])] if hops else [])+[('type5',True,[])],lengths=(20,24,30))
    w.coll(COLL)
    w.parm([('fp00',float(R.choice([40,200,700]))),('fp31',0.0),('fp01',60.0),('fp33',70.0),('fp34',60.0),('fp05',float(R.choice([.5,2]))),('fp06',float(R.choice([80,160]))),('fp08',float(R.choice([.05,.1]))),('fp28',float(R.choice([3,8]))),('fp09',float(R.choice([150,300]))),('fp10',float(R.choice([20,50]))),('fp11',80.0),('fp12',float(R.choice([200,350]))),('fp25',90.0),('fp13',float(R.choice([100,170]))),('fp17',float(R.choice([60,150]))),('fp18',10.0),('fp19',float(R.choice([60,100]))),('fp16',float(R.choice([.5,1]))),('fp24',float(R.choice([10,30]))),
        ('ip01',1),('ip02',float(R.choice([4,10]))),('ip03',3),('ip04',12.0),('ip05',6),('ip06',20.0),('ip07',40.0)],
        [('fp01',float(R.choice([.3,.8]))),('fp11',float(R.choice([1,2.5]))),('fp12',float(R.choice([.5,1.5]))),('fp21',300.0)]+([] if hops else [('fp31',float(R.choice([400,1000])))]))
