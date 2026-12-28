import subprocess,re,sys
# functions whose bytes or place in a line differ; loops of at most 64 bytes that cross a line
def f(x):
    b={};c=None
    for l in subprocess.run(['objdump','-d','--no-show-raw-insn',x],capture_output=True,text=True).stdout.splitlines():
        m=re.match(r'^([0-9a-f]+) <(.*)>:',l)
        if m: c=m[2]; b[c]=(int(m[1],16),[]); continue
        m=re.match(r'^\s*([0-9a-f]+):\t(.*)',l)
        if c and m and 'int3' not in m[2]: b[c][1].append((int(m[1],16),m[2]))
    return b
def norm(t):
    t=re.sub(r'#.*','',t); t=re.sub(r'\b[0-9a-f]+ <([^>+]*)(\+[^>]*)?>',r'<\1>',t); return re.sub(r'-?0x[0-9a-f]+\(%rip\)','X(%rip)',t).strip()
def loops(v):
    a,ins=v; at=[x for x,_ in ins]; r=[]
    for i,(x,t) in enumerate(ins):
        m=re.match(r'j\w+\s+([0-9a-f]+) ',t)
        if m:
            h=int(m[1],16)
            if a<=h<=x: e=at[i+1] if i+1<len(at) else x+2; r.append((h,e))
    return r
isn=lambda t:re.match(r'(data16 |cs |nop|xchg\s+%ax,%ax)',t)
if __name__=='__main__':
    for i in ('upper','baseline'):
        a,b=f(i+'-'+sys.argv[1]),f(i+'-'+sys.argv[2])
        code=[k for k in a if k in b and [norm(t) for _,t in a[k][1] if not isn(t)]!=[norm(t) for _,t in b[k][1] if not isn(t)]]
        same=[k for k in a if k in b and k not in code]
        padded=[k for k in same if [norm(t) for _,t in a[k][1]]!=[norm(t) for _,t in b[k][1]]]
        moved=[k for k in a if k in b and a[k][0]%64!=b[k][0]%64]
        print(i,'functions',len(a),len(b),'code differs beyond nops',code,'| pads differ',len(padded),padded,'| begins elsewhere in a line',len(moved),'| neither',len([k for k in same if k not in padded and k not in moved]))
        for n,x in ((sys.argv[1],a),(sys.argv[2],b)):
            s=[(k,h,e) for k in x for h,e in loops(x[k]) if e-h<=64]; c=[z for z in s if z[1]//64!=(z[2]-1)//64]
            print('   ',n,'short loops',len(s),'crossing a line',len(c),[(k,hex(h),e-h) for k,h,e in c][:12])
        inner=[]
        for k in b:
            L=loops(b[k]); at=[x for x,_ in b[k][1]]; T=dict(b[k][1])
            for x,t in b[k][1]:
                if isn(t):
                    o=[(h,e) for h,e in L if h<=x<e]
                    if o: inner.append((k,hex(x),t.split('  ')[0][:22],'in loop of',min(e-h for h,e in o)))
        print('    pads inside a longer loop',len(inner),inner[:60])
