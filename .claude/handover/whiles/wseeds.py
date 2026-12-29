import json,subprocess,os
W='/home/deck/Source/Puck/.worktrees/'; E='/home/deck/Source/Puck/out/bench/leave/'
C={'139':(W+'t-139/bootstrap/seed/puckc',W+'t-139'),'leave':(E+'gen2/puckc',W+'t-leave')}
def busy():
    f=[l.split() for l in open('/proc/stat') if l.startswith('cpu3 ')][0]; v=list(map(int,f[1:9])); return sum(v)-v[3]-v[4]
subprocess.run(['taskset','-c','2','timeout','5','sh','-c','while :; do :; done'])
out=open(E+'wseeds.json','w')
for s in [1,2,3]+list(range(4,14)):
    for v in ('139','leave'):
        b=busy(); p,d=C[v]; q=subprocess.run(['taskset','-c','2',p,'measure','out/b/light.puck','--random-seed',str(s),'--layouts','16','--json','--cores','1'],cwd=d,capture_output=True,text=True)
        g=busy()-b
        for l in q.stdout.splitlines():
            if l.startswith('{') and 'sides' in l:
                j=json.loads(l); a=j['sides'][0]; r=[a[k] for k in ('alone','waiting')]
                out.write(l+'\n')
                print(s,v,j['name'].split()[-1],' | '.join('mid %.0f low %.0f high %.0f wrong %.2f'%(x['middle'],x['lowest'],x['highest'],x['events'].get('wrong',-1)) for x in r),'sibling busy %d ticks'%g,'exit',q.returncode,flush=True)
