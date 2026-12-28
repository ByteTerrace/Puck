
import glob,math,sys
d=sys.argv[1]; vs=sys.argv[2].split(','); mode=sys.argv[3]; R={};D={}
for f in glob.glob(d+'/*.txt'):
    n=f.split('/')[-1].split('+')[0]
    for l in open(f):
        p=l.split()
        if len(p)==5: k=p[0]+' '+p[1]; R.setdefault(k,{}).setdefault(n,[]).append(float(p[2])); D.setdefault(k,set()).add(p[4])
E=open(d+'/exits').read().split('\n')[:-1]; C=[int(l.split()[1])/1e6 for l in open(d+'/clock')]
print(d,'rows',len(R),'digest trouble',[k for k in D if len(D[k])>1],'exits',sum(x.endswith('exit 0') for x in E),'of',len(E),'clock %.2f..%.2f'%(min(C),max(C)),'runs a cell',set(len(v) for r in R.values() for v in r.values()))
md=lambda x:sorted(x)[len(x)//2]
for i in ('upper','baseline'):
    b=i+'-'+vs[0]; print('==',i,'geo mean of medians',{v:round(math.exp(sum(math.log(md(R[k][i+'-'+v])/md(R[k][b])) for k in R)/len(R)),4) for v in vs[1:]})
    for k in R:
        x=sorted(R[k][b]); o=[]; hot=False
        for v in vs[1:]:
            y=sorted(R[k][i+'-'+v]); r=md(y)/md(x); c=y[0]>x[-1] or y[-1]<x[0]; hot|=(abs(r-1)>.01 and c) or abs(r-1)>.02
            o.append('%s %.5g (%.5g..%.5g) x%.3f%s'%(v,md(y),y[0],y[-1],r,'*' if c else ''))
        if mode=='all' or hot: print('  %-22s %s %.5g (%.5g..%.5g) | %s'%(k,vs[0],md(x),x[0],x[-1],' | '.join(o)))
