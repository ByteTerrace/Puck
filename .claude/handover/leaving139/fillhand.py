# fill_map of the suite's program made by the branch, by hand: takes the function apart, changes the text, puts it back at its place.
# as: only taken apart and put together again; slot: the empty slot right behind the search; count: the outer loop's counter in r15; both
import subprocess,re
N='/home/deck/Source/Puck/.worktrees/l136/out/bench/'; P=N+'suite/upper-lleave'; F='fill_map'
t=subprocess.run(['objdump','-d','-M','intel','--no-show-raw-insn',P],capture_output=True,text=True).stdout.split('\n')
heads=[(int(m[1],16),m[2]) for l in t for m in [re.match(r'^([0-9a-f]+) <(.*)>:',l)] if m]
k=[n for _,n in heads].index(F); at=heads[k][0]; end=heads[k+1][0]; I=[]
for l in t:
    m=re.match(r'^\s*([0-9a-f]+):\s+(.*)$',l)
    if m and at<=int(m[1],16)<end and not m[2].startswith('int3'): I.append([int(m[1],16),re.sub(r'\s+',' ',m[2]).strip()])
to=set()
for i in I:
    m=re.match(r'(j\w+) ([0-9a-f]+) <',i[1])
    if m: to.add(int(m[2],16)); i[1]=m[1]+' L'+m[2]
    m=re.match(r'call ([0-9a-f]+) <',i[1])
    if m: i[1]='call X'+m[1]
    assert '<' not in i[1] and 'rip' not in i[1], i
calls={i[1][6:] for i in I if i[1].startswith('call X')}
W0=open(P,'rb').read(); R={}
for n,(a,x) in enumerate(I):
    e=I[n+1][0] if n+1<len(I) else a+2
    R[a]=x if x[0]=='j' or x.startswith('call') else '.byte '+','.join('0x%02x'%b for b in W0[a:e])
def text(D,ins):
    "D: by address the lines that take the place of an instruction"
    out=[]
    for a,x in I:
        if a in to: out.append('L%x:'%a)
        out+=D[a] if a in D else [R[a]]
    return out
def has(a,x): assert [q for q in I if q[0]==a][0][1]==x,(hex(a),[q for q in I if q[0]==a])
Slot={}; Count={}
has(0x14441,'xor edi,edi'); has(0x14443,'xor ecx,ecx'); has(0x14445,'mov esi,0x1'); has(0x1444a,'jmp L142df'); has(0x1425d,'je L14441'); has(0x142dd,'jmp L14336'); has(0x142df,'mov r12,QWORD PTR [rbp-0x38]')
Slot[0x1425d]=['je Lslot']; Slot[0x142dd]=['jmp L14336','Lslot:','xor edi,edi','xor ecx,ecx','mov esi,0x1']
for a in (0x14441,0x14443,0x14445,0x1444a): Slot[a]=[]
has(0x14068,'mov QWORD PTR [rbp-0x78],0x0'); has(0x14070,'mov r15,QWORD PTR [rbp-0x78]'); Count[0x14068]=['xor r15d,r15d']; Count[0x14070]=[]
has(0x141aa,'xor r15d,r15d'); has(0x141af,'cmovne rsi,r15'); has(0x141b3,'cmove r8,r15'); has(0x141c2,'and edi,r9d')
for a in (0x141aa,0x141ad,0x141af,0x141b3): Count[a]=[]
Count[0x141c2]=['and edi,r9d','xor r9d,r9d','test ecx,ecx','cmovne rsi,r9','cmove r8,r9']
has(0x1420b,'mov r15,QWORD PTR [rdx+0x70]'); has(0x1420f,'lea r11,[r15-0x1]'); has(0x14227,'test r15,r11'); has(0x14235,'lzcnt rcx,r15'); has(0x14243,'lea rax,[r15+rdi*1]'); has(0x142e8,'lea rsi,[r15+r15*2]')
Count[0x1420b]=['mov r8,QWORD PTR [rdx+0x70]']; Count[0x1420f]=['lea r11,[r8-0x1]']; Count[0x14227]=['test r8,r11']; Count[0x14235]=['lzcnt rcx,r8']; Count[0x14243]=['lea rax,[r8+rdi*1]']; Count[0x142e8]=['mov rsi,QWORD PTR [r12+0x70]','lea rsi,[rsi+rsi*2]']
has(0x14306,'movabs r15,0xffffffff00000000'); has(0x14310,'and rsi,r15'); Count[0x14306]=['movabs r9,0xffffffff00000000']; Count[0x14310]=['and rsi,r9']
has(0x143d6,'mov rsi,QWORD PTR [rbp-0x78]'); has(0x143da,'add rsi,0x1'); has(0x143f2,'mov QWORD PTR [rbp-0x78],rsi'); Count[0x143d6]=['lea rsi,[r15+0x1]']; Count[0x143da]=[]; Count[0x143f2]=['mov r15,rsi']
for a in (0x1445a,0x14466,0x14474): has(a,'mov QWORD PTR [rbp-0x78],0x0'); Count[a]=[]
def build(name,D):
    left=[]
    for a,x in I:
        for y in (D[a] if a in D else [x]):
            if D is Count or name=='both':
                if '[rbp-0x78]' in y or 'r15' in y: left.append(y)
    pads=[0,0]
    for turn in range(4):
        L=[]
        for x in text(D,I):
            if x=='L14070:' and pads[0]: L.append('.nops %d'%pads[0])
            if x=='L14250:' and pads[1]: L.append('.nops %d'%pads[1])
            L.append(x)
            if x in ('L14070:','L14250:'): L.append('H'+x[1:])
        open(N+'fh.s','w').write('.intel_syntax noprefix\n.text\n.globl H14070\n.globl H14250\n'+'\n'.join(L)+'\n')
        subprocess.run(['clang','-c',N+'fh.s','-o',N+'fh.o'],check=True)
        subprocess.run(['ld.lld','--image-base=0','-Ttext=0x%x'%at,'-e','0']+['--defsym=X%s=0x%s'%(c,c) for c in calls]+[N+'fh.o','-o',N+'fh.elf'],check=True)
        s={l.split()[2]:int(l.split()[0],16) for l in subprocess.run(['nm',N+'fh.elf'],capture_output=True,text=True).stdout.split('\n') if len(l.split())==3}
        d0=(0x14070-s['H14070'])%64; d1=(0x14250-s['H14250']-d0)%64
        if d0==0 and d1==0: break
        pads[0]=(pads[0]+d0)%64; pads[1]=(pads[1]+d1)%64
    subprocess.run(['objcopy','-O','binary','--only-section=.text',N+'fh.elf',N+'fh.bin'],check=True)
    b=open(N+'fh.bin','rb').read(); assert len(b)<=end-at,(len(b),end-at)
    q=bytearray(open(P,'rb').read()); same=bytes(q[at:at+len(b)])==b; q[at:end]=b+b'\xcc'*(end-at-len(b))
    o=N+'suite/hand-'+name; open(o,'wb').write(q); subprocess.run(['chmod','+x',o]); print(name,'differs from the program in',sum(x!=y for x,y in zip(W0,q)),'bytes',len(b),'of',end-at,'same bytes as the program' if same else '','padding',pads,'heads %x %x'%(s['H14070'],s['H14250']),left)
build('as',{}); build('slot',Slot); build('count',Count); build('both',{**Count,**Slot})
for x in ('fh.s','fh.o','fh.elf','fh.bin'): subprocess.run(['rm','-f',N+x])
