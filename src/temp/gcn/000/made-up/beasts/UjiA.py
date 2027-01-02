# The Sheargrubs: what this file makes, the other ones use too.
remains={'UjiA':dict(size=8,min=1,max=2)}
most=6
drops=(0,)
JOINTS=[('root',None,(0,0,0),3),('ujinnko_m',0,(0,5,0),5),('kosijnt',1,(0,1,-4),5),('kamujnt',1,(0,2,8),3),('ujinnko_o',1,(0,1,2),3),('tobinnko',1,(0,1,1),3),('yoroimushi',1,(0,2,0),5)]
COLL=(13,'cent','____',(0,5,0),0,0,[(8,'body','st__',(0,0,0),1,0,[])])
# The male ones move by these files too, with a longer list.
ALL=[('dead',False,[]),('dead_p',False,[]),('type1',False,[]),('type2',False,[]),('move1',True,[]),('attack1',False,[(2,.5)]),('attack2',False,[(2,.2),(3,.8),(4,.5)]),('type3',False,[(2,.5)]),('type5',True,[])]
def moving(w):
    z=type(w)('UjiA'); return z.moves(z.body(JOINTS),ALL,'UjiA')
def numbers(R,health=(20,60)): return [('fp00',float(R.choice(health))),('fp31',0.0),('fp01',5.0),('fp33',12.0),('fp34',12.0),('fp06',float(R.choice([40,80]))),('fp12',float(R.choice([80,200]))),('fp13',180.0),('fp11',40.0),('fp25',60.0),('fp09',float(R.choice([60,150]))),('fp10',float(R.choice([8,15]))),('fp20',float(R.choice([15,25]))),('fp21',float(R.choice([10,30]))),('fp22',20.0),('fp23',45.0),('fp24',2.0),('fp37',.5)]
def make(w):
    b=w.body(JOINTS); w.model(b); l=dict(moving(w)); w.parms['ujia/enemyAnimMgr.txt']=w.motions([(n+'.bca',l[n+'.bca']) for n in 'dead dead_p type1 type2 move1 attack1 type5'.split()])
    w.coll(COLL); w.parm(numbers(w.R),[('fp01',25.0)])
