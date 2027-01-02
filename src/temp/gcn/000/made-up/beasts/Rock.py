# The rock that falls from above.
holds=0; drops=(0,0,1,2,3)
def make(w):
    R=w.R
    b=w.body([('root',None,(0,0,0),14),('rock',0,(0,2,0),13)]); w.model(b)
    w.moves(b,[('dead',False,[]),('run',True,[])])
    w.coll((30,'cent','____',(0,0,0),0,0,[(18,'body','____',(0,0,0),1,0,[])]))
    w.parm([('fp00',100.0),('fp31',0.0),('fp01',14.0),('fp33',20.0),('fp34',20.0),('fp19',60.0),('fp14',float(R.choice([60,120]))),('fp12',float(R.choice([100,300]))),('fp26',float(R.choice([150,400]))),('fp15',float(R.choice([.5,2]))),('fp24',float(R.choice([5,200]))),('fp06',float(R.choice([60,140])))],[('fp01',float(R.choice([80,150])))])
