import statistics as st,sys
R,C,NEW=sys.argv[1:4]
def rd(n):
    D={}
    for t in (1,2,3):
        for l in open(C+'/%s-%d.txt'%(n,t)):
            w,s,a,m,d=l.split(); D.setdefault((w,s),[]).append((float(a),float(m)))
    assert all(len(v)==3 for v in D.values()); return D
def f(x): return '%.0f'%x if x>=1000 else '%.1f'%x if x>=100 else '%.2f'%x if x>=1 else '%.4f'%x
def cell(v): m=[x[1] for x in v]; return '%s / %s, %.1f'%(f(min(x[0] for x in v)),f(st.median(m)),(max(m)/min(m)-1)*100)
P,O,S=rd('puck112'),rd('puck94'),rd('csharp112'); t=open(R).read().split('\n'); n=0
for i,l in enumerate(t):
    if l.startswith('| Row | Size |'): t[i]=l.replace('Zen 2 Puck of landing 107','Zen 2 Puck of landing '+NEW); H=[x.strip() for x in t[i].split('|')]; p,o,s,q=[H.index(x) for x in ('Zen 2 Puck of landing '+NEW,'Zen 2 Puck of landing 94, the program of landing 89','Zen 2 C# JIT','Zen 2 Puck : C#')]; continue
    c=l.split('|')
    if len(c)<17 or not c[1].strip().startswith('`'): continue
    k=(c[1].strip().strip('`'),c[2].strip())
    if k in P: c[p]=' '+cell(P[k])+' '; c[o]=' '+cell(O[k])+' '; n+=1
    if k in S: c[s]=' '+cell(S[k])+' '
    if k in P and k in S: r=st.median(x[1] for x in P[k])/st.median(x[1] for x in S[k]); c[q]=' '+('**%.2f**' if r>1.2 else '%.2f')%r+' '
    t[i]='|'.join(c)
open(R,'w').write('\n'.join(t)); print(n,'rows')
