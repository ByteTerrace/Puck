# The Empress Bulblax: long, with an end from which her young come, and a list for the glow of it with nothing in it.
import struct
remains={'Queen':dict(size=45,min=20,max=40)}
most=1
JOINTS=[('root',None,(0,0,0),20),('body1',0,(0,35,20),30),('neck1',1,(0,5,25),16),('neck3',2,(0,0,12),14),('neck5',3,(0,0,12),12),('head',4,(0,0,15),18),('body3',0,(0,35,-15),30),('body4',6,(0,0,-30),30),('body5',7,(0,0,-30),28),('body_end',8,(0,-5,-30),10)]
COLL=(150,'cent','____',(0,35,-20),0,0,[(30,'head','st__',(0,0,8),5,0,[(12,'nose','st__',(0,4,16),5,0,[])]),(34,'bod1','st__',(0,0,0),1,0,[]),(34,'bod3','st__',(0,0,0),6,0,[]),(34,'bod4','st__',(0,0,0),7,0,[]),(32,'bod5','st__',(0,0,0),8,0,[])])
def make(w):
    R=w.R; b=w.body(JOINTS,size=20); w.model(b)
    w.moves(b,[('dead',False,[(2,.5)]),('sleep',True,[2]),('wait1',True,[]),('damage',True,[]),('flick',False,[(2,.5)]),('rollingL',True,[2]),('rollingR',True,[2]),('born',False,[(2,.5)]),('carry',True,[])])
    w.coll(COLL)
    w.files['enemy/data/Queen/queenchappy_model.btk']=b'J3D1btk1'+struct.pack('>II',128,1)+b'SVR1'+b'\xff'*12+b'TTK1'+struct.pack('>IBBH',96,2,0,60)+bytes(84)
    w.parm([('fp00',float(R.choice([300,900]))),('fp31',0.0),('fp01',40.0),('fp33',60.0),('fp34',60.0),('fp19',200.0),('fp06',float(R.choice([80,140]))),('fp09',float(R.choice([150,250]))),('fp10',float(R.choice([0,20]))),('fp17',float(R.choice([60,150]))),('fp18',10.0),('fp22',float(R.choice([60,110]))),('fp23',float(R.choice([30,45]))),('fp24',float(R.choice([10,30]))),('fp14',float(R.choice([60,120]))),('fp29',float(R.choice([10,25]))),('fp37',.5),
        ('ip01',1),('ip02',float(R.choice([4,10]))),('ip03',3),('ip04',12.0),('ip05',6),('ip06',20.0),('ip07',40.0)],[('fp01',float(R.choice([2,6]))),('fp02',float(R.choice([0,2]))),('fp11',float(R.choice([400,800]))),('ip01',R.choice([6,20])),('ip02',R.choice([2,5]))])
