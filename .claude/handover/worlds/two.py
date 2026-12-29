# two compilers over the worlds of a cores.json: python3 two.py <cores.json> <a> <b>
import json,statistics as st,math,sys
R=json.load(open(sys.argv[1])); A,B=sys.argv[2:4]; WAY=sys.argv[4] if len(sys.argv)>4 else 'unpinned'; G=[]
for w,d in R.items():
    if w in('before','after'): continue
    f=lambda b,k:[(x['instant']-x['own'] if k=='node' else x[k])/1e3 for x in d[b+'-'+WAY]]
    a,b=f(A,'instant'),f(B,'instant'); r=st.median(b)/st.median(a); G.append(r); H=[json.dumps(x['hold']) for k in (A,B) for x in d[k+'-'+WAY]]
    print('%-12s %8.2f [%.2f-%.2f] -> %8.2f [%.2f-%.2f] x%.3f'%(w,st.median(a),min(a),max(a),st.median(b),min(b),max(b),r),'node %.2f -> %.2f'%(st.median(f(A,'node')),st.median(f(B,'node'))),'holds agree' if len(set(H))==1 and H[0]!='[]' else 'HOLDS DIFFER','PAST 5%' if abs(r-1)>.05 else '')
print('mean x%.3f'%math.exp(st.mean(map(math.log,G))),R['before'],R.get('after'))
