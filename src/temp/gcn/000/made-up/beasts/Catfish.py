# The Water Dumple, on dry ground.
import importlib.util,os
s=importlib.util.spec_from_file_location('chappy',os.path.join(os.path.dirname(__file__),'Chappy.py')); big=importlib.util.module_from_spec(s); s.loader.exec_module(big)
remains={'Catfish':dict(size=18,min=5,max=10)}
most=3
def make(w):
    R=w.R; b=w.body(big.JOINTS); w.model(b); w.moves(b,[('attack',False,[(2,.4),(3,.7)]),('dead',False,[2]),('flick',False,[(2,.3),(3,.7)]),('move1',True,[]),('type1',False,[]),('type5',True,[]),('wait1',True,[]),('waitact1',True,[]),('waitact2',False,[2,3])]); w.coll(big.COLL)
    w.parm([*{**dict(big.numbers(R)),'fp00':float(R.choice([150,400]))}.items()],[('fp02',float(R.choice([100,300]))),('fp03',float(R.choice([40,90])))])
