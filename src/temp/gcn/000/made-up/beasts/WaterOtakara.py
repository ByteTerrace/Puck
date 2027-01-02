# This dweevil goes by the files of the one with fire.
import importlib.util,os
remains={'WaterOtakara':dict(size=10,min=1,max=3)}
def make(w):
    s=importlib.util.spec_from_file_location('beast_dweevil',os.path.join(os.path.dirname(os.path.abspath(__file__)),'FireOtakara.py')); m=importlib.util.module_from_spec(s); s.loader.exec_module(m)
    m.make(w,'enemy/data/WaterOtakara/otakara_blue_s3tc.bti')
