# Which functions of two linked programs differ, addresses left out: python3 fdiff.py <a> <b>
import re,subprocess,sys
def fs(p):
    r={}; cur=None
    for l in subprocess.run(['objdump','-d','--no-show-raw-insn',p],capture_output=True,text=True).stdout.splitlines():
        m=re.match(r'[0-9a-f]+ <(.*)>:',l)
        if m: cur=r.setdefault(m[1],[]); continue
        m=re.match(r' *([0-9a-f]+):\t(.*)',l)
        if m and cur is not None:
            t=re.sub(r'\b[0-9a-f]+ <([^>+]+)(\+0x[0-9a-f]+)?>',r'<\1>',m[2]); t=re.sub(r'-?0x[0-9a-f]+\(%rip\).*','(rip)',t); cur.append(re.sub(r'\s+',' ',t).strip())
    return r
a,b=fs(sys.argv[1]),fs(sys.argv[2])
print(len(a),len(b),'functions; only in one:',sorted(set(a)^set(b))[:20])
for k in sorted(set(a)&set(b)):
    if a[k]!=b[k]: print(' ',k,len(a[k]),'->',len(b[k]),'adcx/adox',sum('adcx' in x or 'adox' in x for x in a[k]),'->',sum('adcx' in x or 'adox' in x for x in b[k]))
