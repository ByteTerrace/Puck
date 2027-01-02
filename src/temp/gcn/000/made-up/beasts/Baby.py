# The Bulborb larva. It is born by others too, and also lives alone here.
most=6; holds=0
def make(w):
    R=w.R; b=w.body([('root',None,(0,0,0),5),('body',0,(0,6,0),7),('kamu',1,(0,0,9),4)]); w.model(b)
    w.moves(b,[('dead',False,[]),('dead_p',False,[]),('move1',True,[]),('attack1',False,[(2,.35),(3,.7)]),('attack2',False,[]),('type1',True,[])])
    w.coll((14,'cent','____',(0,6,0),0,0,[(8,'body','st__',(0,0,0),1,0,[])]))
    w.parm([('fp00',float(R.choice([10,40]))),('fp31',0.0),('fp01',5.0),('fp33',12.0),('fp34',12.0),('fp19',30.0),('fp06',float(R.choice([60,110]))),('fp08',float(R.choice([.1,.3]))),('fp28',float(R.choice([8,15]))),('fp12',float(R.choice([150,300]))),('fp13',float(R.choice([90,180]))),('fp20',float(R.choice([25,40]))),('fp21',float(R.choice([20,40]))),('fp22',35.0),('fp23',40.0),('fp24',5.0)],[('fp01',300.0),('fp11',float(R.choice([.2,.8])))])
