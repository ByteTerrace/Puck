# The Snitchbugs.
remains={'Demon':dict(size=14,min=3,max=6)}
most=2
JOINTS=[('root',None,(0,0,0),6),('bodyjnt',0,(0,10,0),10),('rkamujnt',1,(6,-10,8),4),('lkamujnt',1,(-6,-10,8),4)]
SPEC=[('wait1',True,[]),('move1',True,[]),('attack1',False,[(2,.15),(3,.6),(4,.8)],50),('waitact2',True,[]),('waitact1',False,[(2,.2),(3,.5),(4,.8)]),('flick',False,[(2,.5)]),('type1',True,[2]),('type2',True,[]),('type3',True,[]),('type4',False,[]),('dead',False,[]),('type5',True,[])]
COLL=(22,'cent','____',(0,10,0),0,0,[(14,'body','st__',(0,2,0),1,0,[])])
def make(w):
    R=w.R; b=w.body(JOINTS); w.model(b); w.moves(b,SPEC); w.coll(COLL)
    w.parm([('fp00',float(R.choice([150,400]))),('fp31',0.0),('fp17',float(R.choice([30,60]))),('fp18',1.0),('fp16',.5),('fp19',50.0),('fp01',12.0),('fp33',20.0),('fp34',20.0),('fp24',10.0),('fp09',float(R.choice([200,400]))),('fp10',float(R.choice([50,100]))),('fp12',float(R.choice([150,300]))),('fp13',float(R.choice([90,180]))),('fp06',80.0),('fp08',.1),('fp28',10.0),('fp37',.5)],[('fp01',float(R.choice([70,100]))),('fp02',float(R.choice([60,90]))),('fp03',float(R.choice([30,50]))),('fp21',float(R.choice([.1,.5]))),('fp31',float(R.choice([.2,.4])))])
