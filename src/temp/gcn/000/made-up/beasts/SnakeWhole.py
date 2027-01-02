# The Pileated Snagret: the same with a foot to hop on.
import importlib.util,os
s=importlib.util.spec_from_file_location('snake_crow',os.path.join(os.path.dirname(os.path.abspath(__file__)),'SnakeCrow.py')); C=importlib.util.module_from_spec(s); s.loader.exec_module(C)
remains={}
holds=.7
most=1
def make(w): C.shape(w,True)
