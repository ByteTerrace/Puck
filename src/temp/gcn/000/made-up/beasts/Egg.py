# An egg. What is in it is drawn for each copy; the mites that may be come by the file of their own.
most=3
def make(w):
    R=w.R
    b=w.body([('root',None,(0,0,0),8),('kara',0,(0,8,0),8)]); w.model(b)
    w.moves(b,[('damage1',False,[])])
    w.coll((18,'cent','____',(0,8,0),0,0,[(12,'body','st__',(0,8,0),1,0,[])]))
    l=R.choice([(.3,.3,.2,.1,.1),(.2,.2,.4,.1,.1),(.4,.3,.0,.15,.15),(.1,.4,.3,.1,.1)])
    w.parm([('fp00',float(R.choice([20,80,150]))),('fp31',0.0),('fp01',10.0),('fp33',20.0),('fp34',20.0),('fp19',60.0),('fp09',float(R.choice([60,120])))],[(f'fp0{i+1}',v) for i,v in enumerate(l)])
