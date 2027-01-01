# batch_last.py: batch.py, but always on the last floor
# batch.py <first seed> <count> [-c copy,copy] [-v cave,cave] [-f floors] [-t ticks] [-j workers] [-w width] [-q 1] [-o colour, only that]: fresh plays, recorded by the original and played by the port
import sys,random,subprocess,os,shutil,glob,concurrent.futures as F
a=sys.argv[1:]; opt={}
while len(a)>2: opt[a[2][1]]=a[3]; del a[2:4]
P=os.path.dirname(os.path.dirname(os.path.realpath(__file__))); first,count=int(a[0]),int(a[1]); copies=opt.get('c','wild10,wild11,wild12,wild13').split(','); caves=opt.get('v','wild_3.txt,wild_4.txt,wild_5.txt').split(',')
src=f'{P}/out/batch/src{os.getpid()}'; os.makedirs(src,exist_ok=True)
for f in glob.glob(f'{P}/src/*.puck'): shutil.copy(f,src)
def one(s):
    r=random.Random(s); f=r.randrange(3); f=2; t=int(opt.get('t',0)) or r.choice([1000,1500,2000,2500]); c=[0]*5
    for _ in range(r.choice([5,20,40,70,100])): c[r.randrange(5)]+=1
    if 'o' in opt: n=sum(c); c=[0]*5; c[int(opt['o'])]=n
    elif r.random()<.3: n=sum(c); c=[0]*5; c[r.randrange(5)]=n
    C=f'{P}/out/{copies[s%len(copies)]}.iso'; v=caves[r.randrange(len(caves))]; o=f'{P}/out/batch/{s}.txt'
    with open(o,'wb') as h: subprocess.run([f'{P}/out/outing/outing','record',C,v,str(f),str(s),*map(str,c),str(t)],stdout=h,stderr=subprocess.DEVNULL)
    p=subprocess.run(['bash',f'{P}/sh/one.sh',o,C,src,f'b{s}'],capture_output=True,text=True,env={**os.environ,'CACHE':f'{P}/out/cache/b{s%8}'})
    line=p.stdout.strip().replace('\n',' | '); ok=': agrees in' in line and 'room' not in line and 'astray' not in line
    if ok and 'KEEP' not in os.environ: os.remove(o)
    return s,ok,f'{copies[s%len(copies)]} {line}'
bad=0
with F.ThreadPoolExecutor(int(opt.get('j','3'))) as ex:
    for s,ok,l in ex.map(one,range(first,first+count)):
        bad+=not ok
        if not ok or 'q' not in opt: print(s,l[:int(opt.get('w','230'))],flush=True)
print(f'{count-bad} of {count} agree'); shutil.rmtree(src)
