# The Bulborb on fire: a body of its own, built like the large ones, and two lists for its glow with nothing in them.
import importlib.util,os,struct
s=importlib.util.spec_from_file_location('chappy',os.path.join(os.path.dirname(__file__),'Chappy.py')); big=importlib.util.module_from_spec(s); s.loader.exec_module(big)
remains={'FireChappy':dict(size=24,min=6,max=12)}
most=2
def glow(kind,block,size,frames=120):
    b=block+struct.pack('>IBBH',size,2,0,frames)+bytes(size-12)
    return b'J3D1'+kind+struct.pack('>II',32+size,1)+b'SVR1'+b'\xff'*12+b
def make(w):
    b=w.body(big.JOINTS); w.model(b); w.moves(b,big.SPEC); w.coll(big.COLL); w.parm(big.numbers(w.R),big.own(w.R))
    w.files['enemy/data/FireChappy/yakichappy.btk']=glow(b'btk1',b'TTK1',96); w.files['enemy/data/FireChappy/yakichappy.brk']=glow(b'brk1',b'TRK1',96)
