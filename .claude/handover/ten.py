import sys,re,statistics as st
rows={}
for l in open(sys.argv[1]):
    k,v=l.split(); rows.setdefault(k,[]).append(float(v))
for k,v in rows.items():
    m=st.median(v); print('%-14s n %d least %g median %g most %g | spread (most-least)/median %.2f%% | sd %.2f%% | in order %s'%(k,len(v),min(v),m,max(v),(max(v)-min(v))/m*100,st.stdev(v)/m*100,' '.join('%g'%x for x in v)))
