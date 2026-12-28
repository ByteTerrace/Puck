import subprocess,sys,time,os,json,collections,re
O='/home/deck/Source/Puck/out/bench/l89/pop/'; os.makedirs(O,exist_ok=True)
PROG='/home/deck/Source/Puck/.worktrees/rivals-deck/out/rivals/suite-89'; ROUNDS=int(sys.argv[1])

P=1000003
E={'cycles':('cpu/cycles,period=%d/u',P),'ex_ret_instr':('cpu/ex_ret_instr,period=%d/u',P)}
SETS={'A':[('ls_stlf',200003),('ls_bad_status2.stli_other',10007),('ex_ret_brn_misp',10007)],
'B':[('ls_dispatch.ld_dispatch',500009),('ls_dispatch.store_dispatch',200003),('ls_dispatch.ld_st_dispatch',50021)],
'C':[('ex_ret_brn_resync',1009),('ex_ret_cops',P),('de_dis_dispatch_token_stalls1.load_queue_token_stall',500009)],
'D':[('de_dis_dispatch_token_stalls0.retire_token_stall',500009),('de_dis_dispatch_token_stalls1.int_sched_misc_token_stall',500009),('de_dis_dispatch_token_stalls1.store_queue_token_stall',500009)]}
def ev(x): return ','.join(x)
for r in range(1,ROUNDS+1):
  for s,more in SETS.items():
    e=[('cycles',P),('ex_ret_instr',P)]+more
    for kind in ('record','stat'):
      time.sleep(2); tag=O+f'{kind}-{s}{r}'
      if kind=='record': cmd=['perf','record','-q','-k','CLOCK_MONOTONIC','-o',tag+'.data']+sum([['-e',f'cpu/{n},period={p}/u'] for n,p in e],[])
      else: cmd=['perf','stat','-I','100','-x',';','-o',tag+'.stat']+sum([['-e',n+':u'] for n,_ in e],[])
      q=subprocess.Popen(cmd+['taskset','-c','2',PROG,'--only','list_pop'],stdout=subprocess.PIPE,stderr=open(tag+'.err','w'),text=True); marks=[]
      for l in q.stdout: marks.append((time.clock_gettime(time.CLOCK_MONOTONIC),l.strip()))
      q.wait(); json.dump(marks,open(tag+'.json','w')); print(kind,s,r,q.returncode,[' '.join(m[1].split()[1:4]) for m in marks],open(tag+'.err').read()[:300],flush=True)
