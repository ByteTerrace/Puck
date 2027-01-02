# The Candypop Buds: the six kinds go by these files.
holds=0; drops=(0,); mixes=False
JOINTS=[('root',None,(0,0,0),8),('jnt_center',0,(0,14,0),10),('hana',1,(0,4,0),8)]
SPEC=[('wait1',True,[]),('dead',False,[2]),('type1',False,[(2,.5)]),('type2',False,[]),('type3',False,[(2,.4)]),('type4',False,[])]
COLL=(44,'cent','____',(0,16,0),0,0,[(28,'slot','____',(0,16,0),1,0,[]),(12,'body','____',(0,2,0),0,0,[])])
def make(w):
    R=w.R; b=w.body(JOINTS); w.LOOKS['hanabira1_v']=w.LOOKS['cap']; w.dome(b.m,'hanabira1_v',2,6,6,1,n=6,k=2); w.model(b); w.moves(b,SPEC); w.coll(COLL)
    w.parm([('fp00',500.0),('fp31',0.0),('fp01',10.0),('fp33',26.0),('fp34',26.0),('fp24',10.0)],[('ip01',R.choice([3,8])),('ip11',R.choice([1,3])),('ip13',R.choice([3,7])),('fp01',float(R.choice([2,4]))),('fp02',float(R.choice([.6,1.25]))),('fp03',.15)])
