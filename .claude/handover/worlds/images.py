# The code of the worlds as it lies in the memory of a run, one image for each mapping: python3 images.py <puckc> <sources> <out folder> <world>...
import glob,hashlib,json,os,re,signal,struct,subprocess,sys,time
P,W,C=[os.path.abspath(x) for x in sys.argv[1:4]]
def maps(p):
    r=[]
    for l in open('/proc/%d/maps'%p):
        a=l.split(); s,e=[int(x,16) for x in a[0].split('-')]; r.append((s,e,a[1],int(a[2],16),a[5] if len(a)>5 else ''))
    return r
def kids(root):
    up={}
    for p in glob.glob('/proc/[0-9]*/stat'):
        try: s=open(p).read()
        except OSError: continue
        up[int(p.split('/')[2])]=int(s[s.rindex(')')+2:].split()[1])
    r={root}
    while True:
        m={p for p,q in up.items() if q in r}-r
        if not m: return r
        r|=m
out={}
for w in sys.argv[4:]:
    q=subprocess.Popen([P,'run','worlds/'+w,'--fresh','--headless','--no-gamepads','--seed','7','--out',C+'/'+w],stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,cwd=W)
    found={}; until=time.time()+60; host=None
    while time.time()<until and not host:
        time.sleep(0.5)
        for p in kids(q.pid):
            try: m=maps(p)
            except OSError: continue
            if any(x[4].endswith('/puck') for x in m): host=p
    time.sleep(2); m=maps(host); mem=open('/proc/%d/mem'%host,'rb')
    for s,e,f,o,n in m:
        if 'x' in f and not n.endswith(('.so','.so.6','.so.2')) and not n.startswith('['):
            mem.seek(s); d=mem.read(e-s); found[hashlib.sha256(d).hexdigest()[:16]]=(len(d),n.split('/')[-1]); open(C+'/'+w+'-'+hashlib.sha256(d).hexdigest()[:16]+'.bin','wb').write(d)
    q.send_signal(signal.SIGINT)
    try: q.wait(20)
    except subprocess.TimeoutExpired: q.terminate(); q.wait()
    out[w]=found
json.dump(out,open(C+'/images.json','w'))
