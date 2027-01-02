# The mites. Each that stands in a cave calls nine more out of the ground.
remains={'TamagoMushi':dict(size=6,min=1,max=2)}; drops=(0,0,0,1); most=1; holds=.1
def make(w):
    R=w.R
    b=w.body([('root',None,(0,0,0),4),('koshijnt',0,(0,4,0),4)],6,8); w.model(b)
    w.moves(b,[('dead',False,[]),('dive',False,[]),('move',True,[]),('set',False,[2]),('wait',True,[]),('carry',True,[])])
    w.coll((10,'cent','____',(0,4,0),0,0,[(6,'body','____',(0,4,0),1,0,[])]))
    w.parm([('fp00',float(R.choice([20,80]))),('fp31',0.0),('fp01',5.0),('fp33',10.0),('fp34',10.0),('fp19',60.0),('fp06',float(R.choice([60,100]))),('fp10',float(R.choice([60,150]))),('fp08',R.choice([.1,.2])),('fp28',float(R.choice([5,10])))],[('fp01',float(R.choice([150,300]))),('fp02',float(R.choice([80,150]))),('fp03',R.choice([.3,.7,1.0])),('ip01',20),('ip02',60),('ip03',5),('ip04',30)])
