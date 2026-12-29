# The slow state again: the branch buffers, the op cache, the idle states of the other thread, and how often it comes at each place: python3 slowstate2.py <runs>
import json,re,statistics as st,subprocess,sys
import place
place.N=40000; T=int(sys.argv[1]); P=[(k,o) for o in (0,5,8,12,16,20,24,28,32,36,40,44,48,52,56,60) for k in ('leave','threejumps','direct','behind')]; F={x:place.make(*x) for x in P}
G=['instructions','bp_l1_btb_correct','bp_l2_btb_correct','bp_de_redirect','de_dis_uop_queue_empty_di0'],['instructions','de_dis_uops_from_decoder.opcache_dispatched','ic_fetch_stall.ic_stall_dq_empty','ic_fetch_stall.ic_stall_back_pressure','ic_fw32']
def idle(): return [int(open('/sys/devices/system/cpu/cpu3/cpuidle/state%d/time'%i).read()) for i in range(NI)]
import os
NI=len([d for d in os.listdir('/sys/devices/system/cpu/cpu3/cpuidle') if d.startswith('state')]); print('idle states of thread 3',[open('/sys/devices/system/cpu/cpu3/cpuidle/state%d/name'%i).read().strip() for i in range(NI)])
def busy():
    v=list(map(int,[l for l in open('/proc/stat') if l.startswith('cpu3 ')][0].split()[1:9])); return sum(v)-v[3]-v[4]
subprocess.run(['taskset','-c','2','timeout','5','sh','-c','while :; do :; done']); A=[]
for t in range(T):
    for x in P:
        b=busy(); g=G[t%2]; i0=idle()
        q=subprocess.run(['perf','stat','-I','10','-x,','-e',','.join(e+':u' for e in ['cycles']+g),'taskset','-c','2',F[x]],capture_output=True,text=True); I={}
        for l in q.stderr.splitlines():
            f=l.split(',')
            if len(f)>4 and re.match(r'[0-9.]+$',f[1].strip()): I.setdefault(f[0].strip(),{})[f[3].split(':')[0]]=float(f[1])
        A.append((x,t,[busy()-b]+[q-p for p,q in zip(i0,idle())],[v for v in I.values() if v.get('instructions',0)>1e6 and 'cycles' in v]))
json.dump(A,open(place.D+'slowstate3.json','w'))
n=s=0
for x in P:
    c=[v['cycles']/v['instructions'] for y,t,b,I in A if y==x for v in I]; m=st.median(c); h=sum(r>1.6*m for r in c); print(x,'parts',len(c),'median %.3f cycles an instruction, 99%% %.3f, most %.3f'%(m,sorted(c)[len(c)*99//100],max(c)),'parts at half speed: %d'%h)
    for y,t,b,I in A:
        if y!=x: continue
        z=[v for v in I if v['cycles']/v['instructions']>1.6*m]
        if z: print('   run',t,'other thread busy',b,'; course',' '.join('%.2f'%(v['cycles']/v['instructions']) for v in I)[:330]); w=max(z,key=lambda v:v['cycles']/v['instructions']); o=min(I,key=lambda v:v['cycles']/v['instructions']); print('      slow',{k[-28:]:round(e/w['instructions'],4) for k,e in w.items()},'\n      good',{k[-28:]:round(e/o['instructions'],4) for k,e in o.items()})
