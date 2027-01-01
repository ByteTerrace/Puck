# The beetle that sparks with another one: several of them in most places, who soon look for each other.
drops=(0,0,0,1); most=5
remains={'ElecBug':dict(size=10,min=1,max=3)}
def make(w):
    R=w.R
    b=w.body([('root',None,(0,0,0),8),('body',0,(0,8,0),10)]); w.model(b)
    w.moves(b,[('dead',False,[]),('move1',True,[]),('wait1',True,[]),('attack1',True,[]),('attack2',True,[2]),('flick1',True,[]),('flick2',False,[]),('carry',True,[])],lengths=(16,20,24))
    w.coll((18,'cent','____',(0,0,0),1,0,[(12,'body','st__',(0,0,0),1,0,[])]))
    w.parm([('fp00',float(R.choice([60,200]))),('fp31',0.0),('fp01',10.0),('fp33',20.0),('fp34',15.0),('fp06',float(R.randrange(30,90))),('fp08',R.choice([.1,.3])),('fp28',R.choice([5.0,20.0])),('fp09',float(R.choice([100,200]))),('fp10',30.0),('fp11',70.0),('fp12',200.0),('fp25',50.0),('fp13',180.0),('fp14',float(R.choice([60,100]))),('fp26',float(R.choice([50,100]))),('fp24',float(R.choice([5,10]))),('fp37',R.choice([.05,.5]))],[('fp01',float(R.choice([2,5]))),('fp02',R.choice([.5,1.5])),('fp11',float(R.choice([3,6])))])
