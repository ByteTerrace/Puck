# what lies between the comparison and the jump at the places heldtruth.py counts, back to a loop head: shows the code around, and sorts by the kind
import subprocess,sys,re
from collections import Counter
p=sys.argv[1]; show=sys.argv[2].split(',') if len(sys.argv)>2 else []; I=[]; name=''
for l in subprocess.run(['objdump','-d','-M','intel','--no-show-raw-insn',p],capture_output=True,text=True).stdout.split('\n'):
    m=re.match(r'^[0-9a-f]+ <(.*)>:',l)
    if m: name=m[1]; continue
    m=re.match(r'^\s*([0-9a-f]+):\s+(\S+)\s*(.*)$',l)
    if m: I.append((int(m[1],16),m[2],m[3],name))
K={}
for x in I:
    m=re.match(r'([0-9a-f]+)',x[2])
    if x[1][0]=='j' and m: K.setdefault(int(m[1],16),[]).append(x[0])
C=Counter(); seen=Counter()
for k in range(len(I)-3):
    a,b,c,d=I[k:k+4]
    if not(a[1].startswith('set') and b[1]=='movzx' and c[1]=='test' and re.match(r'j(e|ne)$',d[1])): continue
    r=b[2].split(',')
    if r[1].strip()!=a[2].strip() or c[2]!=r[0]+','+r[0]: continue
    t=int(re.match(r'([0-9a-f]+)',d[2])[1],16); bk=t<d[0]
    lands=K.get(c[0],[])
    C[('back' if bk else 'on','jumped to at the test' if lands else 'only from above')]+=1
    if d[3] in show and seen[d[3]]<2:
        seen[d[3]]+=1; print('---',d[3],'back' if bk else 'on','others jump to the test:',[hex(x) for x in lands])
        for x in I[max(0,k-14):k+7]: print('  %x %s %s%s'%(x[0],x[1],x[2],'   <- '+','.join(hex(y) for y in K[x[0]]) if x[0] in K else ''))
for q,n in C.most_common(): print(n,q)
