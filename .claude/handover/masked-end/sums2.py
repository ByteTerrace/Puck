# the loops of run_sum of landing 136 by hand, and others beside them: cycles for 2048 numbers of u64 by the place of the data
import subprocess,statistics as st
N='/home/deck/Source/Puck/.worktrees/l136/out/bench/'
def z(r): return 'zmm%d'%r
L={
'zmm load, add (ISA 2 today)':('vmovdqu64 zmm1, [rdi+rcx*8]; vpaddq zmm0, zmm0, zmm1; add rcx, 8',8),
'zmm add from memory':('vpaddq zmm0, zmm0, [rdi+rcx*8]; add rcx, 8',8),
'zmm two sums':('vpaddq zmm0, zmm0, [rdi+rcx*8]; vpaddq zmm2, zmm2, [rdi+rcx*8+64]; add rcx, 16',16),
'zmm four sums':('vpaddq zmm0, zmm0, [rdi+rcx*8]; vpaddq zmm2, zmm2, [rdi+rcx*8+64]; vpaddq zmm3, zmm3, [rdi+rcx*8+128]; vpaddq zmm4, zmm4, [rdi+rcx*8+192]; add rcx, 32',32),
'ymm load, add (plain today)':('vmovupd ymm1, [rdi+rcx*8]; vpaddq ymm0, ymm0, ymm1; add rcx, 4',4),
'ymm two sums':('vpaddq ymm0, ymm0, [rdi+rcx*8]; vpaddq ymm2, ymm2, [rdi+rcx*8+32]; add rcx, 8',8),
'ymm four sums':('vpaddq ymm0, ymm0, [rdi+rcx*8]; vpaddq ymm2, ymm2, [rdi+rcx*8+32]; vpaddq ymm3, ymm3, [rdi+rcx*8+64]; vpaddq ymm4, ymm4, [rdi+rcx*8+96]; add rcx, 16',16),
}
C='''#include <cstdint>
#include <cstdlib>
extern "C" void f(const char*); alignas(4096) static uint64_t room[2112];
int main(int c,char** v){ for (int i=0;i<2112;i++) room[i]=i; const char* p=(const char*)room+atoi(v[1]); for (int k=0;k<400000;k++) f(p); }'''
open(N+'s2.cpp','w').write(C)
for k,(b,w) in L.items():
    open(N+'s2.s','w').write('.intel_syntax noprefix\n.text\n.globl f\n.type f,@function\n.p2align 6\nf:\nvpxor xmm0,xmm0,xmm0\nvpxor xmm2,xmm2,xmm2\nvpxor xmm3,xmm3,xmm3\nvpxor xmm4,xmm4,xmm4\nxor ecx,ecx\n.p2align 6\n2:\n'+b.replace('; ','\n')+'\ncmp rcx, 2048\njb 2b\nvzeroupper\nret\n.section .note.GNU-stack,"",@progbits\n')
    subprocess.run(['clang++','-O2',N+'s2.cpp',N+'s2.s','-o',N+'s2'],check=True); o=['%-28s'%k]
    for off in (0,8,16,32,48):
        y=[];m=[]
        for _ in range(3):
            q=subprocess.run(['perf','stat','-x,','-e','cycles:u,ls_misal_loads.ma64:u','taskset','-c','4',N+'s2',str(off)],capture_output=True,text=True,check=True).stderr.split('\n'); y.append(float(q[0].split(',')[0])/400000); m.append(float(q[1].split(',')[0])/400000)
        o.append('+%d: %.0f (%.0f..%.0f) split %.0f'%(off,st.median(y),min(y),max(y),st.median(m)))
    print(' | '.join(o))
