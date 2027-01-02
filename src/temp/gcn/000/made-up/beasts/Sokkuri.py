# The Skitter Leaf.
remains={'Sokkuri':dict(size=8,min=1,max=2)}
most=4
drops=(0,)
JOINTS=[('root',None,(0,0,0),3),('leaf_joint1',0,(0,5,0),6),('asiL',0,(4,2,0),2),('asiR',0,(-4,2,0),2)]
def numbers(R): return [('fp00',float(R.choice([30,80]))),('fp31',0.0),('fp01',5.0),('fp33',12.0),('fp34',12.0),('fp06',float(R.choice([60,120]))),('fp08',.1),('fp28',10.0),('fp12',float(R.choice([60,120]))),('fp13',180.0),('fp11',40.0),('fp25',60.0),('fp09',float(R.choice([80,200]))),('fp10',float(R.choice([20,60]))),('fp17',50.0),('fp18',1.0),('fp16',.6),('fp19',40.0),('fp37',.5)]
def make(w):
    R=w.R; b=w.body(JOINTS); w.model(b); w.moves(b,[('run1',True,[]),('appear1',False,[]),('wait1',True,[]),('hide1',False,[2]),('dead1',False,[2]),('pdead1',False,[2]),('wrun1',True,[]),('flick1',False,[(2,.2),(3,.4),(4,.7)]),('type5',True,[])])
    w.coll((12,'cent','____',(0,5,0),0,0,[(8,'body','st__',(0,1,0),1,0,[])])); w.parm(numbers(R),[('fp01',float(R.choice([1,2]))),('fp02',.2),('fp03',90.0),('fp04',float(R.choice([10,45]))),('fp11',.3),('fp12',1.0),('fp13',.5)])
