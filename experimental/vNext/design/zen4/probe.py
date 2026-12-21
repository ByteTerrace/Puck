# probe.py: what the Zen 4 price model (bootstrap/Compiler/X64/Zen4.cs) guesses, beside what the Steam Machine's core takes, in its own cycles.
# Runs on the Deck's clock (branch deck-clock, experimental/vNext/design/clock): copy this file into that folder and run it there. README.md says how.
# Each chain row is 48 copies against 16 of the same body, so what the ends of the chain cost goes out; a flood row is the same with nothing waiting.
from clock import *
c=Clock(); base='mov rax,[rdi]\n'
def row(name,model,pre,body,n=16,less=0,post='',mode='chain'):
    o,f=[Subject.text(name,base+pre+f'.rept {k}\n{body}.endr\n{post}ret') for k in (n,3*n)]
    r=compare(c,o,f,mode=mode,rounds=20)
    print(f'{name:46} model {model!s:>6}   here {r["middle"]/n/2-less:7.3f}   {r["low"]/n/2-less:7.3f} to {r["high"]/n/2-less:7.3f}   quiet 20 of {r["books"]["rounds"]}',flush=True)

print('# widths: six a cycle (Zen 2 dispatches five); four adds and two loads that nothing waits for, a group',flush=True)
row('4 add, 2 load, a group (flood)',1.0,'lea r8,[rsp-64]\nmov [r8],r8\n','add r9,1\nadd r10,1\nadd r11,1\nadd rsi,1\nmov rcx,[r8]\nmov rdx,[r8]\n',mode='flood')
row('4 shl, a group (flood): ALU1 and ALU2 alone',2.0,'','shl r9,1\nshl r10,1\nshl r11,1\nshl rsi,1\n',mode='flood')
row('4 cmovbe, a group (flood): ALU0 and ALU3 alone',2.0,'mov ecx,1\ncmp ecx,0\n','cmovbe r9,r8\ncmovbe r10,r8\ncmovbe r11,r8\ncmovbe rsi,r8\n',mode='flood')

print('# rows that Zen 4 has apart from Zen 2 (uops.info), in chains through rax',flush=True)
pre='mov r8d,12345\nmov r9d,1\n'
row('add rax,r8 (the clock itself)',1,pre,'add rax,r8\n')
row('lea rax,[rax+r8*8]',1,pre,'lea rax,[rax+r8*8]\n')
row('lea rax,[rax+r8*8+8]',2,pre,'lea rax,[rax+r8*8+8]\n')
row('lea rax,[rax+r8+8]',2,pre,'lea rax,[rax+r8+8]\n')
row('cmovbe rax,r8 (not taken)',1,pre+'mov ecx,1\ncmp ecx,0\n','cmovbe rax,r8\n')
row('tzcnt rax,rax',1,pre,'tzcnt rax,rax\n')
row('shld rax,r8,3',2,pre,'shld rax,r8,3\n')
row('movq xmm0,rax ; movq rax,xmm0',8,pre,'movq xmm0,rax\nmovq rax,xmm0\n')
row('movq xmm0,rax ; ptest xmm0,xmm0 ; cmovz rax,r8',11,pre,'movq xmm0,rax\nptest xmm0,xmm0\ncmovz rax,r8\n')
row('pinsrq xmm0,rax,1 ; pextrq rax,xmm0,1',9,pre,'pinsrq xmm0,rax,1\npextrq rax,xmm0,1\n')
vec='movq xmm0,rax\npxor xmm1,xmm1\n'; out='movq rax,xmm0\n'
row('pshufb xmm0,xmm1',2,vec,'pshufb xmm0,xmm1\n',post=out)
row('palignr xmm0,xmm0,1',2,vec,'palignr xmm0,xmm0,1\n',post=out)
row('minsd xmm0,xmm1',2,vec,'minsd xmm0,xmm1\n',post=out)
row('vpermq ymm0,ymm0,0x1b',4,vec,'vpermq ymm0,ymm0,0x1b\n',post='vzeroupper\n'+out)
row('sha256msg1 xmm0,xmm1',3,vec,'sha256msg1 xmm0,xmm1\n',post=out)
row('sha256msg2 xmm0,xmm1',5,vec,'sha256msg2 xmm0,xmm1\n',post=out)
one='and eax,0\nlea ecx,[rax+1]\ncvtsi2sd xmm0,rcx\nmovapd xmm1,xmm0\n'
row('sqrtsd xmm0,xmm0',21,one,'sqrtsd xmm0,xmm0\n',post=out)
row('divsd xmm0,xmm1',13,one,'divsd xmm0,xmm1\n',post=out)
row('sqrtss xmm0,xmm0',15,'and eax,0\nlea ecx,[rax+1]\ncvtsi2ss xmm0,ecx\n','sqrtss xmm0,xmm0\n',post=out)
row('divss xmm0,xmm1',11,'and eax,0\nlea ecx,[rax+1]\ncvtsi2ss xmm0,ecx\nmovaps xmm1,xmm0\n','divss xmm0,xmm1\n',post=out)

