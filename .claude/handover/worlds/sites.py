# The split loops in the images of the worlds that are given, from the memory of a run: python3 sites.py <puckc> <sources> <out folder> <world>...
import glob,json,os,re,signal,struct,subprocess,sys,time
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
    q=subprocess.Popen([P,'run','worlds/'+w,'--fresh','--headless','--no-gamepads','--seed','7','--cores','1','--out',C+'/'+w],stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,cwd=W)
    found=[]; until=time.time()+60
    while time.time()<until:
        time.sleep(0.5)
        try:
            if any(x[4].endswith('/puck') for p in kids(q.pid) for x in maps(p)): break
        except OSError: pass
    time.sleep(1.5)
    for p in sorted(kids(q.pid)):
        try: m=maps(p)
        except OSError: continue
        host=[x for x in m if x[4].endswith('/puck')]
        if not host: continue
        sym=[l.split()[0] for l in subprocess.run(['nm',host[0][4]],capture_output=True,text=True).stdout.splitlines() if l.endswith(' Team.split')]
        if not sym: continue
        want=struct.pack('<Q',min(x[0]-x[3] for x in host)+int(sym[0],16))
        mem=open('/proc/%d/mem'%p,'rb'); slots=set(); code=[]
        for s,e,f,o,n in m:
            if n.startswith('[v') or 'r' not in f or e-s>1<<28: continue
            try: mem.seek(s); d=mem.read(e-s)
            except OSError: continue
            if 'x' in f:
                if not n.endswith('.so') and not n.endswith('/puck'): code.append((s,d,n))
            i=d.find(want)
            while i>=0: slots.add(s+i); i=d.find(want,i+1)
        for s,d,n in code:
            for x in re.finditer(rb'\xff\x15(....)',d,re.S):
                if s+x.end()+struct.unpack('<i',x[1])[0] not in slots: continue
                a=x.start(); grain=body=None
                for b in range(a-1,max(a-160,0),-1): # the last mov ecx, number and lea r8, [rip + body] in front of the call
                    if grain is None and d[b]==0xb9 and d[b-1]!=0x41: grain=struct.unpack('<I',d[b+1:b+5])[0]
                    if body is None and d[b:b+3]==b'\x4c\x8d\x05': body=b+7+struct.unpack('<i',d[b+3:b+7])[0]
                found.append(dict(p=p,image=hex(s),call=hex(a),grain=grain,body=hex(body) if body is not None else None,start=d[body:body+48].hex() if body else None))
        print(w,p,'slots',len(slots),'code',[(hex(s),len(d),n[-30:]) for s,d,n in code],flush=True)
    q.send_signal(signal.SIGINT)
    try: q.wait(20)
    except subprocess.TimeoutExpired: q.terminate(); q.wait()
    out[w]=found; print(w,'exit',q.returncode,len(found),'split loops',[(x['call'],x['grain'],x['body']) for x in found],flush=True)
json.dump(out,open(C+'/sites.json','w'))
