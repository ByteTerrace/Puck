# trail.py <play.txt> <from tick> <to tick> "load 2" [words first-last] ...: what the original says of some things, as numbers, tick by tick
import sys,struct
def f(h):
    x=struct.unpack('>f',bytes.fromhex(h))[0]; n=int(h,16)
    return str(n if n<2**31 else n-2**32) if n<70000 or n>0xffff0000 else f'{x:.3f}'
p,a,b=sys.argv[1],int(sys.argv[2]),int(sys.argv[3]); want={}; k=None
for s in sys.argv[4:]:
    if s[0].isdigit() and k: want[k]=tuple(map(int,s.split('-')))
    else: k=s; want[k]=(1,14)
t=-1
for l in open(p,'rb'):
    w=l.decode('latin1').replace('\0','').split()
    if len(w)<2: continue
    if w[0]=='tick': t=int(w[1])
    if t>b: break
    n=' '.join(w[:2])
    if t>=a and n in want: i,j=want[n]; print(t,n,*[f(x) for x in w[1+i:2+j]])
