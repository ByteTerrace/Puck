import importlib.util,os
s=importlib.util.spec_from_file_location('minihoudai',os.path.join(os.path.dirname(__file__),'MiniHoudai.py')); big=importlib.util.module_from_spec(s); s.loader.exec_module(big)
remains={'FminiHoudai':dict(size=18,min=3,max=8)}
most=2
def make(w): big.make(w)
