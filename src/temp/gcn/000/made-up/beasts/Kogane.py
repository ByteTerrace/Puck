# The flint beetles: the three go by these files, with parameters of their own.
remains={}
most=3
drops=(0,)
holds=.6
def numbers(R): return [('fp00',200.0),('fp31',0.0),('fp01',5.0),('fp33',12.0),('fp34',12.0),('fp06',float(R.choice([90,160]))),('fp08',.2),('fp28',15.0),('fp12',float(R.choice([80,200]))),('fp20',20.0),('fp22',float(R.choice([25,50]))),('fp24',4.0)]
def own(R): return [('fp01',float(R.choice([5,15]))),('fp02',float(R.choice([20,30]))),('fp10',.5),('fp11',float(R.choice([1,2]))),('fp20',.3),('fp21',1.0),('fp30',float(R.choice([30,45,80]))),('fp40',float(R.choice([.8,1.2])))]
def make(w):
    b=w.body([('root',None,(0,0,0),2),('body',0,(0,6,0),7),('asiL',0,(5,2,0),2),('asiR',0,(-5,2,0),2)]); w.LOOKS['karada']=w.LOOKS['cap']; w.dome(b.m,'karada',1,6,6,1,n=6,k=2); w.model(b); w.moves(b,[('move1',True,[]),('wait1',True,[]),('damage',False,[(2,.2),(3,.5),(4,.8)])])
    w.coll((10,'cent','____',(0,6,0),0,0,[])); w.parm(numbers(w.R),own(w.R)); w.files['enemy/data/Kogane/kogane_s3tc.bti']=w.bti(w.TX[2])
