# tally.py <line name> <word number> [files]: how often that word of these lines has each value, in the plays that are kept (KEEP=1 sh/zoo.sh ...)
import sys,glob,os,collections as C
P=os.path.dirname(os.path.dirname(os.path.realpath(__file__))); n,k=sys.argv[1],int(sys.argv[2]); all=C.Counter()
for f in sorted(sys.argv[3:] or glob.glob(P+'/out/batch/*.txt')):
    c=C.Counter(l.split()[1+k].decode() for l in open(f,'rb') if l.startswith(n.encode()+b' ') and len(l.split())>1+k); all+=c
    print(os.path.basename(f),' '.join(f'{a}:{b}' for a,b in c.most_common(12)))
print('all',' '.join(f'{a}:{b}' for a,b in all.most_common(40)))
