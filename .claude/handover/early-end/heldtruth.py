# counts in a program where a truth is put into a register only for the jump behind it: setcc, movzx, test, jcc in a row
import subprocess,sys,re
from collections import Counter
for p in sys.argv[1:]:
    t=subprocess.run(['objdump','-d','-M','intel','--no-show-raw-insn',p],capture_output=True,text=True).stdout.split('\n')
    I=[]; name=''
    for l in t:
        m=re.match(r'^[0-9a-f]+ <(.*)>:',l)
        if m: name=m[1]; continue
        m=re.match(r'^\s*([0-9a-f]+):\s+(\S+)\s*(.*)$',l)
        if m: I.append((int(m[1],16),m[2],m[3],name))
    n=back=total=0; F=Counter(); jc=0
    for k in range(len(I)-3):
        a,b,c,d=I[k:k+4]
        if re.match(r'j(?!mp)',a[1]): jc+=1
        if a[1].startswith('set') and b[1]=='movzx' and c[1]=='test' and re.match(r'j(e|ne)$',d[1]):
            r=b[2].split(',')
            if r[1].strip()==a[2].strip() and c[2]==r[0]+','+r[0]:
                n+=1; F[d[3]]+=1
                to=re.match(r'([0-9a-f]+)',d[2])
                if to and int(to[1],16)<d[0]: back+=1
    print(p.split('/')[-4:],'jumps',jc,'held for the next jump',n,'of these back to a loop head',back,'functions',len(F),F.most_common(5))
