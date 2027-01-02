# The Jellyfloats: a small one, and a large one that takes captains too.
most=2
JOINTS=[('root',None,(0,0,0),6),('koshi1',0,(0,10,0),12),('center',1,(0,6,0),14),('nyoro',1,(0,-6,0),4),('Ltuno2',2,(-8,10,0),3),('Rtuno2',2,(8,10,0),3),('Proom',1,(0,4,0),5)]
SPEC=[('dead1',False,[(2,.2),(3,.7)],90),('dead2',False,[(2,.2),(3,.7)],90),('flick1',False,[(2,.4)],60),('flick2',False,[(2,.3),(3,.8)],50),('wait',True,[]),('move1',True,[]),('move2',False,[]),('type1',False,[(2,.35)],85),('type2',True,[],80),('attack',True,[(2,.15)],120)]
def coll(big): return (34 if big else 28,'cent','____',(0,12,0),0,0,[(20 if big else 16,'body','st__',(0,0,0),2,0,[]),(22 if big else 16,'suck','____',(0,2,0),2,0,[])])
def make(w,big=False):
    R=w.R; b=w.body(JOINTS); w.model(b); w.moves(b,SPEC); w.coll(coll(big))
    w.parm([('fp00',float(R.choice([150,400]))),('fp31',0.0),('fp17',float(R.choice([30,60]))),('fp18',1.0),('fp16',.5),('fp19',50.0),('fp01',20.0),('fp33',20.0),('fp34',20.0),('fp24',10.0),('fp09',float(R.choice([200,400]))),('fp10',float(R.choice([50,100]))),('fp12',float(R.choice([150,300]))),('fp13',float(R.choice([90,180]))),('fp06',80.0),('fp08',.1),('fp28',10.0),('fp37',R.choice([.5,.1])),('fp20',float(R.choice([40,70]))),('fp21',float(R.choice([30,60]))),('fp22',float(R.choice([50,90])))],[('fp01',float(R.choice([60,90]))),('ip01',R.choice([3,10])),('fp04',float(R.choice([1,3]))),('fp10',float(R.choice([1,3]))),('fp12',R.choice([.05,.2])),('ip11',R.choice([3,10]))])
