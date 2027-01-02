# The Antenna Beetle.
remains={'Fuefuki':dict(size=20,min=5,max=10)}
most=1
JOINTS=[('root',None,(0,0,0),8),('body',0,(0,20,0),14),('head',1,(0,8,14),9),('asiL',0,(12,4,0),4),('asiR',0,(-12,4,0),4)]
SPEC=[('dead',False,[]),('wait2',False,[(2,.3),(3,.6)]),('wait3',False,[(2,.4),(3,.8)]),('move1',True,[]),('waitact1',True,[]),('wait1',True,[]),('attack1',True,[]),('damage',True,[]),('type1',False,[(2,.2),(3,.5)]),('type5',True,[])]
COLL=(40,'cent','____',(0,20,0),0,0,[(20,'body','st__',(0,2,0),1,0,[]),(10,'head','st__',(0,2,0),2,0,[])])
def make(w):
    R=w.R; b=w.body(JOINTS); w.model(b); w.moves(b,SPEC); w.coll(COLL)
    w.parm([('fp00',float(R.choice([300,800]))),('fp31',0.0),('fp17',float(R.choice([20,50]))),('fp18',1.0),('fp16',.5),('fp19',50.0),('fp01',12.0),('fp33',25.0),('fp34',25.0),('fp24',10.0),('fp09',float(R.choice([150,250]))),('fp10',float(R.choice([20,40]))),('fp11',float(R.choice([5,30]))),('fp22',float(R.choice([100,200]))),('fp06',float(R.choice([60,100]))),('fp08',.1),('fp28',10.0),('fp37',.5)],[('fp01',float(R.choice([8,20]))),('fp02',float(R.choice([2,6]))),('fp03',1.0),('fp12',float(R.choice([1,3]))),('fp13',float(R.choice([3,6]))),('fp31',.5)])
