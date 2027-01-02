# The Emperor Bulblax: a large body with a long tongue, on which his mouths are.
remains={'KingChappy':dict(size=45,min=20,max=40)}
most=2
JOINTS=[('root',None,(0,0,0),20),('kosijnt',0,(0,45,0),40),('asiL',1,(25,-38,5),12),('asiR',1,(-25,-38,5),12),('kuti',1,(0,-10,35),22),('hana',4,(0,15,10),8),('bero1',4,(0,0,10),8),('bero2',6,(0,0,16),8),('bero5',7,(0,0,16),8),('bero6',8,(0,0,16),8)]
MOUTHS=[('kamu%d'%(i+1),(4,6,7,8,9)[i//2],((-1)**i*8,0,4),4) for i in range(9)]
EYES=[('eye3R',5,(-8,12,0),4),('eye3L',5,(8,12,0),4)]
COLL=(110,'cent','____',(0,45,0),0,0,[(38,'back','_t__',(0,6,-8),1,0,[]),(30,'ketu','_t__',(0,-4,-30),1,0,[]),(26,'kuti','st__',(0,0,4),4,0,[(12,'hana','st__',(0,0,0),5,0,[])])])
def make(w):
    R=w.R; b=w.body(JOINTS+MOUTHS+EYES,size=20); w.model(b)
    w.moves(b,[('attack',False,[2,(3,.2),(6,.4),(5,.9)]),('cry',False,[(2,.1),(3,.3),(4,.5),(5,.8),(6,.9)]),('damage',True,[(2,.1),(3,.2),(4,.4),(6,.5)]),('dead',False,[(2,.6)]),('dive',False,[(2,.2),(4,.7)]),('flick',False,[(2,.3),(3,.5)]),('move1',True,[]),('type1',False,[]),('type2',False,[]),('type3',False,[(2,.1),(3,.3),(4,.6)]),('wait2',True,[]),('waitact1',True,[]),('waitact2',False,[]),('carry',True,[])],lengths=(20,24,30,40))
    w.coll(COLL)
    w.parm([('fp00',float(R.choice([300,900]))),('fp31',0.0),('fp01',40.0),('fp33',70.0),('fp34',60.0),('fp32',110.0),('fp06',float(R.choice([40,80]))),('fp08',float(R.choice([.05,.1]))),('fp28',float(R.choice([3,8]))),('fp09',float(R.choice([150,300]))),('fp10',float(R.choice([20,50]))),('fp11',80.0),('fp12',float(R.choice([150,300]))),('fp25',90.0),('fp13',float(R.choice([90,160]))),('fp14',float(R.choice([150,300]))),('fp15',float(R.choice([60,120]))),('fp17',float(R.choice([60,150]))),('fp18',10.0),('fp19',float(R.choice([60,100]))),('fp16',float(R.choice([.5,1]))),('fp20',float(R.choice([120,160]))),('fp21',float(R.choice([20,40]))),('fp24',float(R.choice([10,30]))),
        ('ip01',1),('ip02',float(R.choice([4,10]))),('ip03',3),('ip04',12.0),('ip05',6),('ip06',20.0),('ip07',40.0)],
        [('fp01',float(R.choice([20,40]))),('fp02',float(R.choice([100,250]))),('fp03',float(R.choice([45,120]))),('fp04',float(R.choice([100,250]))),('fp05',float(R.choice([50,200]))),('fp06',float(R.choice([50,70]))),('fp07',10.0),('fp08',45.0),('fp09',100.0),('fp10',float(R.choice([100,200]))),('fp11',float(R.choice([1,1.5]))),('fp12',float(R.choice([0,.5]))),('fp13',.5),('fp14',300.0),('fp15',float(R.choice([1.25,1.5]))),('fp16',float(R.choice([400,1000]))),('fp17',80.0),('fp18',.1),('fp19',10.0),('fp20',30.0),('fp21',150.0),('ip01',R.choice([60,200])),('ip02',R.choice([30,120])),('ip03',R.choice([10,40]))])
