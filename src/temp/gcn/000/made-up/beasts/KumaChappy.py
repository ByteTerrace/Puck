# The bear that walks around: it moves as the large ones do, by a list of its own.
import importlib.util,os
s=importlib.util.spec_from_file_location('chappy',os.path.join(os.path.dirname(__file__),'Chappy.py')); big=importlib.util.module_from_spec(s); s.loader.exec_module(big)
remains={'KumaChappy':dict(size=24,min=6,max=12)}
most=2
LIST='attack dead flick move1 type5 wait2 waitact1 waitact2 type2'.split()
def make(w):
    R=w.R; b=w.body(big.JOINTS); w.model(b); l=dict(big.moving(w)); w.parms['kumachappy/enemyAnimMgr.txt']=w.motions([(n+'.bca',l[n+'.bca']) for n in LIST]); w.coll(big.COLL)
    w.parm([*{**dict(big.numbers(R)),'fp12':float(R.choice([120,250])),'fp10':30.0,'fp29':float(R.choice([1,5]))}.items()],[('fp01',float(R.choice([100,300]))),('fp11',float(R.choice([2,5,500]))),('fp12',float(R.choice([1,3])))])
