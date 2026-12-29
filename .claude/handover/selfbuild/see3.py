# the suite by two landings beside its rivals: python3 see3.py <folder> <old> <new> <rivals folder>
import glob,math,sys,statistics as st
d,a,b,t=sys.argv[1:5]; R={}; D={}
def rd(f):
    n=f.split('/')[-1].split('+')[0]
    for l in open(f):
        p=l.split()
        if len(p)==5: k=p[0]+' '+p[1]; R.setdefault(k,{}).setdefault(n,[]).append(float(p[2])); D.setdefault(k,{}).setdefault(p[4],set()).add(n)
for x in (d,t):
    for f in glob.glob(x+'/*.txt'): rd(f)
    print(x,'exits',{l.split()[-1] for l in open(x+'/exits')},'clock',min(int(l.split()[1]) for l in open(x+'/clock')),max(int(l.split()[1]) for l in open(x+'/clock')))
print('digests that differ',{k:v for k,v in D.items() if len(v)>1})
for k,r in R.items():
    o=['%-26s'%k]
    for i in ('upper','baseline'):
        x,y=sorted(r.get(i+'-'+a,[])),sorted(r.get(i+'-'+b,[]))
        if x and y: o.append('%s %.4g(%.4g..%.4g)>%.4g(%.4g..%.4g) x%.3f%s'%(i[0],st.median(x),x[0],x[-1],st.median(y),y[0],y[-1],st.median(y)/st.median(x),' C' if y[0]>x[-1] or y[-1]<x[0] else ''))
        else: o.append(i[0]+' -')
    o.append(' '.join('%s %.4g'%(n,st.median(r[n])) for n in ('cpp','csharp','aot') if n in r)); print(' | '.join(o))
for i in ('upper','baseline'):
    q=[st.median(r[i+'-'+b])/st.median(r[i+'-'+a]) for r in R.values() if i+'-'+a in r and i+'-'+b in r]; print(i,'geo',len(q),math.exp(sum(map(math.log,q))/len(q)))
