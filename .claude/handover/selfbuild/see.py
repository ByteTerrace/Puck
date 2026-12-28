
import glob,math,sys
d,a,b=sys.argv[1:4]; R={};D={}
for f in glob.glob(d+'/*.txt'):
    n=f.split('/')[-1].split('+')[0]
    for l in open(f):
        p=l.split()
        if len(p)==5: k=p[0]+' '+p[1]; R.setdefault(k,{}).setdefault(n,[]).append(float(p[2])); D.setdefault(k,set()).add(p[4])
E=open(d+'/exits').read().split('\n')[:-1]; C=[int(l.split()[1])/1e6 for l in open(d+'/clock')]
print(d,'rows',len(R),'digest trouble',[k for k in D if len(D[k])>1],'exits',sum(x.endswith('exit 0') for x in E),'of',len(E),'clock %.2f..%.2f'%(min(C),max(C)),'runs a cell',set(len(v) for r in R.values() for v in r.values()))
R={k:r for k,r in R.items() if 'upper-'+a in r and 'upper-'+b in r}
allr=len(sys.argv)>4
for i in ('upper','baseline'):
    q=[sorted(R[k][i+'-'+b])[len(R[k][i+'-'+b])//2]/sorted(R[k][i+'-'+a])[len(R[k][i+'-'+a])//2] for k in R]; print('==',i,'geo mean of medians',round(math.exp(sum(map(math.log,q))/len(q)),4))
    for k in R:
        x,y=sorted(R[k][i+'-'+a]),sorted(R[k][i+'-'+b]); r=y[len(y)//2]/x[len(x)//2]; c=y[0]>x[-1] or y[-1]<x[0]
        if allr or (abs(r-1)>.01 and c) or abs(r-1)>.02: print('  %-24s x%.3f %s  %s -> %s'%(k,r,'CLEAR' if c else 'overlap',x,y))
