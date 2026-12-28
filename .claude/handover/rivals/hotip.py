import subprocess,sys,collections
f,p,fn=sys.argv[1:4]
a=[int(l.split()[0],16) for l in subprocess.run(['nm',p],capture_output=True,text=True).stdout.splitlines() if l.split()[-1]==fn][0]
base=None; H=collections.Counter()
for l in subprocess.run(['perf','script','-i',f,'--show-mmap-events','-F','ip'],capture_output=True,text=True).stdout.splitlines():
    if 'PERF_RECORD_MMAP' in l:
        if p.split('/')[-1] in l and 'x' in l.split()[-2]: x=l.split('[')[1].split('(')[0]; base=int(x,16)-int(l.split('@ ')[1].split()[0],16)
        continue
    if l.strip() and base is not None: H[int(l.split()[0],16)-base]+=1
n=sum(H.values()); go=False
for l in subprocess.run(['objdump','-d','-M','intel','--no-show-raw-insn','--disassemble='+fn,p],capture_output=True,text=True).stdout.splitlines():
    w=l.split(':')
    try: i=int(w[0],16)
    except ValueError: continue
    if len(w)>1 and w[1].strip(): print('%5.1f%% +%x %s'%(100*H[i]/n,i-a,l.strip()))
