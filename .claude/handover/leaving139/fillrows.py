import statistics as st,glob,re
D='/home/deck/Source/Puck/.worktrees/l136/out/bench/fillhand/'; P=['upper-l139','upper-lleave','hand-as','hand-slot','hand-count','hand-both']; R={}; G={}
print('exits',{l.split()[-1] for l in open(D+'exits')})
for p in P:
    for f in glob.glob(D+p+'-*.txt'):
        for l in open(f):
            w=l.split()
            if len(w)==5: R.setdefault(w[1],{}).setdefault(p,[]).append(float(w[2])); G.setdefault(w[1],set()).add(w[4])
for n,r in R.items():
    print('map_insert',n,'digests',len(G[n])); a=st.median(r['upper-lleave'])
    for p in P: y=sorted(r[p]); q=len(y)//4; print('   %-13s n%d median %.3f, middle half %.3f..%.3f, all %.3f..%.3f, x%.4f of the branch'%(p,len(y),st.median(y),y[q],y[-1-q],y[0],y[-1],st.median(y)/a))
