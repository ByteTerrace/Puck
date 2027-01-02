# gauw.py <folder of gau.sh run with [one]> [most]: where the words of the port and the original differ: tick, screen, part, pane and word
import sys,itertools
d=sys.argv[1]; most=int(sys.argv[2]) if len(sys.argv)>2 else 20
def read(p):
    where=[]; out=[]; tick=scr=item='?'; k=0; part=0
    for l in open(p,errors='replace'):
        l=l.rstrip('\n'); w=l.split()
        if not w: part=part; continue
        if len(w)==2 and w[0].isdigit() and w[1].isdigit(): tick=w[1]
        elif w[0]=='screen': scr=w[1]; part=0; item='-'; k=0
        elif w[0] in('drawn','panes','after') and len(w)>1: part+=1; item='-'; k=0
        elif w[0] in('pane','corners','after','material'): item=' '.join(w); k=0; n=item
        elif w[0] in('noise','sound','effect','ends','blip','noon','pollution'): scr='asks'; item=w[0]; k=0; out.append(((tick,scr,0,item,0),' '.join(w[1:]))); continue
        out.append(((tick,scr,part,item,k),l)); k+=1
    return out
a,b=read(d+'/l'),read(d+'/r'); n=0; seen=set()
for x,y in itertools.zip_longest(a,b):
    if x!=y:
        if x and y and x[0]==y[0]:
            if x[1].startswith((' drawn',' panes',' after')) or x[0][1]!='asks' and len(x[1])!=8: continue
        print('port',x,'original',y); n+=1
        if n>=most or not(x and y and x[0]==y[0]): break
