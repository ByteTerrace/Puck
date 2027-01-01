# peek.py <seed or play> <first tick> <last tick> <regex of line starts> [width]
import re,sys
import os
f=sys.argv[1] if os.path.exists(sys.argv[1]) else os.path.dirname(os.path.dirname(os.path.realpath(__file__)))+"/out/batch/"+sys.argv[1]+".txt"
t=open(f,'rb').read().replace(b'\0',b'').decode('latin1').split('\n'); k=-1; a,b=int(sys.argv[2]),int(sys.argv[3]); r=re.compile(sys.argv[4]); w=int(sys.argv[5]) if len(sys.argv)>5 else 160
for l in t:
    m=re.match(r'tick (-?\d+)',l)
    if m: k=int(m[1])
    if a<=k<=b and r.match(l): print(k,l[:w])
