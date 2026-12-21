# Proposal 1 of ../divisors.md on this core: the probes of ends/divisible.puck from the tip (best/dv-div-tip.*) against steam-divisible
# (best/dv-steam-one.*). Half the cases divide, so neither way is told by a guess.
import os,random
os.environ.setdefault('FORMS','dv-div-tip dv-steam-one')
import alloc,cases
from clock import Clock,words
R=random.randrange
def by(d,b=62): return lambda:[R(-(1<<b),1<<b)//d*d+(0 if R(2) else R(1,d)) for _ in range(8)]
M=dict(even=by(2),by3=by(3,31),by7u=by(7,63),by72=by(72),by6s=by(6,30),by65535=by(65535,30),
       ndiv=by(10),ndivv=lambda:[v for _ in range(4) for v in (R(-(1<<40),1<<40),R(1,1000))],ndiv32=by(10,30))
cases.maker=lambda n:words(lambda:[v&(1<<64)-1 for v in M[n]()])
c=Clock()
for n in M: print(alloc.run(c,'t_'+n),flush=True)
