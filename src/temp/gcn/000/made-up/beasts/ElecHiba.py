# The two poles with sparks between them.
holds=0; drops=(); most=2
def make(w):
    R=w.R
    b=w.body([('root',None,(0,0,0),6),('tube',0,(0,12,0),6)]); w.model(b)
    w.moves(b,[('wait',True,[])])
    w.coll((20,'cent','____',(0,10,0),0,0,[(10,'body','st__',(0,4,0),1,0,[])]))
    w.parm([('fp00',float(R.choice([60,150,300]))),('fp31',0.0),('fp01',10.0),('fp33',20.0),('fp34',20.0),('fp19',60.0),('fp14',float(R.choice([100,200]))),('fp26',100.0),('fp22',float(R.choice([10,30]))),('fp20',float(R.choice([10,25]))),('fp21',float(R.choice([20,40]))),('fp23',20.0),('fp24',6.0)],[('fp02',float(R.choice([.5,1.5]))),('fp03',float(R.choice([.3,1]))),('fp01',float(R.choice([1,2.5]))),('fp04',10.0),('fp90',.085),('fp91',.05)])
