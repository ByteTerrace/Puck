# two loops of the branch loops-that-leave, by hand: the search of Texts.read_until and Light.whiles, as they are and with less; cycles a turn over sixteen places of a line, thread 4
import subprocess,statistics as st,json
N='/home/deck/Source/Puck/.worktrees/l136/out/bench/'
S={
'search as it is':'''1: movzx esi, byte ptr [rdi+rcx]
 cmp edx, esi
 sete r8b
 movzx r8d, r8b
 test r8d, r8d
 jne 9f
 add rcx, 1
 cmp rcx, r10
 setb sil
 movzx esi, sil
 or r11d, r8d
 test esi, esi
 jne 1b
9:''',
'search, no test':'''1: movzx esi, byte ptr [rdi+rcx]
 cmp edx, esi
 sete r8b
 movzx r8d, r8b
 je 9f
 add rcx, 1
 cmp rcx, r10
 setb sil
 movzx esi, sil
 or r11d, r8d
 test esi, esi
 jne 1b
9:''',
'search, no truth':'''1: movzx esi, byte ptr [rdi+rcx]
 cmp edx, esi
 je 9f
 add rcx, 1
 cmp rcx, r10
 jb 1b
9:''',
'while of 139':'''1: cmp rcx, r10
 jae 7f
 mov rsi, qword ptr [rdi+8*rcx]
 cmp rdx, rsi
 setne r9b
 movzx r9d, r9b
 test r9d, r9d
 je 6f
 cmp r8d, -1
 jne 5f
 ud2
5: xor rax, rsi
 add rcx, 1
 jmp 8f
6: xor ecx, ecx
 jmp 8f
7: xor ecx, ecx
 xor r9d, r9d
8: test r9d, r9d
 lea r8, [r8+1]
 jne 1b
9:''',
'while of branch':'''1: cmp rcx, r10
 jae 7f
 mov rsi, qword ptr [rdi+8*rcx]
 cmp rdx, rsi
 setne r9b
 movzx r9d, r9b
 test r9d, r9d
 je 6f
 cmp r8d, -1
 jne 5f
 ud2
5: xor rax, rsi
 add rcx, 1
 jmp 8f
6: xor ecx, ecx
8: test r9d, r9d
 lea r8, [r8+1]
 jne 1b
 ret
7: xor ecx, ecx
 xor r9d, r9d
 jmp 8b
9:''',
'while, truths known':'''1: cmp rcx, r10
 jae 9f
 mov rsi, qword ptr [rdi+8*rcx]
 cmp rdx, rsi
 je 9f
 cmp r8d, -1
 jne 5f
 ud2
5: xor rax, rsi
 add rcx, 1
 lea r8, [r8+1]
 jmp 1b
9:''',
'while a and (b or c), of 139':'''1: cmp rcx, r10
 jae 7f
 mov rsi, qword ptr [rdi+8*rcx]
 cmp rsi, rdx
 setb r9b
 movzx r9d, r9b
 cmp rsi, 10
 setae r11b
 movzx r11d, r11b
 or r9d, r11d
 je 6f
 cmp r8d, -1
 jne 5f
 ud2
5: xor rax, rsi
 add rcx, 1
 jmp 8f
6: xor ecx, ecx
 jmp 8f
7: xor ecx, ecx
 xor r9d, r9d
8: test r9d, r9d
 lea r8, [r8+1]
 jne 1b
9:''',
'while a and (b or c), of branch':'''1: cmp rcx, r10
 jae 7f
 mov rsi, qword ptr [rdi+8*rcx]
 cmp rsi, rdx
 setb r9b
 movzx r9d, r9b
 cmp rsi, 10
 setae r11b
 movzx r11d, r11b
 or r9d, r11d
 je 6f
 cmp r8d, -1
 jne 5f
 ud2
5: xor rax, rsi
 add rcx, 1
 jmp 8f
6: xor ecx, ecx
8: test r9d, r9d
 lea r8, [r8+1]
 jne 1b
 ret
7: xor ecx, ecx
 xor r9d, r9d
 jmp 8b
9:''',
'while a and (b or c), truths known':'''1: cmp rcx, r10
 jae 9f
 mov rsi, qword ptr [rdi+8*rcx]
 cmp rsi, rdx
 setb r9b
 movzx r9d, r9b
 cmp rsi, 10
 setae r11b
 movzx r11d, r11b
 or r9d, r11d
 je 9f
 cmp r8d, -1
 jne 5f
 ud2
5: xor rax, rsi
 add rcx, 1
 lea r8, [r8+1]
 jmp 1b
9:''',
'while a and b and c, of 139':'''1: cmp rcx, r10
 jae 7f
 mov rsi, qword ptr [rdi+8*rcx]
 cmp rdx, rsi
 setne r9b
 movzx r9d, r9b
 cmp rsi, 2
 setne r11b
 movzx r11d, r11b
 and r9d, r11d
 je 6f
 cmp r8d, -1
 jne 5f
 ud2
5: xor rax, rsi
 add rcx, 1
 jmp 8f
6: xor ecx, ecx
 jmp 8f
7: xor ecx, ecx
 xor r9d, r9d
8: test r9d, r9d
 lea r8, [r8+1]
 jne 1b
9:''',
'while a and b and c, of branch':'''1: cmp rcx, r10
 jae 7f
 mov rsi, qword ptr [rdi+8*rcx]
 cmp rdx, rsi
 setne r9b
 movzx r9d, r9b
 cmp rsi, 2
 setne r11b
 movzx r11d, r11b
 and r9d, r11d
 je 6f
 cmp r8d, -1
 jne 5f
 ud2
5: xor rax, rsi
 add rcx, 1
 jmp 8f
6: xor ecx, ecx
8: test r9d, r9d
 lea r8, [r8+1]
 jne 1b
 ret
7: xor ecx, ecx
 xor r9d, r9d
 jmp 8b
9:''',
'while a and b and c, truths known':'''1: cmp rcx, r10
 jae 9f
 mov rsi, qword ptr [rdi+8*rcx]
 cmp rdx, rsi
 setne r9b
 movzx r9d, r9b
 cmp rsi, 2
 setne r11b
 movzx r11d, r11b
 and r9d, r11d
 je 9f
 cmp r8d, -1
 jne 5f
 ud2
5: xor rax, rsi
 add rcx, 1
 lea r8, [r8+1]
 jmp 1b
9:''',
}
G={}
C='''#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
extern "C" uint64_t f(void*,uint64_t,uint64_t);
alignas(64) uint64_t a[4096];
int main(int c,char** v){ int w=atoi(v[1]); for(int i=0;i<4096;i++) a[i]=w?(i*0x9E3779B97F4A7C15ull|257):0x0101010101010101ull; uint64_t t=0; for(int k=0;k<100000;k++) t+=f(a,4096,w?0:7); printf("%llu",(unsigned long long)t);}'''
open(N+'tu.cpp','w').write(C); R={}
for n,b in S.items():
    all=[]
    for at in range(0,64,4):
        open(N+'tu.s','w').write('.intel_syntax noprefix\n.text\n.globl f\n.type f,@function\n.p2align 6\nf:\n mov r10, rsi\n xor eax, eax\n xor ecx, ecx\n xor r8d, r8d\n .p2align 6\n '+('.nops %d\n'%at if at else '')+b+('' if n.startswith('while') else '\n add rax, rcx')+'\n ret\n.section .note.GNU-stack,"",@progbits\n')
        subprocess.run(['clang++','-O2',N+'tu.cpp',N+'tu.s','-o',N+'tu'],check=True)
        y=[]
        for _ in range(5):
            q=subprocess.run(['perf','stat','-x,','-e','cycles:u','taskset','-c','4',N+'tu','1' if n.startswith('while') else '0'],capture_output=True,text=True,check=True)
            G.setdefault('while' if n.startswith('while') else 'search',set()).add(q.stdout); y.append(float(q.stderr.split(',')[0])/100000/4096)
        all.append((st.median(y),min(y),max(y)))
    R[n]=all; m=[q[0] for q in all]
    print('%-34s median %.3f, places %.3f..%.3f, runs %.3f..%.3f | '%(n,st.median(m),min(m),max(m),min(q[1] for q in all),max(q[2] for q in all))+' '.join('%.2f'%q for q in m),flush=True)
json.dump(R,open(N+'turns.json','w'))

print('sums, one each:',{k:len(v) for k,v in G.items()})
