# wilds on thread 4 by landings 134, 136 and 137: what the counters say, a tick
import os,re,subprocess,statistics as st,json
W='/home/deck/Source/Puck/.worktrees/'; N='/home/deck/Source/Puck/.worktrees/l136/out/bench/'; ENV={k:x for k,x in os.environ.items() if not k.startswith('PUCK_')}
G=[['ex_ret_brn_tkn','ex_ret_brn_misp','ex_ret_brn'],['ls_dispatch.ld_dispatch','ls_dispatch.store_dispatch','ls_stlf','ls_bad_status2.stli_other'],['de_no_dispatch_per_slot.no_ops_from_frontend','de_no_dispatch_per_slot.backend_stalls','de_src_op_disp.all','de_src_op_disp.decoder'],['L1-dcache-load-misses','ls_mab_alloc.load_store_allocations','ic_tag_hit_miss.instruction_cache_miss','op_cache_hit_miss.op_cache_miss']]
T=36000; R={}; vs=['l134','l136','l137']; H={}
for t in range(3):
  for g in G:
    for v in vs[t:]+vs[:t]:
        a=[W+v+'/bootstrap/seed/puckc','run','worlds/wilds','--fresh','--ticks',str(T),'--seed','7','--out',N+'wc-'+v,'--cores','1']
        q=subprocess.run(['perf','stat','-x,','-e',','.join(e+':u' for e in ['cycles','instructions']+g),'-o',N+'wc.txt','taskset','-c','4']+a,capture_output=True,text=True,cwd=W+v,env=ENV)
        o=q.stdout+q.stderr; m=re.search(r'instants took (\d+) ns each',o); H.setdefault(v,set()).add((q.returncode,tuple(re.findall(r'holds (\w+)',o)))); R.setdefault(v,{}).setdefault('ns',[]).append(int(m[1]))
        for l in open(N+'wc.txt'):
            f=l.split(',')
            if len(f)>3 and f[0].replace('.','').isdigit(): R[v].setdefault(f[2].replace(':u',''),[]).append(float(f[0])/T)
json.dump(R,open(N+'wildcount.json','w'),indent=1); print(H)
for e in R['l134']:
    a=st.median(R['l134'][e]); print('%-46s'%e,' | '.join('%s %.5g (%.5g..%.5g) x%.3f'%(v,st.median(R[v][e]),min(R[v][e]),max(R[v][e]),st.median(R[v][e])/a) for v in vs if e in R[v]))
