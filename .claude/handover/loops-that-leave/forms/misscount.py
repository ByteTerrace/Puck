# events a call of Maps.place_of in the last map (2,097,152 entries) of map_miss: python3 misscount.py <out> <runs> <name=program>...
import collections,os,subprocess,sys,statistics as st
out,runs=sys.argv[1],int(sys.argv[2]); os.makedirs(out,exist_ok=True)
E=[('cycles:u',200003),('instructions:u',200003),('r00c8:u',20011),('r00c3:u',20011),('r00c4:u',40009),('r00c2:u',40009)]
N=['cycles','instructions','returns','wrong','taken','branches']
R=collections.defaultdict(list)
for t in range(runs):
    for a in sys.argv[3:]:
        n,p=a.split('=',1); f=f'{out}/{n}.data'
        q=subprocess.run(['taskset','-c','2','perf','record','-q','-o',f]+sum([['-e',e+f'/period={c}/' if 0 else e,'-c',str(c)] for e,c in E],[])+['--',p,'--only','map_miss'],capture_output=True,text=True)
        row=[l for l in q.stdout.splitlines() if 'map_miss 2097152' in l]
        if q.returncode or not row: print(n,q.returncode,q.stderr[-400:]); continue
        S=[]
        for l in subprocess.run(['perf','script','-i',f,'-F','time,event,ip,sym'],capture_output=True,text=True).stdout.splitlines():
            w=l.split()
            if 'Maps.place_of' in l: S.append((float(w[0].rstrip(':')),w[1].rstrip(':')))
        S.sort(); cut=0
        for i in range(1,len(S)):
            if S[i][0]-S[i-1][0]>0.15: cut=i
        C=collections.Counter(e for _,e in S[cut:])
        k=dict(zip([e for e,_ in E],E)); T={}
        for (e,c),name in zip(E,N): T[name]=sum(v for x,v in C.items() if x.split(':')[0]==e.split(':')[0] or x==e)*c
        r=T['returns'] or 1; d={x:T[x]/r for x in N}; d['ns']=float(row[0].split()[3]); d['seconds']=S[-1][0]-S[cut][0]; R[n].append(d)
for n,r in R.items(): print('%-4s'%n,' '.join('%s %.3f [%.3f-%.3f]'%(k,st.median(x[k] for x in r),min(x[k] for x in r),max(x[k] for x in r)) for k in r[0]))
