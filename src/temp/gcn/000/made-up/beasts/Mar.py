# The Blowhogs that fly.
most=2
JOINTS=[('root',None,(0,0,0),6),('mune',0,(0,10,0),14),('head',1,(0,6,14),8),('hana3',2,(0,-4,10),4)]
def moves(laughs): return [('dead',False,[]),('dead2',False,[]),('damage',False,[(2,.5)]),('flick',False,[(2,.5)]),('wait2',True,[]),('move1',True,[]),('move2',False,[]),('type1',False,[(2,.4)]),('type2',True,[]),('attack',False,[(2,.25)],50)]+([('waitact1',False,[])] if laughs else [])
COLL=(34,'cent','____',(0,10,0),0,0,[(20,'body','st__',(0,0,0),1,0,[]),(10,'head','st__',(0,0,0),2,0,[])])
def make(w,laughs=False):
    stem='enemy/data/Hanachirashi/hanachirashi_model' if laughs else 'enemy/data/Mar/fuusen_model'
    for k in ('btk','brk'): w.files[f'{stem}.{k}']=w.still(k,30)
    R=w.R; b=w.body(JOINTS); w.model(b); w.moves(b,moves(laughs)); w.coll(COLL)
    w.parm([('fp00',float(R.choice([150,400]))),('fp31',0.0),('fp17',float(R.choice([30,60]))),('fp18',1.0),('fp16',.5),('fp19',50.0),('fp01',20.0),('fp33',20.0),('fp34',20.0),('fp24',10.0),('fp09',float(R.choice([200,400]))),('fp10',float(R.choice([50,100]))),('fp11',float(R.choice([30,90]))),('fp12',float(R.choice([150,300]))),('fp13',float(R.choice([90,180]))),('fp06',80.0),('fp08',.1),('fp28',10.0),('fp37',R.choice([.5,.1])),('fp20',float(R.choice([50,90]))),('fp21',float(R.choice([30,60]))),('fp22',float(R.choice([150,250]))),('fp23',float(R.choice([15,30])))],[('fp01',float(R.choice([60,90]))),('ip01',R.choice([3,10])),('fp04',float(R.choice([1,3]))),('fp10',float(R.choice([1,3])))])
