import collections
G='.worktrees/n-edit/out/graph/texts.txt'
path={};how={};code=collections.defaultdict(set);tests=collections.defaultdict(set);links=collections.defaultdict(set);relied=set();setby=set()
for l in open(G,errors='replace'):
    if not l.startswith('graph: '): continue
    w=l.split()
    if w[1]=='source': path[int(w[2])]=w[4]; how[int(w[2])]=w[3]
    elif w[1]=='code': code[int(w[2])].add(int(w[3]))
    elif w[1]=='tests': tests[int(w[2])].add(int(w[3]))
    elif w[1]=='links': links[int(w[2])].add(int(w[3]))
    elif w[1]=='relied': relied.add(int(w[2]))
    elif w[1]=='setby': setby.add(int(w[2]))
at={p:k for k,p in path.items()}
def find(s): return next(k for p,k in at.items() if p.endswith(s))
T=find('src/std/text/texts.puck')
def back(target,cut=(),cutnodes=()):
    rev=collections.defaultdict(set)
    for a in code:
        for b in code[a]:
            if (a,b) not in cut and a not in cutnodes: rev[b].add(a)
    seen={target}; q=[target]
    while q:
        x=q.pop()
        for y in rev[x]:
            if y not in seen: seen.add(y); q.append(y)
    return seen
check={k for k in how if how[k]=='check'}
def falls(cut=(),cutnodes=()):
    lead=back(T,cut,cutnodes)
    if (relied|setby)&lead: return set(path)
    return {k for k in path if k in lead or tests[k]&lead}
if __name__=='__main__':
    f=falls(); print('sources',len(path),'checked',len(check),'graph says',len(f),'graph not checked',len(f-check),'checked not in graph',len(check-f))
    print(' extra:',[path[k] for k in list(f-check)[:6]],[path[k] for k in list(check-f)[:6]])
    lead=back(T); print('by code',len(lead&check),'by tests alone',len((f-lead)&check))
    d=[k for k in check if T in code[k]]; print('name Texts in code:',len(d),'; in tests alone:',len([k for k in check if T in tests[k] and T not in code[k]]))
    direct=set(d)|{k for k in check if T in tests[k]}|{T}; print('only by way of others:',len(check-direct))
    # what each node accounts for: falls that go when its own edges out are cut (the node still falls or not)
    r=[]
    for n in lead:
        if n==T: continue
        g=falls(cutnodes=(n,)); r.append((len(f-g),path[n]))
    r.sort(reverse=True); print('nodes whose way out is the only way to Texts:'); [print('  ',a,b) for a,b in r[:25]]
    e=[]
    for a in lead:
        for b in code[a]:
            if b in lead: e.append((a,b))
    best=sorted(((len(f-falls(cut=((a,b),))),path[a],path[b]) for a,b in e if a in {find(x[1]) for x in r[:60]}),reverse=True); print('single edges:'); [print('  ',*x) for x in best[:20]]
