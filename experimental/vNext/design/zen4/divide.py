# divide.py: a divisor the code knows, beside one it does not. Runs on the Deck's clock (deck-clock, design/clock) as probe.py does, on the
# Deck and on the Steam Machine. Each row: a chain through rax (the next case waits for the quotient), and a flood (nothing waits), 20
# quiet rounds, cycles of one division. The divisors are 7 (the add fixup, 65-bit m), 10 (m of 64 bits) and 2^61 + 1 against u64 numbers.
from clock import *
c=Clock(); base='mov rax,[rdi]\n'
def row(name,pre,body,n=16):
    out=[]
    for mode in ('chain','flood'):
        o,f=[Subject.text(name,base+pre+f'.rept {k}\n{body}.endr\nret') for k in (n,3*n)]
        r=compare(c,o,f,mode=mode,rounds=20); out.append(f'{mode} {r["middle"]/n/2:6.2f} ({r["low"]/n/2:.2f} to {r["high"]/n/2:.2f})')
    print(f'{name:54} {"   ".join(out)}',flush=True)
# rax holds the number; each body leaves its quotient (or answer) in rax. An or with a constant keeps it wide so the quotient is full.
wide='movabs r11,0x8000000000000000\n'
def m(d):                                   # the round-up multiplier of Granlund and Montgomery: (m, shift, add)
    for s in range(64):
        mm=(1<<(64+s))//d+1
        if mm<1<<64 and mm*d-(1<<(64+s))<=1<<s: return mm,s,False
    s=(d-1).bit_length(); return ((1<<(64+s))//d+1)-(1<<64),s,True
for d in (10,7,(1<<61)+1):
    mm,s,add=m(d)
    row(f'div r64 by {d}',f'{wide}movabs rcx,{d}\n','or rax,r11\nxor edx,edx\ndiv rcx\n')
    if not add:
        row(f'mul by m, shr {s} (by {d})',f'{wide}movabs rcx,{mm}\n',f'or rax,r11\nmul rcx\nmov rax,rdx\n'+(f'shr rax,{s}\n' if s else ''))
        row(f'mulx by m, shrx (by {d})',f'{wide}movabs rcx,{mm}\nmov r10d,{s}\n','or rax,r11\nmov rdx,rax\nmulx rax,r9,rcx\nshrx rax,rax,r10\n')
    else:
        row(f'mul by m, the add fixup, shr {s-1} (by {d})',f'{wide}movabs rcx,{mm}\n',f'or rax,r11\nmov r9,rax\nmul rcx\nsub r9,rdx\nshr r9,1\nadd r9,rdx\nshr r9,{s-1}\nmov rax,r9\n')
    row(f'remainder by {d}: the quotient, imul, sub',f'{wide}movabs rcx,{mm}\nmovabs r10,{d}\n',
        f'or rax,r11\nmov r8,rax\nmul rcx\n'+(f'mov r9,r8\nsub r9,rdx\nshr r9,1\nadd r9,rdx\nshr r9,{s-1}\n' if add else f'mov r9,rdx\nshr r9,{s}\n')+'imul r9,r10\nsub r8,r9\nmov rax,r8\n')
# divisible by 7? x * 7^-1 mod 2^64 <= (2^64 - 1) / 7 (Granlund and Montgomery 9, Lemire). Answer 0 or 1 in rax.
inv=pow(7,-1,1<<64)
row('x % 7 == 0 by the inverse: imul, cmp, setbe',f'movabs rcx,{inv}\nmovabs r10,{((1<<64)-1)//7}\n','imul rax,rcx\ncmp rax,r10\nsetbe al\nmovzx eax,al\n')
row('x % 7 == 0 by div: div, test, sete',f'mov ecx,7\n','xor edx,edx\ndiv rcx\ntest rdx,rdx\nsete al\nmovzx eax,al\n')
# what a reciprocal costs to find when the divisor is known only at load: libdivide's u64 branchfree generator, about: lzcnt, a 128/64 div, a
# compare and an add. Here, the 128/64 division alone, 2^(64+s) / d with d of 40 bits, which is what the rest waits for.
row('128/64 div: 2^(64+s) / d, the reciprocal\'s heart','movabs rcx,0x9e3779b97f\nxor r9d,r9d\n','and rax,r9\nmov edx,1\ndiv rcx\n')
# a 128-bit number by a u64 constant (rates.share: total / hz): the 128/64 div that runs today when the quotient fits, against two muls
row('128/64 div, quotient of 64 bits (i128 by hz)','movabs rcx,0x8000000000000001\nmovabs r10,0x4000000000000000\nxor r9d,r9d\n','and rax,r9\nor rax,r11\nmov rdx,r10\ndiv rcx\n'.replace('or rax,r11\n','') )
