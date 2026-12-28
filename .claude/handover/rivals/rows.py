# One group of rows of the suite by several of its programs in turn, on thread 2 of the Deck: python3 rows.py <out file> <turns> <start of a name> <name=program>...
import json,os,re,statistics as st,subprocess,sys,time
O,T,ONLY=sys.argv[1],int(sys.argv[2]),sys.argv[3]; P=dict(a.split('=') for a in sys.argv[4:]); D={b:{} for b in P}; G={}
for t in range(T):
    for b,p in P.items():
        time.sleep(1); q=subprocess.run(['taskset','-c','2',p,'--only',ONLY],capture_output=True,text=True)
        assert q.returncode==0,(b,q.stderr)
        for l in q.stdout.splitlines():
            w,s,a,m,d=l.split(); D[b].setdefault(w+' '+s,[]).append((float(a),float(m))); G.setdefault(w+' '+s,set()).add(d)
json.dump(D,open(O,'w'),indent=1); print('digests agree:',all(len(v)==1 for v in G.values()))
for k in G:
    for b in P:
        m=[x[1] for x in D[b][k]]; print(k,b,'least %.4f median %.4f'%(min(x[0] for x in D[b][k]),st.median(m)),'[%.4f-%.4f]'%(min(m),max(m)),m)
