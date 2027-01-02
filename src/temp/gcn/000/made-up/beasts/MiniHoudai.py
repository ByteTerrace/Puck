# The Gatling Groinks: one that walks and one that stands.
remains={'MiniHoudai':dict(size=18,min=3,max=8)}
most=2
JOINTS=[('root',None,(0,0,0),6),('kosi',0,(0,22,0),14),('kuti',1,(0,8,12),5),('head',1,(0,14,0),8),('sebire1',1,(5,10,-10),3),('sebire2',1,(-5,10,-10),3),('handL',1,(12,-20,0),4),('handR',1,(-12,-20,0),4)]
SPEC=[('walk1',True,[(2,.5)]),('search1',False,[]),('turn1',True,[]),('attack1',False,[(2,.2),(3,.3),(4,.5),(5,.7)]),('flick1',False,[(2,.5)]),('dead1',False,[(2,.4),(3,.7)]),('type5',True,[]),('rebirth',False,[(2,.3),(3,.7)])]
COLL=(40,'cent','____',(0,20,0),0,0,[(16,'body','st__',(0,0,0),1,0,[]),(9,'head','st__',(0,0,0),3,0,[])])
def make(w):
    R=w.R
    if w.name=='MiniHoudai' or 'enemy/data/MiniHoudai/model.szs' not in w.files:
        b=w.body(JOINTS); w.model(b,folder='MiniHoudai'); w.moves(b,SPEC,folder='MiniHoudai'); w.coll(COLL,folder='MiniHoudai')
    w.parm([('fp00',float(R.choice([150,500]))),('fp31',0.0),('fp01',20.0),('fp33',26.0),('fp34',26.0),('fp06',float(R.randrange(30,70))),('fp08',R.choice([.1,.3])),('fp28',R.choice([5.0,20.0])),('fp09',float(R.choice([200,400]))),('fp10',float(R.choice([30,60]))),('fp12',float(R.choice([200,350]))),('fp25',50.0),('fp13',float(R.choice([60,120]))),('fp14',float(R.choice([150,300]))),('fp21',float(R.choice([10,30]))),('fp20',float(R.choice([20,40]))),('fp22',float(R.choice([15,30]))),('fp23',float(R.choice([30,60]))),('fp24',float(R.choice([5,10]))),('fp29',float(R.choice([1,5]))),('fp16',R.choice([.5,1.0])),('fp17',float(R.choice([60,100]))),('fp18',R.choice([.5,1.0])),('fp19',50.0),('ip01',R.choice([2,8])),('ip02',3),('ip03',R.choice([2,8])),('fp37',R.choice([.05,.5]))],[('fp11',float(R.choice([2,5,500]))),('fp12',float(R.choice([1,3])))])
