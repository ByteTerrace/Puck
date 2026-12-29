# a fill over full lanes whose end is a masked store or load, by hand: cycles a call by what lies behind the end, thread 4
import subprocess,statistics as st,json
N='/home/deck/Source/Puck/.worktrees/l136/out/bench/'
def prog(kind,jump):
    turn={'fill':'  vmovdqu64 zmmword ptr [rdi+rcx*8], zmm1\n','copy':'  vmovdqu64 zmm2, zmmword ptr [rdx+rcx*8]\n  vmovdqu64 zmmword ptr [rdi+rcx*8], zmm2\n','sum':'  vpaddq zmm1, zmm1, zmmword ptr [rdi+rcx*8]\n'}[kind]
    end={'fill':'  vmovdqu64 zmmword ptr [rdi+rcx*8]{k1}, zmm1\n','copy':'  vmovdqu64 zmm2{k1}{z}, zmmword ptr [rdx+rcx*8]\n  vmovdqu64 zmmword ptr [rdi+rcx*8]{k1}, zmm2\n','sum':'  vmovdqu64 zmm2{k1}{z}, zmmword ptr [rdi+rcx*8]\n  vpaddq zmm1, zmm1, zmm2\n'}[kind]
    return '''.intel_syntax noprefix
.text
.globl f
.type f,@function
.p2align 6
f:
  vpxor xmm1, xmm1, xmm1
  xor ecx, ecx
  mov r8, rsi
  and r8, -8
  .p2align 6
2:
%s  add rcx, 8
  cmp rcx, r8
  jb 2b
%s  mov rax, rsi
  sub rax, rcx
  mov r9, -1
  bzhi r9, r9, rax
  kmovq k1, r9
%s3:
  vmovq rax, xmm1
  vzeroupper
  ret
.section .note.GNU-stack,"",@progbits
'''%(turn,'  cmp rcx, rsi\n  je 3f\n' if jump else '',end)
C='''#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <sys/mman.h>
extern "C" uint64_t f(char*, uint64_t, char*);
// store <0 inside touched pages, 1 in front of an untouched page, 2 of one that is not mapped, 3 of one that may only be read, 4 inside, 8 bytes in front of a line of a touched page's end> <numbers>
int main(int c,char** v){ int where=atoi(v[1]); long n=atoi(v[2]); long b=n*8; const long P=4096;
 char* m=(char*)mmap(0,64*P,PROT_READ|PROT_WRITE,MAP_PRIVATE|MAP_ANONYMOUS,-1,0); madvise(m,64*P,MADV_NOHUGEPAGE); char* s=(char*)mmap(0,64*P,PROT_READ|PROT_WRITE,MAP_PRIVATE|MAP_ANONYMOUS,-1,0); madvise(s,64*P,MADV_NOHUGEPAGE); for (long i=0;i<64*P;i++) s[i]=i;
 char* e=m+32*P; char* p= where==0 ? m+P : e-((b+63)/64*64); if (where==4) p=e-b; for (char* q=p;q<p+b;q++) *q=1; if (where==0||where==4) for (long i=0;i<64*P;i++) m[i]=1; if (where==2) munmap(e,P); if (where==3) { *e=1; mprotect(e,P,PROT_READ); }
 uint64_t t=0; for (int k=0;k<200000;k++) t+=f(p,n,s+P); printf("%llu",(unsigned long long)t); }'''
open(N+'st.cpp','w').write(C); R={}
W=((0,'inside touched pages'),(1,'in front of an untouched page'),(2,'in front of a page not mapped'),(3,'in front of a page only to read'))
for kind in ('sum','fill','copy'):
    for jump in (0,1):
        open(N+'st.s','w').write(prog(kind,jump)); subprocess.run(['clang++','-O2',N+'st.cpp',N+'st.s','-o',N+'st'],check=True)
        for n in (2048,2044,2045,64):
            o=['%-4s %-10s %5d'%(kind,'with jump' if jump else 'as today',n)]
            for w,_ in W:
                y=[]
                for _ in range(5):
                    q=subprocess.run(['perf','stat','-x,','-e','cycles:u,cycles:k','taskset','-c','4',N+'st',str(w),str(n)],capture_output=True,text=True)
                    if q.returncode: y=None; break
                    y.append(float(q.stderr.split(',')[0])/200000)
                R['%s %d %d %d'%(kind,jump,n,w)]=y; o.append('fails' if y is None else '%.0f (%.0f..%.0f)'%(st.median(y),min(y),max(y)))
            print(' | '.join(o),flush=True)
print('columns:',' | '.join(x for _,x in W)); json.dump(R,open(N+'store.json','w'))
