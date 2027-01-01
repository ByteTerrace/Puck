# What chips.py and cards.py make of pictures.
def from565(v): r,g,c=v>>11,v>>5&63,v&31; return [r*8+r//4,g*4+g//16,c*8+c//4,255]
def from5a3(v):
    if v&0x8000: return [(v>>s&31)*8+(v>>s&31)//4 for s in(10,5,0)]+[255]
    a=v>>12&7; return [(v>>s&15)*17 for s in(8,4,0)]+[a*32+a*4+a//2]
def ink(raw,k):
    r=raw
    if k==0: return from565(r[0]*256+r[1])
    if k in(1,2): return [r[0],r[1],r[2],255]
    if k==3: return [r[0]//16*17,r[0]%16*17,r[1]//16*17,r[1]%16*17]
    if k==4: v=r[0]<<16|r[1]<<8|r[2]; return [(v>>s&63)*4+(v>>s&63)//16 for s in(18,12,6,0)]
    return list(r)
def picture(t):
    """All texels of all levels, as rows."""
    out=[]; P=t.pixels; at=0; pal=[t.palette[i]*256+t.palette[i+1] for i in range(0,len(t.palette),2)]
    col={0:lambda v:[v&255]*3+[v>>8],1:from565,2:from5a3}[t.pform]
    look=lambda i:col(pal[i]) if i<len(pal) else [0,0,0,0]
    for l in range(t.levels):
        w,h=max(t.w>>l,1),max(t.h>>l,1); g={}
        tw,th={0:(8,8),8:(8,8),14:(8,8),1:(8,4),2:(8,4),9:(8,4)}.get(t.form,(4,4))
        for y0 in range(0,h,th):
            for x0 in range(0,w,tw):
                n=64 if t.form==6 else 32; q=P[at:at+n]; at+=n
                if t.form in(0,8):
                    for i in range(64):
                        v=q[i//2]>>4 if i%2==0 else q[i//2]&15; g[x0+i%8,y0+i//8]=[v*17]*4 if t.form==0 else look(v)
                elif t.form in(1,2,9):
                    for i in range(32): v=q[i]; g[x0+i%8,y0+i//8]=[v]*4 if t.form==1 else [v%16*17]*3+[v//16*17] if t.form==2 else look(v)
                elif t.form==6:
                    for i in range(16): g[x0+i%4,y0+i//4]=[q[2*i+1],q[32+2*i],q[33+2*i],q[2*i]]
                elif t.form==14:
                    for s in range(4):
                        e=q[s*8:s*8+8]; a,c=e[0]*256+e[1],e[2]*256+e[3]; u,v=from565(a),from565(c)
                        p=[u,v]+([[(5*x+3*y)//8 for x,y in zip(u,v)],[(3*x+5*y)//8 for x,y in zip(u,v)]] if a>c else [[(x+y)//2 for x,y in zip(u,v)]]*2)
                        if a>c: p[2][3]=p[3][3]=255
                        else: p=p[:3]+[p[3][:3]+[0]]
                        for i in range(16): g[x0+s%2*4+i%4,y0+s//2*4+i//4]=p[e[4+i//4]>>(6-i%4*2)&3]
                else:
                    for i in range(16):
                        v=q[2*i]*256+q[2*i+1]; g[x0+i%4,y0+i//4]={3:lambda:[v&255]*3+[v>>8],4:lambda:from565(v),5:lambda:from5a3(v),10:lambda:look(v&0x3fff)}[t.form]()
        out+=[g[x,y] for y in range(h) for x in range(w)]
    return out
