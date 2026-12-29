# How often does Light.whiles fall into the slow state? python3 states.py <runs> . Each run is a new process of N calls; both shapes and "ahead" at four places, in turn.
import json,statistics as st,subprocess,sys
import place
place.N=3000; T=int(sys.argv[1]); O=(0,5,20,45); P=[(k,o) for o in O for k in place.KINDS]; F={x:place.make(*x) for x in P}; R={x:[] for x in P}
subprocess.run(['taskset','-c','2','timeout','5','sh','-c','while :; do :; done'])
for t in range(T):
    for x in P: R[x].append(place.cycles(F[x])[:2])
for k in place.KINDS:
    for o in O:
        c=[r[0] for r in R[k,o]]; m=st.median(c); s=[r for r in R[k,o] if r[0]>m*1.15]
        print('%-6s %2d median %.2f least %.2f most %.2f | slower by 15%%: %d of %d'%(k,o,m,min(c),max(c),len(s),T),' '.join('%.2f/w%.0f'%r for r in sorted(s)[-6:]))
json.dump({'%s %d'%x:v for x,v in R.items()},open(place.D+'states.json','w'))
