import importlib.util,os
s=importlib.util.spec_from_file_location('houdai',os.path.join(os.path.dirname(__file__),'Houdai.py')); big=importlib.util.module_from_spec(s); s.loader.exec_module(big)
most=1
def make(w): big.make(w,'BigFoot',('enemy/data/BigFoot/ooashi_model',),[('fp01',float(w.R.choice([2,3]))),('fp06',float(w.R.choice([40,120]))),('fp11',float(w.R.choice([3,5]))),('fp20',float(w.R.choice([3,10])))])
