# the turn of Light.returns by 137 and with each of the two repairs, by hand, at 16 places of a line: cycles a turn on thread 4
import subprocess,statistics as st,json
N='/home/deck/Source/Puck/.worktrees/l136/out/bench/'
def body(a,b,off):
    out='''  jne 3f
  xor eax, eax
  jmp 9f
3:''' if not b else '  je 8f'
    end='''  cmp rcx, r8
  jb 2b''' if a else '''  cmp rcx, r8
  setb sil
  movzx esi, sil
  test esi, esi
  jne 2b'''
    return '''  .p2align 6
  .nops %d
f:
  mov r8, rsi
  xor ecx, ecx
  xor eax, eax
2:
  mov rsi, qword ptr [rdi + 8*rcx]
  cmp rdx, rsi
%s
  add rcx, 1
  xor rax, rsi
%s
9:
  ret
8:
  xor eax, eax
  ret
'''%(off,out,end) if off else body(a,b,64)
C='''#include <cstdint>
#include <cstdio>
extern "C" uint64_t f(const uint64_t*, uint64_t, uint64_t);
int main() { static uint64_t of[4096]; uint64_t x=1; for (auto& e: of) { x=x*6364136223846793005ull+1442695040888963407ull; e=x|1; }
  uint64_t t=0; for (int k=0;k<100000;k++) t+=f(of,4096,0); printf("%llu",(unsigned long long)t); }'''
open(N+'ap.cpp','w').write(C)
F={'as 137':(0,0),'(a) flags':(1,0),'(b) exit behind':(0,1),'both':(1,1)}; R={}; S=set()
for off in range(0,64,4):
    for k,(a,b) in F.items():
        open(N+'ap.s','w').write('.intel_syntax noprefix\n.text\n.globl f\n.type f,@function\n'+body(a,b,off)+'.section .note.GNU-stack,"",@progbits\n')
        subprocess.run(['clang++','-O2',N+'ap.cpp',N+'ap.s','-o',N+'ap-%s-%d'%(a*2+b,off)],check=True)
for t in range(3):
    for off in range(0,64,4):
        for k,(a,b) in F.items():
            q=subprocess.run(['perf','stat','-x,','-e','cycles:u,instructions:u','taskset','-c','4',N+'ap-%s-%d'%(a*2+b,off)],capture_output=True,text=True,check=True)
            S.add(q.stdout); c=float(q.stderr.split(',')[0]); R.setdefault(k,{}).setdefault(off,[]).append(c/4096/100000)
print('answers',len(S)); json.dump(R,open(N+'apart.json','w'))
b0=None
for k in F:
    m=[st.median(R[k][o]) for o in sorted(R[k])]; b0=b0 or st.median(m); w=max((max(y)-min(y))/st.median(y) for y in R[k].values())
    print('%-16s median of places %.3f (%.3f..%.3f) x%.3f  widest of 3 runs %.1f%%  '%(k,st.median(m),min(m),max(m),st.median(m)/b0,100*w),' '.join('%.2f'%x for x in m))
