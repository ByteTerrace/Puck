import json,collections,sys
sys.argv=['x']; from graph import *
f=falls()&check
R='.worktrees/n-edit/out/rows/'
def anew(n):
    d=json.load(open(R+n+'.trace.json')); d=d['traceEvents'] if isinstance(d,dict) else d
    return {(e['cat'],e['name']) for e in d if e.get('cat') in('block','native') and not (e.get('args') or {}).get('kept')}
a=anew('texts-base-1')-anew('provider-base-1'); files={n.rsplit(':',1)[0] for c,n in a}
print('blocks whose code the edit changed:',len(a),'in',len(files),'files'); print('  ',sorted(files)[:40])
print('  of these among the 678:',len([x for x in files if at.get(x) in f]))
# greedy: which files, if they led nowhere near Texts, would spare most, one on top of the other
cut=set(); base=len(f); cand=[n for n in back(T) if n!=T and path[n].startswith('src/std')]
print('greedy over library files, by taking away their own line to Texts (direct edge only):')
e=set(); direct=[n for n in cand if T in code[n]]; left=f
for i in range(10):
    b=max(direct,key=lambda n:len(left)-len(falls(cut=e|{(n,T)})&check)); g=falls(cut=e|{(b,T)})&check
    e.add((b,T)); print(f'   {len(left)-len(g):4} less, {len(g)} left: {path[b]}'); left=g; direct.remove(b)
allstd={(n,T) for n in cand if T in code[n]}; print('no library file led to Texts itself:',len(falls(cut=allstd)&check),'left;',len(allstd),'such files')
# by kind
k=collections.Counter(path[n].split('/')[1] if path[n].startswith('src/') else path[n].split('/')[0] for n in f); print('the 678 by folder:',k.most_common(14))
print('compiler files that name Texts in code:',len([n for n in f if path[n].startswith('src/compiler') and T in code[n]]),'of',len([n for n in f if path[n].startswith('src/compiler')]))
for s in('supplies','paths','bigwords'):
    n=next(x for x in cand if path[x].endswith('/'+s+'.puck')); print(s,'is led to by',len(back(n)&check),'; leads to Texts directly' if T in code[n] else '; by',[path[x] for x in code[n] if x in back(T)])
