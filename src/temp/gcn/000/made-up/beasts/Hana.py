# The Creeping Chrysanthemum: a large Bulborb that sleeps in the ground.
import importlib.util,os
s=importlib.util.spec_from_file_location('chappy',os.path.join(os.path.dirname(__file__),'Chappy.py')); big=importlib.util.module_from_spec(s); s.loader.exec_module(big)
remains={'Hana':dict(size=24,min=6,max=12)}
most=2
def make(w):
    b=w.body([('kuti2' if n=='kamu5' else n,u,at,r) for n,u,at,r in big.JOINTS]); w.model(b); w.moves(b,big.SPEC); w.coll(big.COLL); n=[(k,v) for k,v in big.numbers(w.R) if k!='fp11']; w.parm(n+[('fp11',float(w.R.choice([40,70])))],big.own(w.R))
