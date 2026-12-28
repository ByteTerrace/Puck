# Rows of a series of rivals_puck.py: python3 suite3.py <folder> <base> <name>...; medians of three runs, spread, ratio to the base, digests compared
import sys,statistics as st
C=sys.argv[1]+'/'; names=sys.argv[2:]; D={}; G={}
for b in names:
    for t in (1,2,3):
        for l in open(C+'%s-%d.txt'%(b,t)):
            w,s,a,m,d=l.split(); D.setdefault((w,s),{}).setdefault(b,[]).append(float(m)); G.setdefault((w,s),set()).add(d)
print('digests agree' if all(len(v)==1 for v in G.values()) else [k for k in G if len(G[k])>1])
B=names[0]
for k,d in D.items():
    apart=[b for b in names[1:] if b in d and (min(d[b])>max(d[B]) or max(d[b])<min(d[B]))]
    print('%-26s'%' '.join(k),'  '.join('%s %.4g [%.4g-%.4g]%s'%(b,st.median(v),min(v),max(v),'' if b==B else ' x%.3f%s'%(st.median(v)/st.median(d[B]),'*' if b in apart else '')) for b,v in d.items()))
