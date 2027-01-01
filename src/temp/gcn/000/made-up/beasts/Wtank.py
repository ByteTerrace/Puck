# The blowhog with water: it goes by the files of the one with fire.
import importlib.util,os
remains={'Wtank':dict(size=15,min=3,max=6)}
def make(w):
    s=importlib.util.spec_from_file_location('beast_tank',os.path.join(os.path.dirname(os.path.abspath(__file__)),'Tank.py')); m=importlib.util.module_from_spec(s); s.loader.exec_module(m)
    m.make(w,'enemy/data/Wtank/mizu_butadokkuri_main_s3tc.bti')
