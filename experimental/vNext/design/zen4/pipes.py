# pipes.py: which vector instructions share the pipes of the Steam Machine (Zen 4): cycles for a group of two of each, nothing waiting.
# Runs in the folder of the clock, as probe.py does (README.md). Two pairs that share nothing take 1 cycle, on one pair of pipes 2, on three pipes 1.33.
from clock import *
c=Clock(); base='mov rax,[rdi]\n'
vec='vmovq xmm0,rax\nvpxor xmm1,xmm1,xmm1\nvpcmpeqd ymm2,ymm2,ymm2\nvxorps xmm7,xmm7,xmm7\n'; out='vmovq rax,xmm0\nvzeroupper\n'
def flood(name,body,n=16):
    o,f=[Subject.text(name,base+vec+f'.rept {k}\n{body}.endr\n{out}ret') for k in (n,3*n)]
    r=compare(c,o,f,mode='flood',rounds=20)
    return r["middle"]/n/2
def two(j,a,b): return ''.join((f'{j} ymm{k},ymm1,ymm2'+(',1' if j=='vshufps' else '') if not j.startswith('vpsrl') and j!='vpermq' else f'{j} ymm{k},ymm2,3')+'\n' for k in (a,b))
print(f'{"cycles for 2 of each beside":30}'+''.join(f'{b:>12}' for b in ('itself','vmulpd','vaddpd','vpunpckldq')))
for j in ('vpcmpeqq','vpcmpgtq','vpmuludq','vpmulld','vpmullw','vpsadbw','vpunpckldq','vpunpcklqdq','vshufps','vpshufb','vpsrlq','vpsrld','vpaddq','vpcmpgtd','vpermq'):
    print(f'{j:30}'+''.join(f'{flood(j+b,two(j,3,4)+two(b,5,6)):12.3f}' for b in (j,'vmulpd','vaddpd','vpunpckldq')),flush=True)
