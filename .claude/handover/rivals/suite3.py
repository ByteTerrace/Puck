# Rows of a series of rivals_puck.py: python3 suite3.py <folder> <base> <name>...; medians of the runs that are there, spread, ratio to the base, digests compared
import glob,sys,statistics as st
C=sys.argv[1]+'/'; names=sys.argv[2:]; D={}; G={}
for b in names:
    for p in sorted(glob.glob(C+b+'-[0-9].txt')):
        for l in open(p):
            w,s,a,m,d=l.split(); D.setdefault((w,s),{}).setdefault(b,[]).append(float(m)); G.setdefault((w,s),set()).add(d)
print('digests agree' if all(len(v)==1 for v in G.values()) else [k for k in G if len(G[k])>1])
B=names[0]
for k,d in D.items():
    if B not in d: print('%-26s'%' '.join(k),'not a row of',B); continue
    apart=[b for b in names[1:] if b in d and (min(d[b])>max(d[B]) or max(d[b])<min(d[B]))]
    print('%-26s'%' '.join(k),'  '.join('%s %.4g [%.4g-%.4g]%s'%(b,st.median(v),min(v),max(v),'' if b==B else ' x%.3f%s'%(st.median(v)/st.median(d[B]),'*' if b in apart else '')) for b,v in d.items()))
