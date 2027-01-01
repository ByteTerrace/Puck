# The male Sheargrub: a body like that of the female, by whose files it moves.
import importlib.util,os
s=importlib.util.spec_from_file_location('ujia',os.path.join(os.path.dirname(__file__),'UjiA.py')); bug=importlib.util.module_from_spec(s); s.loader.exec_module(bug)
remains={'UjiB':dict(size=8,min=1,max=2)}
most=6
drops=(0,)
def make(w):
    b=w.body(bug.JOINTS); w.model(b); l=dict(bug.moving(w)); w.parms['ujib/enemyAnimMgr.txt']=w.motions([(n+'.bca',l[n+'.bca']) for n in 'dead dead_p type1 type2 move1 attack1 attack2 type3 type5'.split()])
    w.coll(bug.COLL); w.parm(bug.numbers(w.R),[('fp01',300.0),('fp02',50.0)])
