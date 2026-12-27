exec(open('red.py').read())
t=open(R+'out/shr/turns-6053/t1523-small.puck').read()
b=t[t.index('  let u: u32 = 0\n')+17:t.index('  var bad')].rstrip('\n').split('\n')
for c,D,K in itertools.product(('true','false'),('true','false'),(0,1,2,3)):
    n=0; r=run('\n'.join(b),c); print(c,D,K,r if not isinstance(r,str) else r[:900])
    if r is not True: continue
    ch=True
    while ch:
        ch=False
        for i,j in sorted(blocks(b),key=lambda p:p[0]-p[1]):
            x=b[:i]+b[j:]
            if run('\n'.join(x),c) is True: b=x; ch=True; break
            # unwrap a block
            if j-i>2 and '{' in b[i] and b[j-1].strip()=='}' and not b[i].strip().startswith('for') and not any('else' in y for y in b[i+1:j-1] if y.startswith(b[i][:len(b[i])-len(b[i].lstrip())]+'}')):
                x=b[:i]+b[i+1:j-1]+b[j:]
                if run('\n'.join(x),c) is True: b=x; ch=True; break
    print(n,'tries'); run('\n'.join(b),c); print('\n'.join(b)); open('best.puck','w').write(open(sys.argv[1]+'.puck').read()); break
