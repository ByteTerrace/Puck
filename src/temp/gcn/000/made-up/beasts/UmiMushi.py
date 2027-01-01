# The two Bloysters: a slug with a mouth full of tongues and a bulb on its tail.
import struct
remains={'UmiMushi':dict(size=40,min=15,max=30),'UmiMushiBlind':dict(size=40,min=15,max=30)}
holds=.7
most=1
JOINTS=[('root',None,(0,0,0),20),('head_joint1',0,(0,50,30),24),('eyes_joint1',1,(0,40,10),8),('ef_eye_r',2,(-10,0,4),4),('ef_eye_l',2,(10,0,4),4),('kuti_joint1',1,(0,-10,22),12),('bero_joint1',5,(0,0,20),8),('ketu_joint1',0,(0,40,-40),26),('weak_joint1',7,(0,10,-30),14),('weak_joint2',8,(0,6,-22),16)]
MOUTHS=[('kamu_joint%d'%(i+1),6,((i%3-1)*14,0,(i//3)*16),4) for i in range(7)]
COLL=(140,'cent','____',(0,45,-10),0,0,[(34,'head','____',(0,0,0),1,0,[]),(20,'kuti','____',(0,0,0),5,0,[]),(36,'ketu','____',(0,0,0),7,0,[]),(18,'weak','st__',(0,0,0),9,0,[])])
def make(w):
    R=w.R; b=w.body(JOINTS+MOUTHS,size=20); w.LOOKS['cc_mat1_v']=w.LOOKS['cap']; w.dome(b.m,'cc_mat1_v',9,16,14,1,n=6,k=2); w.model(b)
    w.moves(b,[('attack1',False,[(3,.2),(4,.3),(5,.5),(6,.8)]),('dead1',False,[2,3,4]),('eat1',False,[]),('flick1',False,[(2,.5)]),('run1',True,[]),('search1',False,[]),('srun1',True,[]),('sturn1',True,[]),('type5',True,[]),('outview1',False,[]),('fsearch1',False,[])],lengths=(20,24,30))
    w.coll(COLL)
    w.files['enemy/data/UmiMushi/umimusi_model1.btk']=b'J3D1btk1'+struct.pack('>II',128,1)+b'SVR1'+b'\xff'*12+b'TTK1'+struct.pack('>IBBH',96,2,0,60)+bytes(84)
    w.parm([('fp00',float(R.choice([40,300,900]))),('fp31',0.0),('fp01',float(R.choice([50,80]))),('fp33',70.0),('fp34',60.0),('fp06',float(R.choice([20,60]))),('fp08',float(R.choice([.05,.1]))),('fp28',float(R.choice([2,5]))),('fp09',200.0),('fp14',float(R.choice([150,300]))),('fp15',float(R.choice([60,120]))),('fp17',float(R.choice([60,150]))),('fp18',10.0),('fp19',float(R.choice([60,100]))),('fp16',float(R.choice([.5,1]))),('fp22',float(R.choice([90,140]))),('fp23',float(R.choice([20,40]))),('fp24',float(R.choice([10,30]))),
        ('ip01',1),('ip02',float(R.choice([4,10]))),('ip03',3),('ip04',12.0),('ip05',6),('ip06',20.0),('ip07',40.0)],
        [('fp01',float(R.choice([.1,.5]))),('fp02',float(R.choice([30,60]))),('fp03',10.0),('fp04',float(R.choice([20,60]))),('fp06',float(R.choice([.05,.1]))),('fp07',float(R.choice([2,5]))),('fp09',float(R.choice([.2,1]))),('fp10',float(R.choice([150,300]))),('fp11',300.0),('fp12',float(R.choice([40,200,500]))),('fp13',float(R.choice([40,100]))),('fp14',float(R.choice([60,200]))),('ip01',R.choice([20,60]))])
