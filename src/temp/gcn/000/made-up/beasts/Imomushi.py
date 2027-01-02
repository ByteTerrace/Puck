# The one that eats berries: without any it stays in the ground.
import importlib.util,os
s=importlib.util.spec_from_file_location('leaf',os.path.join(os.path.dirname(__file__),'Sokkuri.py')); leaf=importlib.util.module_from_spec(s); s.loader.exec_module(leaf)
remains={'Imomushi':dict(size=8,min=1,max=2)}
most=3
drops=(0,)
def make(w):
    b=w.body([*leaf.JOINTS,('koshi1jnt',1,(0,1,0),3),('headjnt',1,(0,1,4),3),('imomushi',0,(0,1,0),3)]); w.model(b); w.moves(b,[('dead',False,[]),('set',False,[]),('dive',False,[]),('move1',True,[]),('move2',True,[]),('fall1',True,[]),('fall2',True,[]),('eat',True,[2]),('type5',True,[])])
    w.coll((12,'cent','____',(0,5,0),0,0,[(8,'body','st__',(0,1,0),1,0,[])])); w.parm(leaf.numbers(w.R))
mixes=False  # The judge asks the berry plants of the ground levels for it, and a cave has none.
