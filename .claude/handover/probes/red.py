import subprocess,re,sys,itertools
R='/home/deck/Source/Puck/.worktrees/c4/'
M=range(8)
D='false'
K=0
def src(body,want,c,q=''):
    fs=' '.join(f'm{i}: u64' for i in M)
    h=' ^ '.join(f'wrap(v{k}{"[0]" if k==4 else ""}.m{m} * {1000003**(k*8+m+1) % 2**61})' for k in range(5) for m in M)
    return f'''/// A.
module Made
struct S0 {{ {fs} }}
fn pass0(a: S0, b: S0, times: u32) -> S0 {{
  var x = a
  var y = b
  for _ in 0..times {{
    let t = x
    x = y
    y = t
  }}
  return x
}}
fn all(v0_in: S0, v1_in: S0, v2_in: S0, v3_in: S0, v4_0_in: S0, c: bool, d: bool, k: u32 in 0..4) -> u64 {{
  var v0 = v0_in
  var v1 = v1_in
  var v2 = v2_in
  var v3 = v3_in
  let v4 = stack([S0; 1])
  v4[0] = v4_0_in
{body}
  return {h}
}}
fn far({', '.join(f'p{k}: S0' for k in range(5))}, c: bool, d: bool, k: u32 in 0..4, deep: u32 in 0..2) -> u64 depth deep + 1 {{
  if deep > 0 {{ return far({', '.join(f'p{k} = p{k}' for k in range(5))}, c = c, d = d, k = k, deep = deep - 1) }}
  return all({', '.join(f"v{k}{'_0' if k==4 else ''}_in = p{k}" for k in range(5))}, c = c, d = d, k = k)
}}
example {{ far({', '.join(f'p{k} = S0('+', '.join(f'm{i} = {k*8+i+1}' for i in M)+')' for k in range(5))}, c = {c}, d = {D}, k = {K}, deep = 1) == {want} }}
'''
n=0
def run(body,c):
    global n;n+=1
    f=f'{sys.argv[1]}.puck'
    open(f,'w').write(src(body,0,c)); o=subprocess.run([R+'bootstrap/seed/puckc','check',f],capture_output=True,text=True); o=o.stdout+o.stderr
    m=re.search(r'X004',o)
    if not m: return None if n>1 else o
    v=re.findall(r'(\d{5,})',o.split('X004')[1])
    if not v: return None if n>1 else o
    w=v[0]; open(f,'w').write(src(body,w,c))
    r=subprocess.run([R+'out/both/plain',f],capture_output=True,text=True).stdout
    return 'X004' in r
def blocks(L):
    for i in range(len(L)):
        d=0
        for j in range(i,len(L)):
            d+=L[j].count('{')-L[j].count('}')
            if d<0: break
            if d==0: yield i,j+1; 
