# The loops of a linked program, or of an image, that end by a jump back and have at most 64 bytes, and how they lie: python3 loops.py <a> <b>
import collections,re,subprocess,sys
def fs(p):
    r={}; cur=None
    for l in subprocess.run(['objdump','-d','-M','intel','--no-show-raw-insn',p],capture_output=True,text=True).stdout.splitlines():
        m=re.match(r'([0-9a-f]+) <(.*)>:',l)
        if m: cur=r.setdefault(m[2],(int(m[1],16),[])); continue
        m=re.match(r' *([0-9a-f]+):\t(.*)',l)
        if m and cur: cur[1].append((int(m[1],16),re.sub(r'\s+',' ',m[2]).strip()))
    return r
def loops(f):
    at,ins=f; E={a:(ins[i+1][0] if i+1<len(ins) else a+1) for i,(a,_) in enumerate(ins)}; H={}
    for a,t in ins:
        m=re.match(r'j\w+ ([0-9a-f]+)',t)
        if m and at<=int(m[1],16)<=a: h=int(m[1],16); H[h]=max(H.get(h,0),E[a])
    return [(h,e-h) for h,e in sorted(H.items())]
def bare(f): return [re.sub(r'[0-9a-f]+ <.*?>|rip[+-]0x[0-9a-f]+.*','X',t) for _,t in f[1] if not re.match(r'(data16 |cs )*(nop|xchg ax,ax|int3)',t)]
if __name__=='__main__':
    F=[fs(p) for p in sys.argv[1:3]]
    for n,f in zip(sys.argv[1:],F):
        L=[(k,h,s) for k,v in f.items() for h,s in loops(v)]; short=[x for x in L if x[2]<=64]
        print(n.split('/')[-1],'loops',len(L),'of at most 64 bytes',len(short),'that cross',sum(h%64+s>64 for _,h,s in short),'code',max(v[1][-1][0] for v in f.values() if v[1])-min(v[0] for v in f.values()))
    a,b=F; same=[k for k in a if k in b]
    print('functions',len(same),'other instructions but for nop',[k for k in same if bare(a[k])!=bare(b[k])],'with new nop',sum(len(a[k][1])!=len(b[k][1]) for k in same),'another place in the line',sum(a[k][0]%64!=b[k][0]%64 for k in same))