print('# loads and stores: L1 (4, 5 through a scaled index, 8 a vector); a store and its load 8 (9 for vectors); the same address mirrored at once',flush=True)
cell='lea r8,[rsp-64]\nmov r9,r8\nxor eax,eax\nmov [r8],rax\nmov [r8+8],rax\nlfence\n'
row('mov rax,[rax] (the cell holds its own address)',4,'lea rax,[rsp-64]\nmov [rax],rax\nlfence\n','mov rax,[rax]\n')
row('mov rax,[r8+rax*8]',5,cell,'mov rax,[r8+rax*8]\n')
row('movdqu xmm0,[r8+rax] ; movq rax,xmm0',12,cell,'movdqu xmm0,[r8+rax]\nmovq rax,xmm0\n')
row('mov [r8],rax ; mov rax,[r8] (mirrored)',0,cell,'mov [r8],rax\nmov rax,[r8]\n')
row('mov [r8],rax ; mov rax,[r9] (forwarded)',8,cell,'mov [r8],rax\nmov rax,[r9]\n')
row('movq xmm0,rax ; movdqu [r8],xmm0 ; movdqu xmm1,[r9] ; movq rax,xmm1',17,cell,'movq xmm0,rax\nmovdqu [r8],xmm0\nmovdqu xmm1,[r9]\nmovq rax,xmm1\n')
row('mov [r8],eax ; mov rax,[r9] (part of the load)',24,cell,'mov [r8],eax\nmov rax,[r9]\n')

print('# a whole product (mulx, mul) beside k adds that nothing waits for, each add a register of its own; imul, the low half only, beside them. Cycles a group',flush=True)
for k in (0,1,3):
    adds=''.join(f'add {r},r8\n' for r in ('rcx','r11','rsi')[:k])
    row(f'mulx + {k} adds (flood)',1,'mov r8d,12345\nmov edx,777\n','mulx r10,r9,r8\n'+adds,mode='flood')
    row(f'mul r8 + {k} adds (flood)',1,'mov r8d,12345\n','mov rax,r8\nmul r8\n'+adds,mode='flood')
    row(f'imul r9,r8 + {k} adds (flood)',1,'mov r8d,12345\n','mov r9,r8\nimul r9,r8\n'+adds,mode='flood')

print('# the divider: 9 cycles, and one more each 8 bits of quotient (Zen 2: 12, and one each 2); two cycles of and and or taken off. Every chain enters through rax: an xor of eax would let one case start before the last ends',flush=True)
for bits in (1,8,16,24,32,40,48,56,62):
    row(f'div r64, quotient of {bits} bits',9+(bits-1)//8,f'movabs r8,{((1<<bits)-1)*3}\nmov ecx,3\nxor r9d,r9d\n','and rax,r9\nor rax,r8\nxor edx,edx\ndiv rcx\n',8,2)
row('div r64, rdx:rax of 127 bits, quotient of 64 bits',17,'movabs r8,0x123456789abcdef1\nmovabs rcx,0x8000000000000001\nmov r10,rcx\nshr r10,1\nxor r9d,r9d\n','and rax,r9\nor rax,r8\nmov rdx,r10\ndiv rcx\n',8,2)
for bits in (1,8,16,24,31):
    row(f'div r32, quotient of {bits} bits',9+(bits-1)//8,f'mov r8d,{((1<<bits)-1)*2}\nmov ecx,2\nxor r9d,r9d\n','and eax,r9d\nor eax,r8d\nxor edx,edx\ndiv ecx\n',8,2)

print('# the divider again, nothing waiting: how often one starts (an imul that nothing waits for first, which takes 1)',flush=True)
row('imul r9,r8, nothing waiting (flood)',1,'mov r8d,3\n','mov r9,r8\nimul r9,r8\n',8,mode='flood')
for bits in (1,32,48,62):
    row(f'div r64 (flood), quotient of {bits} bits',7+max(0,bits-32)//8,f'movabs r8,{((1<<bits)-1)*3}\nmov ecx,3\n','mov rax,r8\nxor edx,edx\ndiv rcx\n',8,mode='flood')
row('div r64 (flood), rdx:rax of 127 bits',12,'movabs r8,0x123456789abcdef1\nmovabs rcx,0x8000000000000001\nmov r10,rcx\nshr r10,1\n','mov rax,r8\nmov rdx,r10\ndiv rcx\n',8,mode='flood')
row('div r32 (flood), quotient of 31 bits',6,f'mov r8d,{((1<<31)-1)*2}\nmov ecx,2\n','mov eax,r8d\nxor edx,edx\ndiv ecx\n',8,mode='flood')

print('# a wrong guess: the same 16 jumps over steady data (learned) and over fresh data (each case met once); the cycles they differ by, a wrong guess',flush=True)
jump='ror rax,1\njc 1f\nxor rax,r9\njmp 2f\n1: xor rax,r10\n2:\n'
consts='movabs r9,0x9e3779b97f4a7c15\nmovabs r10,0x6a09e667f3bcc909\n'
a,b=[Subject.text(name,base+f'and rax,{m}\n'+consts+f'.rept 16\n{jump}.endr\nret') for name,m in (('steady',0),('fresh',-1))]
r,j,books=measure(c,[a,b],noise,('chain',),rounds=20)
(ca,wa),(cb,wb)=[(mid(r[i,'chain']),mid([x[1] for x in j[i,'chain']])) for i in (0,1)]
print(f'{"a wrong guess, in all":46} model     21   here {(cb-ca)/max(wb-wa,1e-9):7.3f}   steady {ca:.1f} cycles ({wa:.2f} wrong), fresh {cb:.1f} ({wb:.2f} wrong)   quiet 20 of {books["rounds"]}',flush=True)
