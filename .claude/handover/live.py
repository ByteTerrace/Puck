import subprocess,time,threading,os,statistics as st,re,sys
O=os.getcwd()+'/out/anew'; F='worlds/shoal/shoal.puck'; src=open(F).read(); assert src.count('0.013 + n')==1
P={'old':os.getcwd()+'/bootstrap/seed/puckc-tools','new':O+'/bin/commands'}
def put(k): open(F,'w').write(src.replace('0.013 + n','0.013%02d + n'%k))
def say(l,x): print('%s: median %.3f s (%.3f to %.3f), %d turns'%(l,st.median(x),min(x),max(x),len(x)),flush=True)
k=10
try:
    for by,p in P.items():
        env=dict(os.environ,PUCK_CACHE_AT=O+'/live-cache-'+by); subprocess.run(['rm','-rf',O+'/live-cache-'+by])
        t=time.time(); subprocess.run([p,'check','worlds/shoal'],env=env,capture_output=True); print(by,'first check, empty cache: %.3f s'%(time.time()-t))
        t=time.time(); subprocess.run([p,'check','worlds/shoal'],env=env,capture_output=True); print(by,'check without a change: %.3f s'%(time.time()-t))
        c=[]
        for i in range(8):
            k+=1; put(k); t=time.time(); r=subprocess.run([p,'check','worlds/shoal'],env=env,capture_output=True,text=True); c.append(time.time()-t)
            if r.returncode: print('exit',r.returncode,(r.stdout+r.stderr)[-300:])
        say(by+' changed line to end of check',c)
        c=[]
        for i in range(5):
            k+=1; put(k); t=time.time(); r=subprocess.run([p,'run','worlds/shoal','--fresh','--ticks','1','--out',O+'/live-one-'+by],env=env,capture_output=True,text=True); c.append(time.time()-t)
        say(by+' changed line to the end of a new run of one tick',c)
        q=subprocess.Popen([p,'run','worlds/shoal','--headless','--fresh','--out',O+'/live-'+by],env=env,stdout=subprocess.PIPE,stderr=subprocess.STDOUT,text=True,bufsize=1)
        got=[]; threading.Thread(target=lambda:[got.append((time.time(),l)) for l in q.stdout],daemon=True).start()
        time.sleep(8); c=[]; first=None
        for i in range(8):
            k+=1; put(k); t=time.time(); n=len(got); hit=None
            while time.time()-t<8 and not hit: 
                hit=next((g for g in got[n:] if re.search(r'accepted|refused|error',g[1])),None); time.sleep(.001)
            time.sleep(1)
            if i==0: first=[l.strip()[:170] for _,l in got[n:]]
            if hit: c.append(hit[0]-t)
            else: print('no answer to edit',i,[l for _,l in got[n:]][:3])
        q.send_signal(2); q.wait(10)
        print(first)
        if c: say(by+' changed line to the running world',c)
        print(by,'its own words:',sorted(set(re.findall(r'edit made in \d+ ms',''.join(l for _,l in got)))))
finally: open(F,'w').write(src)
