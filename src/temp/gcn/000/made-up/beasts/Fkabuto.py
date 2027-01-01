# This one goes by the files of the green one.
import importlib.util,os
remains={'Fkabuto':dict(size=12,min=2,max=5)}
most=2
def make(w):
    s=importlib.util.spec_from_file_location('beast_kabuto',os.path.join(os.path.dirname(os.path.abspath(__file__)),'Kabuto.py')); m=importlib.util.module_from_spec(s); s.loader.exec_module(m)
    m.make(w,'enemy/data/Kabuto/babykabuto_green_s3tc.bti')
