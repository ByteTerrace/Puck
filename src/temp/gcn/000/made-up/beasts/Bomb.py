# The bomb rock. It takes few blows and its time is short, so that it goes off in most plays.
holds=0; drops=(0,0,1,2,3); most=5
def make(w):
    R=w.R
    b=w.body([('root',None,(0,0,0),8),('core1',0,(0,8,0),8)]); w.model(b)
    w.moves(b,[('hitstart',False,[2]),('hitloop',True,[])])
    w.coll((16,'cent','____',(0,8,0),0,0,[(10,'body','st__',(0,0,0),1,0,[])]))
    w.parm([('fp00',float(R.choice([1,2,4]))),('fp31',0.0),('fp01',10.0),('fp33',20.0),('fp34',16.0),('fp19',60.0),('fp22',float(R.choice([60,100]))),('fp24',float(R.choice([10,30])))],[('fp01',float(R.choice([60,250]))),('fp02',50.0),('ip01',R.choice([1,2,5])),('ip02',R.choice([10,50]))])
