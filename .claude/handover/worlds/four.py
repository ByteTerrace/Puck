import os,re,subprocess,json,sys,statistics as st
W='/home/deck/Source/Puck/.worktrees/'; C='/home/deck/Source/Puck/out/bench/four/'; os.makedirs(C,exist_ok=True)
# compiler, tree for flat out, tree for the clock (as the first, but a counted run waits for its clock)
V={'0':('l100','l100','p0'),'A':('l100','w98a','pA'),'B':('w98b','w98b','pB'),'C':('w98c','w98c','pC')}
def run(v,w,clock,one,n):
    c,flat,paced=V[v]; env={k:x for k,x in os.environ.items() if not k.startswith('PUCK_')}
    if one: env['PUCK_CORES']='1'
    q=subprocess.run((['taskset','-c','4'] if one else [])+[W+c+'/out/made/puckc','run','worlds/'+w,'--fresh','--ticks',str(n),'--seed','7','--out',C+'r'+v],capture_output=True,text=True,cwd=W+(paced if clock else flat),env=env)
    o=q.stdout+q.stderr
    m=re.search(r'(\d+) instants took (\d+) ns each',o)
    if not m: return dict(code=q.returncode,said=o[-500:],instant=0,hold=[],own=0,loops=[])
    own=sum(int(t)*int(x) for t,x in re.findall(r': (\d+) ticks took (\d+) ns each',o))/int(m[1])
    return dict(code=q.returncode,instant=int(m[2]),own=own,hold=sorted(re.findall(r'^(\S+) tick (\d+).*holds (\w+)',o,re.M)),loops=re.findall(r'^.*(?:loops|their worlds) (?:on several|found|on one).*$',o,re.M))
def series(vs,plan,name):
    R={}; bad=0
    for w,clock,one,n,times in plan:
        k='%s %s %s %d'%(w,'clock' if clock else 'flat','one' if one else 'all',n); d=R[k]={v:[] for v in vs}
        for t in range(times):
            for v in (vs if t%2==0 else vs[::-1]): d[v].append(run(v,w,clock,one,n))
        json.dump(R,open(C+name+'.json','w'),indent=1)
        H=set(str(x['hold']) for v in vs for x in d[v]); codes=set(x['code'] for v in vs for x in d[v])
        base=sorted(x['instant'] for x in d[vs[0]]); s=k+' ends %s codes %s'%('agree' if len(H)==1 and '[]' not in H else 'DIFFER',codes)
        for v in vs:
            i=sorted(x['instant'] for x in d[v]); s+=' | %s %d (%d..%d) x%.3f%s'%(v,st.median(i),i[0],i[-1],st.median(i)/max(st.median(base),1),' SLOWER' if i[0]>base[-1] else ' faster' if i[-1]<base[0] else '')
        print(s,flush=True)
        if not one:
            for v in vs: print('     ',v,[re.sub(r' The caller waited (\d+) ns.*?at most \d+\.',r' waited \1.',x) for x in d[v][0]['loops']],flush=True)
if __name__=='__main__':
    five=[('wilds',480,7200),('ambertide',480,4800),('millipede',480,7200),('nightshift',600,36000),('cells',480,14400)]
    many=[('harbor',480,6000),('meadow',480,14400),('moon',480,36000)]
    if sys.argv[1] in 'AB':
        series(['0',sys.argv[1]],[(w,c,o,(a if c else b),(3 if o else 6)) for w,a,b in five for c in (True,False) for o in (False,True)]+[(w,c,False,(a if c else b),6) for w,a,b in many for c in (True,False)],sys.argv[1])
    else:
        series(['0','B','C'],[(w,c,o,(a if c else b),(3 if o else 5)) for w,a,b in five for c in (True,False) for o in (False,True)],'BC')
