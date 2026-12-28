# Runs harbor on the clock by several compilers in turn, recorded, until enough runs ended in another state than flat out:
# python3 harbor.py <out> <runs of each> <odd runs that suffice> <all|one> <name=puckc@checkout>...
# An odd run is kept whole in <out>/odd-*, and beside it the last good one that came as far (<out>/good-<instants>).
import sys,os,re,json,shutil,time
OUT=os.path.abspath(sys.argv[1])+'/'; RUNS=int(sys.argv[2]); ODD=int(sys.argv[3]); CORES=sys.argv[4]; names=sys.argv[5:]
sys.argv=['clocked.py','.',OUT+'w','1','12','harbor=6000','--',*names]
exec(open(os.path.join(os.path.dirname(os.path.abspath(__file__)),'clocked.py')).read().replace("'--headless','--no-gamepads'","'--headless','--no-gamepads','--record'"))
ref={}; odd={b:0 for b in P}; count={b:0 for b in P}; rows=[]
print(state(),CORES,flush=True)
for b in P: run('harbor',b,'flat','all',60)
first=next(iter(P))
def keep(b,to):
    shutil.rmtree(OUT+to,ignore_errors=True); shutil.copytree(C+b+'/harbor',OUT+to,ignore=shutil.ignore_patterns('cache')); shutil.copy(C+'log.txt',OUT+to+'/said.txt')
for t in range(RUNS):
    for b in P:
        time.sleep(1); x=run('harbor',b,'clock',CORES); n=x['n']; count[b]+=1
        shutil.copy(C+'log.txt',C+'mine.txt')
        if n not in ref:
            shutil.move(C+b+'/harbor',C+'held'); shutil.copytree(C+'held',C+b+'/harbor') # the reference may be the same compiler
            ref[n]=run('harbor',first,'flat','all',n)['hold']
            shutil.rmtree(C+b+'/harbor'); shutil.move(C+'held',C+b+'/harbor')
        shutil.copy(C+'mine.txt',C+'log.txt')
        good=x['hold']==ref[n]
        if not good: odd[b]+=1; keep(b,'odd-%s-%s-%d'%(CORES,b,count[b]))
        else: keep(b,'good-%d'%n)
        rows.append((b,n,good,x['hold'])); print(t,b,n,'good' if good else 'ODD '+' '.join('%s %s'%(y[0],y[1]) for y in x['hold']),flush=True)
        json.dump(rows,open(OUT+'rows-%s.json'%CORES,'w'))
    if sum(odd.values())>=ODD and t>=9: break
print({b:'%d of %d'%(odd[b],count[b]) for b in P},state())
