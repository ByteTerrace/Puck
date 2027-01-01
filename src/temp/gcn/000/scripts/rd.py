# rd.py <file> [from to]: a source file without its addresses and blank lines
import sys,re
t=open(sys.argv[1]).read()
t=re.sub(r'/\*\*?[\s\S]*?\*/','',t); t=re.sub(r'\n\s*\n+','\n',t); t=t.replace('\t',' ')
l=t.split('\n'); a,b=(int(sys.argv[2]),int(sys.argv[3])) if len(sys.argv)>3 else (0,10**9)
print(f'[{len(l)} lines]'); print('\n'.join(l[a:b]))
