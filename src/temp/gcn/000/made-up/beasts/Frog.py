# The Wollywogs.
remains={'Frog':dict(size=18,min=5,max=10)}
most=3
JOINTS=[('root',None,(0,0,0),6),('body',0,(0,16,0),14),('head',1,(0,6,12),8),('asiL',0,(10,4,-4),4),('asiR',0,(-10,4,-4),4)]
SPEC=[('dead',False,[2]),('wait1',False,[]),('waitact2',False,[]),('move1',True,[(2,.35),(3,.65)]),('waitact1',True,[]),('type1',False,[(2,.5)]),('wait2',True,[]),('type2',False,[]),('attack',False,[]),('damage',False,[]),('type5',True,[])]
COLL=(30,'cent','____',(0,16,0),0,0,[(16,'body','st__',(0,2,0),1,0,[]),(10,'head','st__',(0,2,0),2,0,[])])
def make(w,jump=(1.0,1.5)):
    R=w.R; b=w.body(JOINTS); w.model(b); w.moves(b,SPEC); w.coll(COLL)
    w.parm([('fp00',float(R.choice([200,500]))),('fp31',0.0),('fp17',float(R.choice([15,60]))),('fp18',1.0),('fp16',.5),('fp19',50.0),('fp01',12.0),('fp33',25.0),('fp34',25.0),('fp24',10.0),('fp20',float(R.choice([90,150]))),('fp21',float(R.choice([15,40]))),('fp12',float(R.choice([150,300]))),('fp13',float(R.choice([90,150]))),('fp09',float(R.choice([60,200]))),('fp10',float(R.choice([20,40]))),('fp06',float(R.choice([60,120]))),('fp29',float(R.choice([2,10]))),('fp37',.5)],[('fp01',float(R.choice(jump))),('fp02',float(R.choice([300,450]))),('fp03',float(R.choice([.1,.5]))),('fp04',float(R.choice([200,300])))])
