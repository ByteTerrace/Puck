# The white Wollywog: built like the other, with files of its own.
import importlib.util,os
s=importlib.util.spec_from_file_location('frog',os.path.join(os.path.dirname(__file__),'Frog.py')); frog=importlib.util.module_from_spec(s); s.loader.exec_module(frog)
remains={'MaroFrog':dict(size=18,min=5,max=10)}
most=3
def make(w): frog.make(w,(.8,1.2))
