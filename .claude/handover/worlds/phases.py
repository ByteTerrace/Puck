import subprocess,sys,collections
S='/home/deck/Source/Puck/out/bench/suite/'
ev=['cycles:u','instructions:u','branches:u','branch-misses:u','L1-dcache-load-misses:u','l2_cache_req_stat.dc_access_in_l2:u','dTLB-load-misses:u','page-faults:u']
import re,os
for row in sys.argv[1].split(','):
  for p in sys.argv[2].split(','):
    r=subprocess.run(['taskset','-c','4','perf','stat','-x',';','-I','100','-e',','.join(ev),S+p if '/' not in p else p,'--only',row],capture_output=True,text=True)
    T=collections.OrderedDict()
    for l in r.stderr.splitlines():
        c=l.split(';')
        if len(c)>3:
            try: T.setdefault(float(c[0]),{})[c[3]]=float(c[1])
            except ValueError: T.setdefault(float(c[0]),{})[c[3]]=None
    print('##',row,p,'|',r.stdout.replace('\n',' ; '))
    # intervals grouped: consecutive ones whose cycles/instruction agree within 6 %
    g=[]
    for t,v in T.items():
        i,c=v.get('instructions:u'),v.get('cycles:u')
        if not i or not c: continue
        q=c/i
        if g and abs(g[-1][1]/g[-1][0]/q-1)<.06: 
            g[-1][0]+=i; g[-1][1]+=c; g[-1][2]+=1
            for e in ev: g[-1][3][e]=g[-1][3].get(e,0)+(v.get(e) or 0)
        else: g.append([i,c,1,{e:(v.get(e) or 0) for e in ev},t])
    for i,c,n,d,t in g:
        if n>=6: print('  from %.1f s, %d x 100 ms: cpi %.3f ghz %.2f | per 1000 ins: '%(t,n,c/i,c/n/1e8)+' '.join('%s %.2f'%(e.split(':')[0][:22],1000*d[e]/i) for e in ev[2:]))
