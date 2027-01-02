# cover.py <first seed> <count> <cave,cave or Kind,Kind> [copies]: what the original does in fresh plays, by how often a state begins (Pikmin, captains, each kind of enemy)
import sys,random,subprocess,os,collections as K
P=os.path.dirname(os.path.dirname(os.path.realpath(__file__))); a=sys.argv; caves=[x if x.endswith('.txt') else f'one_{x}.txt' for x in a[3].split(',')]; copies=(a[4] if len(a)>4 else 'zoo20,zoo21,zoo22,zoo23').split(','); seen=K.defaultdict(K.Counter)
def states(s):
    r=random.Random(s); f=r.randrange(3); t=r.choice([1000,1500,2000,2500]); c=[0]*5
    for _ in range(r.choice([5,20,40,70,100])): c[r.randrange(5)]+=1
    if r.random()<.3: n=sum(c); c=[0]*5; c[r.randrange(5)]=n
    p=subprocess.Popen([f'{P}/out/outing/outing','record',f'{P}/out/{copies[s%len(copies)]}.iso',caves[r.randrange(len(caves))],str(f),str(s),*map(str,c),str(t)],stdout=subprocess.PIPE,stderr=subprocess.DEVNULL); last={}
    for l in p.stdout:
        w=l[:400].replace(b'\0',b'').split(b' ')
        if w[0]==b'pikmin': k,v,g=('p',w[1]),int(w[12],16),'pikmin'
        elif w[0]==b'captain': k,v,g=('c',w[1]),int(w[12],16),'captain'
        elif w[0]==b'foe' and w[2]!=b'0': k,v,g=('f',w[1]),int(w[13],16),'foe %d'%int(w[2],16)
        else: continue
        if last.get(k)!=(g,v): seen[g][v]+=1; last[k]=(g,v)
    p.wait()
for s in range(int(a[1]),int(a[1])+int(a[2])): states(s)
for g in sorted(seen): print(g,' '.join(f'{v}:{n}' for v,n in sorted(seen[g].items())))
