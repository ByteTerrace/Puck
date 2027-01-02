# The Honeywisp, which carries an egg.
remains={}
most=2
drops=(0,)
holds=0
def make(w):
    R=w.R; b=w.body([('root',None,(0,0,0),3),('body_jnt2',0,(0,4,0),9),('water',1,(0,-9,0),4)]); w.model(b); w.moves(b,[('wait1',True,[]),('damage',False,[(2,.4)],40),('run1',True,[]),('appear1',False,[],30),('hide1',False,[],25)])
    w.coll((16,'cent','____',(0,0,0),0,0,[]))
    w.parm([('fp00',100.0),('fp31',0.0),('fp01',float(R.choice([12,20]))),('fp33',20.0),('fp34',20.0),('fp06',float(R.choice([40,80]))),('fp20',float(R.choice([60,120]))),('fp21',float(R.choice([60,180]))),('fp12',float(R.choice([200,400]))),('fp13',180.0)],[('fp01',float(R.choice([30,45]))),('fp02',float(R.choice([2.5,5]))),('fp03',float(R.choice([5,15]))),('fp04',100.0),('fp05',float(R.choice([.5,1])))])
