# lanes.py: eight 256-bit products at once with AVX-512 IFMA (Zen 4), against mulx one at a time (wide.py). Runs on the Deck's clock
# (deck-clock, design/clock) beside wide.py.  python3 lanes.py [check | plant]   (pin it: taskset -c N)
# Each number is five 52-bit limbs, one zmm a limb, a lane a number. A pass: 15 vpmadd52luq and 10 vpmadd52huq for the low 260 bits of
# a x b, then four carries (shift, and, add). "chain" feeds each pass's top limb into a's lowest, so a pass waits for the whole of the last
# (one group's latency); "flood" does not.
import sys,random,ctypes
from clock import *
MASK=(1<<52)-1
def body(feed):
    t='vpxorq zmm10,zmm10,zmm10\nvpxorq zmm11,zmm11,zmm11\nvpxorq zmm12,zmm12,zmm12\nvpxorq zmm13,zmm13,zmm13\nvpxorq zmm14,zmm14,zmm14\n'
    for i in range(5):
        for j in range(5):
            if i+j<=4: t+=f'vpmadd52luq zmm{10+i+j},zmm{i},zmm{5+j}\n'
            if i+j+1<=4: t+=f'vpmadd52huq zmm{10+i+j+1},zmm{i},zmm{5+j}\n'
    for k in range(4): t+=f'vpsrlq zmm16,zmm{10+k},52\nvpandq zmm{10+k},zmm{10+k},zmm15\nvpaddq zmm{11+k},zmm{11+k},zmm16\n'
    t+='vpandq zmm14,zmm14,zmm15\n'
    if feed: t+='vpandq zmm0,zmm14,zmm15\n'          # the top limb, the last to settle, so a pass waits for the whole product
    return t
PRE=''.join(f'vmovdqu64 zmm{i},[rdi+{64*i}]\n' for i in range(10))+f'movabs rax,{MASK}\nvpbroadcastq zmm15,rax\n'
def check(text):
    code=Code(4); b,_=assemble('.intel_syntax noprefix\n'+PRE+text+''.join(f'vmovdqu64 [rdi+{640+64*k}],zmm{10+k}\n' for k in range(5))+'vzeroupper\nret\n')
    f=ctypes.CFUNCTYPE(None,ctypes.c_void_p)(code.put(0,b)); rng=random.Random(7); bad=0
    for t in range(500):
        a=[rng.getrandbits(256) if t%5 else (1<<260)-1 for _ in range(8)]; bb=[rng.getrandbits(256) if t%7 else (1<<260)-1 for _ in range(8)]
        words=[(x>>(52*i))&MASK for i in range(5) for x in a]+[(x>>(52*i))&MASK for i in range(5) for x in bb]
        buf=(ctypes.c_uint64*(80+40))(*(words+[0]*40)); f(ctypes.addressof(buf))
        for l in range(8):
            got=sum(buf[80+8*k+l]<<(52*k) for k in range(5)); bad+=got!=(a[l]*bb[l])%(1<<260)
    return bad
def time(c,mode,n=8):
    text=body(mode=='chain')
    o,f=[Subject.text(f'ifma mul256 x8 {mode}',PRE+f'.rept {r}\n{text}.endr\nvmovq rax,xmm10\nvzeroupper\nret') for r in (n,3*n)]
    r=compare(c,o,f,mode='flood' if mode=='flood' else 'chain',rounds=20); per=lambda v:v/(2*n)
    print(f'IFMA, eight 256-bit products a pass, {mode:5}   a pass {per(r["middle"]):6.2f} ({per(r["low"]):.2f} to {per(r["high"]):.2f})   each product {per(r["middle"])/8:5.2f}   quiet 20 of {r["books"]["rounds"]}',flush=True)
if __name__=='__main__':
    if 'avx512ifma' not in open('/proc/cpuinfo').read(): print('no avx512ifma here'); sys.exit()
    if sys.argv[1:]==['check']: print('ifma mul256', 'right' if check(body(False))==0 else 'WRONG'); sys.exit()
    if sys.argv[1:]==['plant']: print('plant: one huq dropped,', check(body(False).replace('vpmadd52huq zmm12,zmm0,zmm6\n','',1)),'of 4000 wrong'); sys.exit()
    c=Clock()
    for mode in ('flood','chain'): time(c,mode)
