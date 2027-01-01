# The dweevil with fire, whose files the other four use too.
remains={'FireOtakara':dict(size=10,min=1,max=3)}
def make(w,tex='enemy/data/FireOtakara/otakara_red_s3tc.bti'):
    R=w.R
    w.files[tex]=w.bti(w.TX[2])
    if w.name=='FireOtakara' or 'enemy/data/FireOtakara/model.szs' not in w.files:
        b=w.body([('root',None,(0,0,0),6),('center',0,(0,10,0),8),('otakara',0,(0,18,0),3)]); w.model(b,folder='FireOtakara')
        w.moves(b,[('wait1',True,[]),('move1',True,[]),('pivot1',True,[]),('attack1',True,[2,3]),('takeitem',False,[2]),('wait2',True,[]),('move2',True,[]),('pivot2',True,[]),('attack2',True,[2,3]),('dropitem2',False,[2]),('dead',False,[]),('carry',True,[])],folder='FireOtakara',lists='Otakara',lengths=(16,20,24))
        w.coll((20,'cent','____',(0,0,0),1,0,[(10,'body','st__',(0,0,0),1,0,[])]),folder='Otakara')
    w.parm([('fp00',float(R.choice([60,200,900]))),('fp31',0.0),('fp01',10.0),('fp33',20.0),('fp34',20.0),('fp06',float(R.randrange(40,160))),('fp08',R.choice([.1,.3])),('fp28',R.choice([5.0,20.0])),('fp09',float(R.choice([400,1500,4000]))),('fp10',30.0),('fp11',70.0),('fp12',float(R.choice([300,1500,4000]))),('fp25',50.0),('fp13',180.0),('fp14',100.0),('fp26',50.0),('fp20',40.0),('fp21',30.0),('fp22',float(R.choice([40,70]))),('fp24',5.0),('fp16',R.choice([.5,1.0])),('fp17',60.0),('ip01',R.choice([2,8])),('ip02',3),('ip03',R.choice([2,8])),('fp37',R.choice([.05,.5]))],[('fp01',float(R.choice([40,150]))),('fp10',R.choice([.5,1.0])),('fp11',R.choice([.5,1.25])),('fp21',R.choice([.5,2.5]))])
