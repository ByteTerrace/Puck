# A flint beetle that goes by the files of Kogane, with parameters of its own.
import importlib.util,os
s=importlib.util.spec_from_file_location('kogane',os.path.join(os.path.dirname(__file__),'Kogane.py')); bug=importlib.util.module_from_spec(s); s.loader.exec_module(bug)
remains={}
most=2
drops=(0,)
holds=.6
def make(w): w.parm(bug.numbers(w.R),bug.own(w.R)); w.files['enemy/data/Fart/babakogane_s3tc.bti']=w.bti(w.TX[2])
