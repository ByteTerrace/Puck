# dice.py <port's word> <original's word>: how many rolls one of the two is ahead
import sys
p,o=(int(x,16) for x in sys.argv[1:3])
def ahead(a,b):
    for i in range(1,100000):
        a=(a*0x41C64E6D+0x3039)&0xffffffff
        if a==b: return i
print('the original rolls',ahead(p,o),'more; the port rolls',ahead(o,p),'more')
