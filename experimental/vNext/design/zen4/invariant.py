# invariant.py: a loop of N divisions by a divisor fixed for the loop (below 2^16, so quotients are long), three ways. Runs on the Deck's
# clock beside wide.py.  python3 invariant.py [check]   (pin it: taskset -c N)
#  P: div in the loop (today).  C: the reciprocal made at the loop's entry (libdivide's branch-free generator: lzcnt, one 128/64 div),
#  then a multiply in the loop (design/divisors.md, proposal 2C).  A: the reciprocal made before, loaded at entry (2A, a Divisor value).
# Cycles of one call of N elements; flood: nothing waits; chain: the next call waits for the sum.
import sys,ctypes,random
from clock import *
D='mov rcx,[rdi+1024]\nand ecx,65535\nor ecx,2\n'
BODY='mov rax,[rdi+rsi*8]\nmulx r9,r10,rax\nmov r10,rax\nsub r10,r9\nshr r10,1\nadd r10,r9\nshrx r10,r10,rcx\nadd r11,r10\n'
def loop(n,body): return f'xor esi,esi\nxor r11d,r11d\n1:\n{body}inc rsi\ncmp rsi,{n}\njb 1b\nmov rax,r11\n'
GEN=(D+'lzcnt r9,rcx\nmov r10d,63\nsub r10,r9\n'                      # l = floor(log2 d)
     'mov rax,rcx\nlea r9,[rcx-1]\ntest rax,r9\njnz 2f\n'                 # a power of two: magic 0, more l - 1
     'xor edx,edx\nlea rcx,[r10-1]\njmp 3f\n'
     '2:\nmov edx,1\nshlx rdx,rdx,r10\nxor eax,eax\ndiv rcx\n'           # 2^(64+l) / d: rax quotient, rdx rest
     'add rax,rax\nadd rdx,rdx\ncmp rdx,rcx\nsetae r9b\nmovzx r9d,r9b\nadd rax,r9\ninc rax\n'
     'mov rdx,rax\nmov rcx,r10\n3:\n')
P=lambda n: D+loop(n,'mov rax,[rdi+rsi*8]\nxor edx,edx\ndiv rcx\nadd r11,rax\n')
C=lambda n: GEN+loop(n,BODY)
A=lambda n: 'mov rdx,[rdi+1024]\nmov rcx,[rdi+1032]\nand ecx,63\n'+loop(n,BODY)
def check():
    code=Code(4); rng=random.Random(9); bad=0
    for name,make in (('P',P),('C',C)):
        b,_=assemble('.intel_syntax noprefix\npush rsi\n'+make(16)+'pop rsi\nret\n'); f=ctypes.CFUNCTYPE(ctypes.c_uint64,ctypes.c_void_p)(code.put(0,b))
        for t in range(3000):
            xs=[rng.getrandbits(64) for _ in range(16)]; d=rng.randrange(0,1<<16)
            buf=(ctypes.c_uint64*200)(*(xs+[0]*112+[d,0]+[0]*70)); got=f(ctypes.addressof(buf))
            dd=(d&65535)|2; bad+=got!=sum(x//dd for x in xs)%(1<<64)
        print(name,'right' if bad==0 else f'WRONG {bad}',flush=True)
def time(c,name,make,n,mode,k=4):
    o,f=[Subject.text(f'{name}{n}','push rsi\n'+''.join(make(n) for _ in range(r))+'pop rsi\nret') for r in (k,3*k)]
    r=compare(c,o,f,mode=mode,rounds=20); return r["middle"]/(2*k)
if __name__=='__main__':
    if sys.argv[1:]==['check']: check(); sys.exit()
    c=Clock()
    print(f'{"N":>4} {"mode":>6} {"P div":>8} {"C made":>8} {"A loaded":>9}',flush=True)
    for n in (1,2,4,8,16,64):
        for mode in ('flood','chain'):
            print(f'{n:>4} {mode:>6} '+' '.join(f'{time(c,k,m,n,mode):8.2f}' for k,m in (('P',P),('C',C),('A',A))),flush=True)
