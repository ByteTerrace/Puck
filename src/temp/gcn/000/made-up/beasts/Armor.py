# The one with the armor: only the ball dmg1 can be hurt, and Pikmin can hang on it.
import importlib.util,os
s=importlib.util.spec_from_file_location('ujia',os.path.join(os.path.dirname(__file__),'UjiA.py')); bug=importlib.util.module_from_spec(s); s.loader.exec_module(bug)
remains={'Armor':dict(size=14,min=3,max=6)}
most=3
drops=(0,)
def make(w):
    R=w.R; b=w.body(bug.JOINTS); w.model(b); w.moves(b,[('dead',False,[2]),('type1',False,[2]),('type2',False,[2]),('move1',True,[]),('attack1',False,[(2,.5)]),('attack2',True,[(2,.2),(3,.5)],32),('type3',False,[(2,.5)]),('flick',False,[(2,.5)]),('wait2',False,[]),('type5',True,[])])
    w.coll((20,'cent','____',(0,5,0),0,0,[(13,'body','st__',(0,3,2),1,0,[]),(13,'dmg1','st__',(0,3,-9),1,0,[])])); w.parm(bug.numbers(R,(80,300))+[('fp17',float(R.choice([30,80]))),('fp18',1.0),('fp16',.5),('fp19',50.0)],[('fp01',300.0),('fp11',float(R.choice([0,.5]))),('fp12',100.0)])
