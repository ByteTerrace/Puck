# The Mamuta.
remains={'Miulin':dict(size=20,min=8,max=15)}
most=1
JOINTS=[('root',None,(0,0,0),8),('jnt_koshi',0,(0,25,0),14),('head',1,(0,15,6),10),('jnt_footR',0,(8,4,0),5),('jnt_footL',0,(-8,4,0),5)]
SPEC=[('attack0',False,[]),('attack1',False,[(2,.4),(3,.7)]),('attack4',False,[]),('dead',False,[2]),('flick',False,[(2,.3),(3,.6)]),('move1',True,[]),('type5',True,[]),('wait1',True,[]),('waitact1',True,[])]
COLL=(40,'cent','____',(0,22,0),0,0,[(20,'body','st__',(0,2,0),1,0,[]),(10,'head','st__',(0,2,0),2,0,[])])
def make(w):
    R=w.R; b=w.body(JOINTS); w.model(b); w.moves(b,SPEC); w.coll(COLL)
    w.parm([('fp00',float(R.choice([300,800]))),('fp31',0.0),('fp17',float(R.choice([20,50]))),('fp18',1.0),('fp16',.5),('fp19',50.0),('fp01',12.0),('fp33',25.0),('fp34',25.0),('fp24',10.0),('fp20',float(R.choice([30,60]))),('fp09',float(R.choice([80,250]))),('fp10',float(R.choice([20,40]))),('fp11',float(R.choice([20,60]))),('fp12',float(R.choice([150,300]))),('fp13',float(R.choice([90,150]))),('fp14',float(R.choice([150,300]))),('fp15',float(R.choice([60,120]))),('fp22',float(R.choice([15,30]))),('fp06',80.0),('fp37',.5)],[('fp08',float(R.choice([25,40])))])
