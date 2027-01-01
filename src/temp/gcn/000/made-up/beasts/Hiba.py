# The fire vent. Something stands near it often, so its reach is wide and it waits for a short time only.
holds=0; drops=()
def make(w,far=None):
    R=w.R
    b=w.body([('root',None,(0,0,0),6),('tube',0,(0,8,0),6)]); w.model(b)
    w.moves(b,[('wait',True,[]),('attack',True,[])])
    w.coll((18,'cent','____',(0,8,0),0,0,[(10,'body','st__',(0,4,0),1,0,[])]))
    w.parm([('fp00',float(R.choice([60,150,300]))),('fp31',0.0),('fp01',10.0),('fp33',20.0),('fp34',20.0),('fp19',60.0),('fp22',45.0),('fp20',float(R.choice([40,60,80]))),('fp23',30.0),('fp24',float(R.choice([1,6]))),*(far or [])],own(R))
def own(R): return [('fp02',float(R.choice([.5,1.5,2.5]))),('fp01',float(R.choice([1,2.5]))),('fp03',10.0),('fp90',.085),('fp91',.05)]
