# What the slow state of the loop is: python3 slowstate.py <runs> . Long runs, counted every 10 ms, with the other thread of the core looked at.
import json,re,statistics as st,subprocess,sys
import place
place.N=60000; T=int(sys.argv[1]); P=[('139',20),('leave',20),('ahead',20),('139',0),('leave',0),('ahead',0)]; F={x:place.make(*x) for x in P}
G=['instructions','ex_ret_brn_misp','de_dis_uops_from_decoder.decoder_dispatched','de_dis_uop_queue_empty_di0','de_dis_dispatch_token_stalls0.retire_token_stall'],['instructions','ex_ret_brn_misp','l1-dcache-load-misses','ls_l1_d_tlb_miss.all','de_dis_dispatch_token_stalls1.int_phy_reg_file_token_stall']
def busy():
    v=list(map(int,[l for l in open('/proc/stat') if l.startswith('cpu3 ')][0].split()[1:9])); return sum(v)-v[3]-v[4]
subprocess.run(['taskset','-c','2','timeout','5','sh','-c','while :; do :; done']); A=[]
for t in range(T):
    for x in P:
        b=busy(); g=G[t%2]
        q=subprocess.run(['perf','stat','-I','10','-x,','-e',','.join(e+':u' for e in ['cycles']+g),'taskset','-c','2',F[x]],capture_output=True,text=True); I={}
        for l in q.stderr.splitlines():
            f=l.split(',')
            if len(f)>4 and re.match(r'[0-9.]+$',f[1].strip()): I.setdefault(f[0].strip(),{})[f[3].split(':')[0]]=float(f[1])
        A.append((x,t,busy()-b,[v for v in I.values() if v.get('instructions',0)>1e6]))
n=s=0
for x in P:
    c=[v['cycles']/v['instructions'] for y,t,b,I in A if y==x for v in I]; m=st.median(c); h=sum(r>1.2*m for r in c); print(x,'parts',len(c),'median %.3f cycles an instruction, 99%% %.3f, most %.3f'%(m,sorted(c)[len(c)*99//100],max(c)),'slower by a fifth: %d'%h)
    for y,t,b,I in A:
        if y!=x: continue
        z=[v for v in I if v['cycles']/v['instructions']>1.2*m]
        if z: print('   run',t,'other thread busy',b,'ticks; course',' '.join('%.2f'%(v['cycles']/v['instructions']) for v in I)[:330]); w=max(z,key=lambda v:v['cycles']/v['instructions']); o=min(I,key=lambda v:v['cycles']/v['instructions']); print('      slow',{k[-28:]:round(e/w['instructions'],4) for k,e in w.items()},'\n      good',{k[-28:]:round(e/o['instructions'],4) for k,e in o.items()})
json.dump(A,open(place.D+'slowstate.json','w'))
