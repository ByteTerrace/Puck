import os,time,glob,multiprocessing as mp
def rd(p):
    try: return int(open(p).read())
    except Exception: return -1
mp=mp.get_context('fork')
hw={open(h+'/name').read().strip():h for h in glob.glob('/sys/class/hwmon/*')}
def work(cpu,secs,cnt):
    os.sched_setaffinity(0,{cpu}); end=time.time()+secs
    while time.time()<end:
        x=0
        for i in range(200000): x=(x*31+i)&0xffffffff
        cnt.value+=1
def phase(name,cpus,secs=60):
    cs=[mp.Value('q',0,lock=False) for _ in cpus]
    ps=[mp.Process(target=work,args=(c,secs,v)) for c,v in zip(cpus,cs)]
    print('==',name,'at rest Tctl %.1f'%(rd(hw['k10temp']+'/temp1_input')/1000),flush=True)
    for p in ps:p.start()
    last=0;t=time.time()
    for k in range(secs//5):
        fr=[]
        while time.time()<t+5*(k+1)-.05:
            fr+=[rd(f'/sys/devices/system/cpu/cpu{c}/cpufreq/scaling_cur_freq')/1000 for c in cpus]; time.sleep(.5)
        now=sum(c.value for c in cs)
        print('%2ds MHz min %.0f mean %.0f max %.0f | rounds %d | Tctl %.1f fan %d W %.1f'%(5*(k+1),min(fr),sum(fr)/len(fr),max(fr),now-last,rd(hw['k10temp']+'/temp1_input')/1000,rd(hw['steamdeck_hwmon']+'/fan1_input'),rd(hw['amdgpu']+'/power1_average')/1e6),flush=True); last=now
    for p in ps:p.join()
phase('one core (thread 2)',[2]); time.sleep(20); phase('all, 8 threads',list(range(8)))
time.sleep(20); print('20 s after: Tctl %.1f fan %d'%(rd(hw['k10temp']+'/temp1_input')/1000,rd(hw['steamdeck_hwmon']+'/fan1_input')))
