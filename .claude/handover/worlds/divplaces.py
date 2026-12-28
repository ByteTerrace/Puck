
# BigIntegers.divide of four programs with the head of its 4 word loop at each eighth byte of a line; copied into the room of
# multiply_plainly, which big_divide never runs (it is filled with int3, so that a call of it would stop the program)
import json,os,random,re,subprocess,statistics as st,sys
O='/home/deck/Source/Puck/out/bench/suite/'; H={'upper-117':0x23bf4,'upper-p25t':0x23bf1,'baseline-117':0x22e6f,'baseline-p25t':0x22e6c}; fn='BigIntegers.divide'; J={}
for p,head in H.items():
    s={}
    for l in subprocess.run(['nm','-S',O+p],capture_output=True,text=True).stdout.splitlines():
        f=l.split(None,3)
        if len(f)==4: s[f[3]]=(int(f[0],16),int(f[1],16))
    at,size=s[fn]; calls=[]
    for l in subprocess.run(['objdump','-d','--no-show-raw-insn','--disassemble='+fn,O+p],capture_output=True,text=True).stdout.splitlines():
        m=re.match(r' +([0-9a-f]+):\t(.*)',l)
        if not m: continue
        x,t=int(m[1],16),m[2]; assert 'rip' not in t,l
        c=re.match(r'call +([0-9a-f]+) ',t)
        if c: calls.append((x-at,int(c[1],16)))
        j=re.match(r'j\w+ +([0-9a-f]+) ',t); assert not j or at<=int(j[1],16)<at+size,l
    J[p]=(at,size,head,calls,s['BigIntegers.multiply_plainly'])
def make(p,o):
    at,size,head,calls,(cave,room)=J[p]; d=bytearray(open(O+p,'rb').read())
    to=(cave+63)//64*64+64; to+=(o-(to+head-at))%64; assert to+size<cave+room and (to+head-at)%64==o
    d[cave:cave+room]=b'\xcc'*room; d[to:to+size]=d[at:at+size]
    for c,t in calls:
        assert d[to+c]==0xe8; d[to+c+1:to+c+5]=(t-(to+c+5)).to_bytes(4,'little',signed=True)
    d[at:at+5]=b'\xe9'+(to-at-5).to_bytes(4,'little',signed=True)
    f=O+'moved'; open(f,'wb').write(d); os.chmod(f,0o755); return f
def run(f):
    q=subprocess.run(['taskset','-c','4',f,'--only','big_divide'],capture_output=True,text=True)
    r=[l.split() for l in q.stdout.splitlines()]; assert q.returncode==0 and len(r)==3,(q.returncode,q.stdout,q.stderr); return {x[1]:(float(x[2]),x[4]) for x in r}
if __name__=='__main__':
    R={p:{o:[] for o in range(0,64,8)} for p in J}; G={}
    for t in range(3):
        order=[(p,o) for p in J for o in R[p]]; random.Random(t).shuffle(order)
        for p,o in order:
            x=run(make(p,o)); R[p][o].append({k:v[0] for k,v in x.items()})
            for k,v in x.items(): G.setdefault(k,set()).add(v[1])
    json.dump(R,open(O+'divplaces.json','w')); os.remove(O+'moved'); print('digests a size',{k:len(v) for k,v in G.items()})
    for i in ('upper','baseline'):
        for k in ('256bit','4096bit','16384bit'):
            print(i,k)
            m={v:{o:st.median(x[k] for x in R[i+'-'+v][o]) for o in R[i+'-'+v]} for v in ('117','p25t')}
            for v in m: print('   ',v,' '.join('%d:%.5g'%z for z in m[v].items()),'| least %.5g mean %.5g most %.5g'%(min(m[v].values()),st.mean(m[v].values()),max(m[v].values())))
            print('    p25/117: least x%.3f mean x%.3f most x%.3f'%tuple(f(m['p25t'].values())/f(m['117'].values()) for f in (min,st.mean,max)))
