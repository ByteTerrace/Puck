# The Dirigibug, with the bomb rocks that it throws.
remains={'BombSarai':dict(size=14,min=3,max=6)}
most=2
JOINTS=[('root',None,(0,0,0),6),('body_joint1',0,(0,12,0),12),('kuti_joint1',1,(0,-4,8),5),('kamu_jnt1',2,(0,-8,2),3)]+[(f'balloon{i+1}',1,(8*(i-2),14,0),5) for i in range(5)]
SPEC=[('dead1',False,[(2,.1),(3,.2),(4,.3),(5,.4),(6,.5),(7,.6)]),('fall1',True,[(2,.15),(3,.3),(4,.4),(5,.5),(6,.55),(7,.6),(8,.65)]),('flick1',False,[(2,.5)]),('bflick1',False,[(2,.5)]),('mogaki1',True,[(2,.3),(3,.7)]),('release1',False,[(2,.5)]),('run1',True,[]),('run2',True,[]),('supli1',False,[]),('takeoff1',True,[],60),('takeoff2',True,[],40),('type5',True,[]),('wait1',True,[]),('wait2',True,[])]
COLL=(26,'cent','____',(0,12,0),0,0,[(18,'body','st__',(0,0,0),1,0,[])])
def make(w):
    R=w.R; b=w.body(JOINTS); w.model(b); w.moves(b,SPEC); w.coll(COLL)
    w.parm([('fp00',float(R.choice([150,400]))),('fp31',0.0),('fp17',float(R.choice([30,60]))),('fp18',1.0),('fp16',.5),('fp19',50.0),('fp01',12.0),('fp33',20.0),('fp34',20.0),('fp24',10.0),('fp09',float(R.choice([200,400]))),('fp10',float(R.choice([50,100]))),('fp12',float(R.choice([150,300]))),('fp13',float(R.choice([90,180]))),('fp06',80.0),('fp08',.1),('fp28',10.0),('fp37',R.choice([.5,.1])),('fp20',float(R.choice([40,80]))),('fp21',float(R.choice([10,30]))),('fp22',float(R.choice([20,40])))],[('fp01',float(R.choice([60,90]))),('fp03',float(R.choice([30,50]))),('fp31',float(R.choice([.2,.5])))])
