# One function of a program of the suite at each place of a line of 64 bytes: python3 places.py <out folder> <step> <passes> <name=program:function:head of its hot loop:row>...
# The function is copied into the room of BigIntegers.divide, which the rows here never run, and a jump stands where it was.
# It has to be free of calls and of addresses relative to itself outside of it. Only the first size of the row runs, on thread 2.
import json,os,random,re,shutil,statistics as st,subprocess,sys,time
O=os.path.abspath(sys.argv[1])+'/'; STEP,PASSES=int(sys.argv[2]),int(sys.argv[3]); os.makedirs(O,exist_ok=True)
J={}
for a in sys.argv[4:]:
    b,r=a.split('=',1); p,fn,head,row=r.rsplit(':',3); s={}
    for l in subprocess.run(['nm','-S',p],capture_output=True,text=True).stdout.splitlines():
        f=l.split(None,3)
        if len(f)==4: s[f[3]]=(int(f[0],16),int(f[1],16))
    d=subprocess.run(['objdump','-d','-M','intel','--no-show-raw-insn','--disassemble='+fn,p],capture_output=True,text=True).stdout
    at,size=s[fn]; ins=[l for l in d.splitlines() if re.match(r' +[0-9a-f]+:',l)]
    assert not any('call' in l or 'rip' in l for l in ins),fn
    for l in ins:
        m=re.search(r'\tj\w+ +([0-9a-f]+) ',l)
        assert not m or at<=int(m[1],16)<at+size,l
    J[b]=(p,at,size,int(head,16),row,s['BigIntegers.divide'])
def run(prog,row):
    q=subprocess.Popen(['taskset','-c','2',prog,'--only',row],stdout=subprocess.PIPE,text=True); l=q.stdout.readline().split(); q.kill(); q.wait(); return l
def make(b,o):
    p,at,size,head,row,(cave,room)=J[b]; d=bytearray(open(p,'rb').read()) # the segments lie in the file where they lie in memory
    to=(cave+63)//64*64+64; to+=(o-(to+head-at))%64; assert to+size<cave+room and (to+head-at)%64==o
    d[cave:cave+room]=b'\xcc'*room; d[to:to+size]=d[at:at+size]
    d[at:at+5]=b'\xe9'+(to-at-5).to_bytes(4,'little',signed=True)
    f=O+'moved'; open(f,'wb').write(d); os.chmod(f,0o755); return f
if 'KEEP' in os.environ:
    for b in J:
        for o in map(int,os.environ['KEEP'].split(',')): os.replace(make(b,o),O+'%s-%d'%(b,o))
    sys.exit()
R={b:{o:[] for o in range(0,64,STEP)} for b in J}; G={b:set() for b in J}; own={b:[] for b in J}
for t in range(PASSES):
    for b in J:
        l=run(J[b][0],J[b][4]); own[b].append((float(l[2]),float(l[3]))); G[b].add(l[4])
        order=list(R[b]); random.Random(t*7+1).shuffle(order)
        for o in order:
            l=run(make(b,o),J[b][4]); R[b][o].append((float(l[2]),float(l[3]))); G[b].add(l[4])
    json.dump(dict(R=R,own=own),open(O+'places.json','w'))
os.remove(O+'moved')
for b in J:
    print(b,'as linked, head at %d'%(J[b][3]%64),own[b],'digests agree' if len(G[b])==1 else 'DIGESTS DIFFER')
    best=min(st.mean(x[1] for x in v) for v in R[b].values())
    for o,v in R[b].items(): print('  %2d'%o,' '.join('%.4f/%.4f'%x for x in v),'x%.3f'%(st.mean(x[1] for x in v)/best))
