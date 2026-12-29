# Time by block in samples of a check on one core: python3 blocks.py <perf data>
# A sample inside code that no file holds belongs to the second such frame from outside: the outermost is the trampoline that calls every block.
import collections,re,subprocess,sys
o=subprocess.run(['perf','script','-i',sys.argv[1],'-F','time,ip,sym,dso,period'],capture_output=True,text=True).stdout
S=[]
for part in o.split('\n\n'):
    L=part.strip().split('\n')
    m=re.match(r'\s*([\d.]+):\s+(\d+)',L[0])
    if not m: continue
    fr=[re.match(r'\s*([0-9a-f]+) (.*) \((.*)\)',l) for l in L[1:]]
    S.append((float(m[1]),int(m[2]),[(int(f[1],16),f[2],f[3]) for f in fr if f]))
print(len(S),'samples, from first to last %.1f s, cycles %.1f G'%(S[-1][0]-S[0][0],sum(s[1] for s in S)/1e9))
C=collections.Counter(); T={}; D=collections.Counter()
last=S[0][0]
for t,p,f in S:
    dt=t-last; last=t
    j=[a for a,s,d in f if '/perf-' in d or d.startswith('//')]
    D['jit' if j else 'puckc']+=p
    k=(j[-2] if len(j)>1 else j[-1]) if j else None
    if k is None: continue
    C[k]+=p; a=T.setdefault(k,[t,t,0]); a[1]=t; a[2]+=1
print({k:'%.1f G'%(v/1e9) for k,v in D.items()})
for k,v in C.most_common(14): print('at %x  %.2f s at 3.5 GHz, %d samples, seen from %.2f to %.2f s'%(k,v/3.5e9,T[k][2],T[k][0]-S[0][0],T[k][1]-S[0][0]))
