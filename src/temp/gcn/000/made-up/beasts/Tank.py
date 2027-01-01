# The blowhog with fire.
remains={'Tank':dict(size=15,min=3,max=6)}
def make(w,tex='enemy/data/Tank/fire_butadokkuri_main_s3tc.bti'):
    R=w.R
    w.files[tex]=w.bti(w.TX[2])
    if w.name=='Tank' or 'enemy/data/Tank/model.szs' not in w.files:
        b=w.body([('root',None,(0,0,0),12),('hoppe',0,(0,10,14),6),('rsuneR',0,(-8,-8,-4),4),('rsuneL',0,(8,-8,-4),4),('fsuneR',0,(-8,-8,8),4),('fsuneL',0,(8,-8,8),4)]); w.model(b,folder='Tank')
        w.moves(b,[('dead',False,[]),('move1',True,[]),('flick',False,[2]),('attack',True,[2]),('waitact1',True,[]),('waitact2',False,[]),('type5',True,[])],folder='Tank')
        w.coll((30,'cent','____',(0,14,0),0,0,[(18,'body','st__',(0,4,0),0,0,[]),(9,'head','st__',(0,0,0),1,0,[])]),folder='Tank')
    w.parm([('fp00',float(R.choice([150,400]))),('fp31',0.0),('fp01',14.0),('fp33',20.0),('fp34',20.0),('fp06',float(R.randrange(20,70))),('fp08',R.choice([.1,.3])),('fp09',100.0),('fp10',30.0),('fp11',70.0),('fp12',float(R.choice([150,300]))),('fp25',50.0),('fp13',90.0),('fp20',float(R.choice([80,140]))),('fp21',30.0),('fp22',float(R.choice([20,40]))),('fp24',6.0),('fp29',float(R.choice([1,5]))),('fp19',60.0),('fp37',R.choice([.05,.5]))])
