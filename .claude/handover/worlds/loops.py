import os,re,subprocess,sys,time,json,struct,signal,statistics as st
R='/home/deck/Source/Puck/.worktrees/'; C='/home/deck/Source/Puck/out/bench/loops/'; os.makedirs(C,exist_ok=True)
pat=re.compile(rb'\x4c\x8d\x05(....)\xff\x15(....)',re.S)
def cmd(v,w,n,out='o',src='l94'): return ['setarch','-R',R+v+'/bootstrap/seed/puckc','run','worlds/'+w,'--fresh','--ticks',str(n),'--seed','7','--out',C+out]
def env(cores):
    e={k:x for k,x in os.environ.items() if not k.startswith('PUCK_')}
    if cores: e['PUCK_CORES']=str(cores)
    return e
turn=[0]
def sites(v,w,cores,pre=()):
    # maps the process while it ticks and finds: lea r8,[steps]; call [split]
    p=subprocess.Popen(list(pre)+cmd(v,w,200000000,'s%d'%turn[0]),stdout=open(C+'sites.txt','w'),stderr=subprocess.STDOUT,cwd=R+'l94',env=env(cores))
    try:
        time.sleep(3); pid=p.pid; found=[]
        if p.poll() is not None: raise SystemExit(w+' ended: '+open(C+'sites.txt').read()[-600:])
        for d in os.listdir('/proc'):
            if d.isdigit():
                try:
                    if int(open('/proc/'+d+'/stat').read().rsplit(')',1)[1].split()[1])==p.pid: pid=int(d)
                except OSError: pass
        m=open('/proc/%d/mem'%pid,'rb',0)
        for l in open('/proc/%d/maps'%pid):
            f=l.split()
            if 'x' not in f[1] or (len(f)>5 and ('puckc' in f[5] or '.so' in f[5] or f[5].startswith('[v'))): continue
            a,b=[int(x,16) for x in f[0].split('-')]
            m.seek(a); t=m.read(b-a)
            for k in pat.finditer(t):
                i=k.start(); steps=a+i+7+struct.unpack('<i',k[1])[0]
                q=t[max(0,i-24):i]; to=re.search(rb'\xba(....)',q,re.S); gr=re.search(rb'\xb9(....)(?:$|[^\xb9])',q,re.S)
                if not a<=steps<b: continue
                e=t.find(b'\xcc',steps-a); 
                found.append(dict(lea=a+i,call=a+i+7,ret=a+i+13,steps=steps,to=struct.unpack('<I',to[1])[0] if to else None,grain=struct.unpack('<I',gr[1])[0] if gr else None,head=t[steps-a:steps-a+16].hex()))
        return found
    finally:
        turn[0]+=1
        p.send_signal(signal.SIGKILL); p.wait()
if __name__=='__main__':
    for w in ('wilds','ambertide','millipede','nightshift','cells','court','marks','slice'):
        a=sites('l94',w,1); b=sites('l94',w,None)
        print(w,'same addresses' if [x['call'] for x in a]==[x['call'] for x in b]==[x['call'] for x in sites('l94',w,1)] else 'MOVED')
        for x in b: print('  ',{k:(hex(v) if k in('call','steps') else v) for k,v in x.items() if k not in('lea','ret')})
