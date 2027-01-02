# conflicts.py [width]: what both sides have in each conflict of a merge, numbered as mend.py counts them
import re,subprocess,sys
w=int(sys.argv[1]) if len(sys.argv)>1 else 2500
for p in subprocess.run(['git','diff','--name-only','--diff-filter=U'],capture_output=True,text=True).stdout.split():
    s=open(p).read(); L=s.split('\n')
    for i,m in enumerate(re.finditer(r'<<<<<<< [^\n]*\n([\s\S]*?)=======\n([\s\S]*?)>>>>>>> [^\n]*\n',s)): print(f'===== {p} {i} (line {s[:m.start()].count(chr(10))+1})\n{m[1][:w]}-----\n{m[2][:w]}')
