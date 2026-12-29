# landings that make themselves, and 136 that makes the sources of 137, in turn
import json,sys,statistics as st
sys.argv=['x','l137','seed137']
import seedruns as s
W='/home/deck/Source/Puck/.worktrees/'
P={'134':('l134','l134'),'136':('l136','l136'),'136of137':('l136','l137'),'137':('l137','l137')}
def run(v,mode):
    c,t=P[v]; s.T=W+t; s.P={v:W+c+'/bootstrap/seed/puckc'}; return s.run(v,mode)
R={}; V=list(P)
for mode in ('one','all'):
    R[mode]={v:[] for v in V}
    if mode=='all': [run(v,mode) for v in V]
    for t in range(3):
        for v in V[t:]+V[:t]:
            R[mode][v].append(run(v,mode)); json.dump(R,open(s.C+'times.json','w'),indent=1)
    print('==',mode)
    for v in V:
        x=R[mode][v]; print('  ',v,'codes',{q['code'] for q in x},'made',{tuple(q['made']) for q in x},'ghz',[round(q['ghz'],2) for q in x])
        for k in ('wall','cpu','peak_mib'):
            b=sorted(q[k] for q in x); a=st.median(q[k] for q in R[mode]['136']); print('      %-8s %.5g (%.5g..%.5g) x%.4f of 136'%(k,st.median(b),b[0],b[-1],st.median(b)/a),flush=True)
print('seed137 done')
