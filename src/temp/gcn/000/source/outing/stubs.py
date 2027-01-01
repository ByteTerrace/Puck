# stubs.py <list of names that nobody defines> <quiet names> <out.s>: an answer for each. A function gives 0 back. A
# constructor makes an object whose every function gives 0 back. A thing is a piece of memory of its own, in which each
# word is its address, and that address, read as the processor's code, gives 0 back too: so such a thing can be a pointer, an
# object, a table of functions or one of those functions, as deep as anyone looks.
import subprocess,sys
names=[l.strip() for l in open(sys.argv[1]) if l.strip()]
quiet=[l.split('#')[0].strip() for l in open(sys.argv[2])]; quiet=[q for q in quiet if q]
names=sorted(set(names)|set(q for q in quiet if not q.startswith('=')))
gives=[q[1:] for q in quiet if q.startswith('=')]
names=[n for n in names if n!='all_things' and n not in gives]
plain=subprocess.run(['c++filt'],input='\n'.join(names),capture_output=True,text=True).stdout.split('\n')
# what the original's sound objects say they are, the fourth function of each
KINDS=dict(CreatureObj=0,EnemyBase=2,EnemyMidBoss=6,EnemyBigBoss=7,EnemyNotAggressive=9,WorkItem=10,PelletOtakara=12,PelletItem=13,Piki=14,Navi=15)
DATA=('errno','particle2dMgr','particleMgr')
out=['.text','nothing: xor %eax,%eax','ret']; things=[]
for n,p in zip(names,plain):
    if n.startswith('_ZTV') or ('(' not in p and not n in quiet and (n.startswith('_Z') or n in DATA)): things.append(n); continue
    out.append(f'.globl {n}\n{n}:')
    last=p.split('(')[0].split('::')
    if p.startswith('PSM::') and last[-1]==last[-2] and last[-1] in KINDS: out.append('mov 4(%esp),%eax\n'+''.join(f'movl $made_{last[-1]},{i}(%eax)\n' for i in range(0,0xDC if 'Enemy' in last[-1] else 0x58,4))+'ret')  # in each place where a part of it may have its table
    elif len(last)>1 and last[-1]==last[-2].split('<')[0]: out.append('mov 4(%esp),%eax\nmovl $made,(%eax)\nret')
    else: out.append('xor %eax,%eax\nret')
out+=['.section .rodata','.balign 4','made:','.rept 1024','.long nothing','.endr']
for k,v in KINDS.items(): out+=[f'made_{k}:']+['.long nothing']*3+[f'.long kind_{k}']+['.rept 8','.long nothing','.endr','.long captain_asks' if k=='Navi' else '.long nothing']+['.rept 111','.long nothing','.endr']  # the thirteenth of a captain is startSound
out+=['.text']+[f'kind_{k}: mov ${v},%eax\nret' for k,v in KINDS.items()]
tables=[n for n in things if n.startswith('_ZTV')]; things=[n for n in things if n not in tables]
for n in tables: out.append(f'.globl {n}\n.set {n}, made')
at=lambda k:0x20C3C031+k*0x1000000
assert len(things)<160, len(things)
out+=['.text']
for i,n in enumerate(gives): out.append(f'.globl {n}\n{n}: mov ${at(len(things)+i):#x},%eax\nret')
for k,n in enumerate(things): out.append(f'.globl {n}\n.set {n}, {at(k):#x}')
out+=['.section .rodata','.globl all_things','all_things:']+[f'.long {at(k):#x}' for k in range(len(things)+len(gives))]+['.long 0']
open(sys.argv[3],'w').write('\n'.join(out)+'\n'); open(sys.argv[3]+'.things','w').write(''.join(f'{at(k):#x} {n}\n' for k,n in enumerate(things+gives)))
