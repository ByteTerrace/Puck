import subprocess,glob,json,collections,sys,statistics as st
O='/home/deck/Source/Puck/out/bench/l89/pop/'
LOW=int(sys.argv[1],16); H=collections.Counter()
tot=collections.defaultdict(lambda:collections.defaultdict(float)); T=collections.Counter()
for f in sorted(glob.glob(O+'record-*.data')):
  m=json.load(open(f[:-5]+'.json')); b=collections.defaultdict(lambda:collections.defaultdict(float))
  p=subprocess.run(['perf','script','-i',f,'--show-mmap-events','-F','time,period,event,ip'],capture_output=True,text=True).stdout
  lo=None
  for l in p.splitlines():
    if 'PERF_RECORD_MMAP' in l:
      if 'suite-89' in l and 'x' in l.split()[-2]:
        a=l.split('[')[1].split('(')[0]; off=int(l.split('@ ')[1].split()[0],16); lo=int(a,16)-off+LOW
      continue
    w=l.split()
    if len(w)<4 or lo is None or not lo<=int(w[3],16)<=lo+0x2f: continue
    t=float(w[0][:-1]); n=w[2].split('/')[1].split(',')[0] if '/' in w[2] else w[2].split(':')[0]
    k=next((i for i,x in enumerate(m) if t<x[0]),3)
    if k<3: b[(k,int(t*10))][n]+=int(w[1])
  for (k,_),c in b.items():
    turns=c['ex_ret_instr']/11
    if turns<5e6: continue
    cy=c['cycles']/turns; s='slow' if cy>7 else 'fast' if cy<4 else 'between'
    T[(k,s)]+=1; H[(['16KiB','1MiB','64MiB'][k],int(cy))]+=1; q=tot[(['16KiB','1MiB','64MiB'][k],s,f.split('record-')[1][0])]
    q['turns']+=turns; q['bins']+=1
    for n in c: q[n]+=c[n]
    for n in ('ls_stlf',): pass
for k in sorted(tot): q=tot[k]; print(*k,'bins',int(q['bins']),'turns %.0fM'%(q['turns']/1e6),{n:round(v/q['turns'],4) for n,v in q.items() if n not in('turns','bins')})
print('bins by whole cycles a turn',sorted(H.items()))
print('STAT, restore included')
tot=collections.defaultdict(lambda:collections.defaultdict(float))
for f in sorted(glob.glob(O+'stat-*.stat')):
  b=collections.defaultdict(dict)
  for l in open(f):
    w=l.strip().split(';')
    if len(w)<5 or l[0]=='#': continue
    try: b[float(w[0])][w[3].split(':')[0]]=(float(w[1]),w[5])
    except ValueError: b['bad'][w[3]]=w[1]
  if 'bad' in b: print(f,b.pop('bad'))
  for t,c in b.items():
    if 'ex_ret_instr' not in c or c['ex_ret_instr'][0]<1e7: continue
    cy=c['cycles'][0]/c['ex_ret_instr'][0]*11; s='slow' if cy>7 else 'fast' if cy<4 else 'between'; q=tot[(s,f.split('stat-')[1][0])]; q['turns']+=c['ex_ret_instr'][0]/11; q['bins']+=1
    for n in c: q[n]+=c[n][0]
    q['share']=min(q.get('share',100) or 100,float(c['cycles'][1]))
for k in sorted(tot): q=tot[k]; print(*k,'bins',int(q['bins']),'counter share',q['share'],{n:round(v/q['turns'],4) for n,v in q.items() if n not in('turns','bins','share')})
