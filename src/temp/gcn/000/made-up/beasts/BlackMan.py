# The Waterwraith and its two rollers, which are a kind of their own and have their files from here.
most=1
drops=(0,)
mixes=False
MAN=[('root',None,(0,0,0),6),('waist','root',(0,50,0),14),('chest','waist',(0,20,0),16),('head','chest',(0,24,0),14),
    ('shoulderL','chest',(14,8,0),6),('armBL','shoulderL',(10,-6,8),5),('handL','armBL',(6,-10,10),5),('handLend','handL',(2,-6,8),5),
    ('shoulderR','chest',(-14,8,0),6),('armBR','shoulderR',(-10,-6,8),5),('handR','armBR',(-6,-10,10),5),('handRend','handR',(-2,-6,8),5),
    ('clouchL','waist',(8,-4,0),6),('legTL','clouchL',(4,-12,-8),5),('legBL','legTL',(2,-12,-8),5),('footL','legBL',(0,-8,-6),5),
    ('clouchR','waist',(-8,-4,0),6),('legTR','clouchR',(-4,-12,-8),5),('legBR','legTR',(-2,-12,-8),5),('footR','legBR',(0,-8,-6),5)]
CART=[('root',None,(0,0,0),8),('tyrefront','root',(0,22,40),22),('tyreFL','tyrefront',(24,0,0),18),('TyreFR','tyrefront',(-24,0,0),18),('tyreback','root',(0,22,-40),22),('TyreBL','tyreback',(24,0,0),18),('tyreBR','tyreback',(-24,0,0),18)]
def joints(l): at={n:i for i,(n,*_) in enumerate(l)}; return [(n,None if u is None else at[u],p,r) for n,u,p,r in l],at
def make(w):
    R=w.R; J,at=joints(MAN); b=w.body(J); w.LOOKS['kage_mat']=w.LOOKS['stem']; w.dome(b.m,'kage_mat',0,4,4,1,n=6,k=2); w.model(b)
    w.moves(b,[('bend',True,[(2,.2)],30),('bend2',True,[(2,.2)],30),('dead',False,[(2,.2),(3,.4),(4,.6),(5,.8)],40),('flick',False,[(2,.5)]),('flick2',False,[(2,.5)]),('getoff',False,[(2,.2),(3,.5),(4,.7),(5,.9)],40),('move',True,[]),('recover',False,[(2,.2),(3,.4),(4,.7),(5,.8)],40),('run',True,[(2,.25),(3,.75)]),('wait',True,[]),('wait2',True,[]),('walk',True,[(2,.25),(3,.75)]),('through',True,[]),('land',True,[(2,.95)],30)])
    w.files['enemy/data/BlackMan/kagebozu_model.btk']=w.still('btk',60)
    w.coll((80,'cent','____',(0,50,0),0,0,[(18,'kosi','____',(0,0,0),at['waist'],0,[]),(18,'mune','____',(0,0,0),at['chest'],0,[]),(15,'head','____',(0,0,0),at['head'],0,[]),(7,'hanL','____',(0,0,0),at['handLend'],0,[]),(7,'armR','____',(0,0,0),at['armBR'],0,[]),(7,'asiL','____',(0,0,0),at['footL'],0,[])]))
    g=lambda weak:[('fp00',float(R.choice(weak))),('fp31',0.0),('fp01',40.0),('fp33',60.0),('fp34',60.0),('fp06',float(R.choice([60,110]))),('fp08',R.choice([.05,.1])),('fp28',float(R.choice([6,20]))),('fp09',300.0),('fp10',50.0),('fp11',150.0),('fp12',300.0),('fp25',100.0),('fp13',180.0),('fp14',float(R.choice([150,600]))),('fp16',R.choice([.5,1.0])),('fp17',float(R.choice([60,100]))),('fp18',R.choice([.5,1.0])),('fp19',60.0),('fp24',float(R.choice([5,10]))),('ip01',R.choice([2,8])),('ip02',3),('ip03',R.choice([2,8])),('fp37',R.choice([.05,.5]))]
    w.parm(g([40,300]),[('fp01',10.0),('fp02',float(R.choice([90,160]))),('fp03',.1),('fp04',20.0),('fp05',float(R.choice([120,200]))),('fp06',.1),('fp07',10.0),('fp11',float(R.choice([30,60]))),('ip01',R.choice([150,600])),('ip03',R.choice([60,200])),('ip04',R.choice([60,200])),('ip05',R.choice([60,200])),('ip06',R.choice([40,120]))])
    J,at=joints(CART); b=w.body(J,size=10); w.model(b,'Tyre'); w.moves(b,[('tyre_move',True,[]),('tyre_getoff',False,[],30)],'Tyre')
    w.coll((90,'cent','____',(0,30,0),0,0,[(24,'tyr1','____',(0,0,0),at['tyrefront'],0,[]),(20,'tyr2','____',(0,0,0),at['tyreFL'],0,[]),(20,'tyr3','____',(0,0,0),at['TyreFR'],0,[]),(24,'tyr4','____',(0,0,0),at['tyreback'],0,[]),(20,'tyr5','____',(0,0,0),at['TyreBL'],0,[]),(20,'tyr6','____',(0,0,0),at['tyreBR'],0,[])]),'Tyre')
    w.parm(g([20,60,300]),[('fp01',float(R.choice([.5,6])))],folder='Tyre')
