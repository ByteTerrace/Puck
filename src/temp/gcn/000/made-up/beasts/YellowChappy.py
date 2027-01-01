# It goes by the files of Chappy, with parameters of its own.
import importlib.util,os
s=importlib.util.spec_from_file_location('chappy',os.path.join(os.path.dirname(__file__),'Chappy.py')); big=importlib.util.module_from_spec(s); s.loader.exec_module(big)
remains={'YellowChappy':dict(size=24,min=6,max=12)}
most=2
def make(w):
    w.parm(big.numbers(w.R),big.own(w.R))
    for n in ('moyou_565.2','swallow_565.2'): w.files[f'enemy/data/YellowChappy/{n}.bti']=w.bti(w.TX[2])
