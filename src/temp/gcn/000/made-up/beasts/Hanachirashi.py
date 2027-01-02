# The one that blows their flowers off.
import importlib.util,os
s=importlib.util.spec_from_file_location('mar',os.path.join(os.path.dirname(os.path.abspath(__file__)),'Mar.py')); mar=importlib.util.module_from_spec(s); s.loader.exec_module(mar)
most=2
def make(w): mar.make(w,True)
