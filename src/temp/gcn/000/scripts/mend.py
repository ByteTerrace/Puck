# mend.py <file> <choice> …: settles the marked conflicts of a file in order: o ours, t theirs, b both, B both the other way round, =text
import sys,re
p=sys.argv[1]; s=open(p).read(); ch=sys.argv[2:]; n=0
def f(m):
    global n
    c=ch[n] if n<len(ch) else 'X'; n+=1
    if c=='X': return m[0]
    return {'o':m[1],'t':m[2],'b':m[1]+m[2],'B':m[2]+m[1]}[c] if c[0]!='=' else c[1:]
s=re.sub(r'<<<<<<< [^\n]*\n([\s\S]*?)=======\n([\s\S]*?)>>>>>>> [^\n]*\n',f,s); open(p,'w').write(s); print(p,n,'conflicts')
