# The Sheargrub that gets wings once it is hurt.
import importlib.util,os
s=importlib.util.spec_from_file_location('ujia',os.path.join(os.path.dirname(__file__),'UjiA.py')); bug=importlib.util.module_from_spec(s); s.loader.exec_module(bug)
remains={'Tobi':dict(size=8,min=1,max=2)}
most=5
drops=(0,)
def make(w):
    R=w.R; b=w.body(bug.JOINTS); w.model(b); w.moves(b,[('dead',False,[]),('dead_p',False,[]),('type1',False,[]),('type2',False,[]),('move1',True,[]),('move2',True,[]),('attack1',False,[(2,.5)]),('attack2',False,[(2,.2),(3,.8),(4,.5)]),('type3',False,[(2,.5)]),('type5',True,[])])
    w.coll(bug.COLL); w.parm(bug.numbers(R,(60,150)),[('fp01',float(R.choice([.5,.9]))),('fp02',.95),('fp03',float(R.choice([30,50]))),('fp11',300.0),('fp12',75.0)])
