# The Wogpole, on dry ground.
import importlib.util,os
s=importlib.util.spec_from_file_location('leaf',os.path.join(os.path.dirname(__file__),'Sokkuri.py')); leaf=importlib.util.module_from_spec(s); s.loader.exec_module(leaf)
remains={'Tadpole':dict(size=8,min=1,max=2)}
most=5
def make(w):
    R=w.R; b=w.body(leaf.JOINTS); w.model(b); w.moves(b,[('dead',False,[2]),('wait1',True,[]),('move1',True,[]),('waitact1',False,[(2,.3),(3,.7)]),('piti1',True,[2,3,4],24),('type5',True,[])])
    w.coll((12,'cent','____',(0,5,0),0,0,[(8,'body','st__',(0,1,0),1,0,[])])); w.parm(leaf.numbers(R),[('fp01',float(R.choice([20,50])))])
