import subprocess
Z='/home/deck/Source/Puck/out/bench/exits/'
o=subprocess.run(['readelf','-lW',Z+'rivals-g'],capture_output=True,text=True).stdout
S=[(int(f[1],16),int(f[2],16),int(f[4],16)) for f in (l.split() for l in o.splitlines()) if f and f[0]=='LOAD']
off=lambda v: next(v-a+p for p,a,n in S if a<=v<a+n)
def jmp(a,to): return b'\xe9'+(to-a-5).to_bytes(4,'little',signed=True)+b'\x90'
for name,at,to in (('gloop',0x19e87,0x19f16),('gfirst',0x19f16,0x19e87)):
    d=bytearray(open(Z+'rivals-g','rb').read()); print(name,d[off(at):off(at)+6].hex()); d[off(at):off(at)+6]=jmp(at,to); open(Z+'rivals-'+name,'wb').write(d)
    subprocess.run(['chmod','755',Z+'rivals-'+name])
