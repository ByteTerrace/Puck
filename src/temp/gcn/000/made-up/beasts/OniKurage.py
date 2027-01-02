# The large Jellyfloat.
import importlib.util,os
s=importlib.util.spec_from_file_location('kurage',os.path.join(os.path.dirname(os.path.abspath(__file__)),'Kurage.py')); m=importlib.util.module_from_spec(s); s.loader.exec_module(m)
most=2
def make(w): m.make(w,True)
