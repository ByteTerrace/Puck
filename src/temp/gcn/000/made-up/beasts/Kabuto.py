# The young Cannon Beetles: a green one, a red one and one that sits in the ground.
remains={'Kabuto':dict(size=12,min=2,max=5)}
most=2
JOINTS=[('root',None,(0,0,0),6),('center',0,(0,12,0),14),('mouth',1,(0,0,16),5),('rhand2',1,(-10,-8,8),4),('rleg',1,(-10,-8,-8),4),('lhand2',1,(10,-8,8),4),('lleg',1,(10,-8,-8),4),('head',1,(0,6,10),6)]
SPEC=[('dead',False,[]),('move1',True,[]),('flick',False,[(2,.5)]),('attack',False,[(2,.5)]),('pivot',True,[]),('wait1',True,[]),('k_pivot',True,[]),('k_wait',True,[]),('k_attack',False,[(2,.5)]),('k_flick',False,[(2,.5)]),('k_dead',False,[]),('k_appear',False,[]),('k_hide',False,[]),('carry',True,[])]
COLL=(30,'cent','____',(0,12,0),0,0,[(18,'body','st__',(0,0,0),1,0,[]),(8,'head','st__',(0,0,0),2,0,[])])
def make(w,tex='enemy/data/Kabuto/babykabuto_green_s3tc.bti'):
    R=w.R; w.files[tex]=w.bti(w.TX[2])
    if w.name=='Kabuto' or 'enemy/data/Kabuto/model.szs' not in w.files:
        b=w.body(JOINTS); w.model(b,folder='Kabuto'); w.moves(b,SPEC,folder='Kabuto'); w.coll(COLL,folder='Kabuto')
    w.parm([('fp00',float(R.choice([150,400]))),('fp31',0.0),('fp01',16.0),('fp33',20.0),('fp34',20.0),('fp06',float(R.randrange(30,80))),('fp08',R.choice([.1,.3])),('fp28',R.choice([5.0,20.0])),('fp09',float(R.choice([150,300]))),('fp10',float(R.choice([30,60]))),('fp12',float(R.choice([150,300]))),('fp25',50.0),('fp13',float(R.choice([60,120]))),('fp21',float(R.choice([10,30]))),('fp24',6.0),('fp29',float(R.choice([1,5]))),('fp16',R.choice([.5,1.0])),('fp17',float(R.choice([60,100]))),('fp18',R.choice([.5,1.0])),('fp19',50.0),('ip01',R.choice([2,8])),('ip02',3),('ip03',R.choice([2,8])),('fp37',R.choice([.05,.5]))])
