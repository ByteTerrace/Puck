import subprocess,re,sys
def mk(nm,n,body,extra=5,want=None):
    ms=' '.join(f'm{i}: u64' for i in range(nm)); st=lambda v:'S0('+', '.join(f'm{i} = {v}' for i in range(nm))+')'
    ps=['a','b','c','d','e'][:extra]
    return f'''/// A.
module Made
struct S0 {{ {ms} }}
fn all({', '.join(p+': S0' for p in ps)}, k: u32) -> u64 {{
  var v0 = a
  var v1 = b
  var v2 = c
  var v3 = d
  let row = stack([S0; 1])
  row[0] = e
{body}
  return row[0].m{nm-1}
}}
fn far({', '.join(p+': S0' for p in ps)}, k: u32, deep: u32 in 0..2) -> u64 depth deep + 1 {{
  if deep > 0 {{ return far({', '.join(p+' = '+p for p in ps)}, k = k, deep = deep - 1) }}
  return all({', '.join(p+' = '+p for p in ps)}, k = k)
}}
example {{ far({', '.join(f'{p} = {st(i+1)}' for i,p in enumerate(ps))}, k = 1, deep = 1) == {want} }}
'''
B={
'full':'''  v1 = row[0]
  for i in 0..4 {
    let t = row[0] row[0] = v2 v2 = t
    if i == 0 {
      v0 = v1
      v2 = v3
    } else {
      v1 = v3
      row[0] = v1
    }
    v3 = v0
    v3 = if i == 0 then v3 else v2
  }''',
'nov1':'''  for i in 0..4 {
    let t = row[0] row[0] = v2 v2 = t
    if i == 0 {
      v0 = v1
      v2 = v3
    } else {
      row[0] = v3
    }
    v3 = if i == 0 then v0 else v2
  }''',
'swap':'''  for i in 0..4 {
    let t = row[0] row[0] = v2 v2 = t
    if i == 0 { v2 = v3 } else { row[0] = v3 }
    v3 = if i == 0 then v0 else v2
  }''',
'less':'''  for i in 0..4 {
    let t = row[0] row[0] = v2 v2 = t
    if i != 0 { row[0] = v3 }
    v3 = if i == 0 then v0 else v2
  }''',
'plain':'''  for i in 0..4 {
    let t = row[0] row[0] = v2 v2 = t
    row[0] = v3
    v3 = v2
  }''',
}
for name,b in B.items():
  for nm in (8,6,5,4,2,1):
    w=0; f=f'out/g-{name}-{nm}.puck'; open(f,'w').write(mk(nm,4,b,want=999)); o=subprocess.run(['bootstrap/seed/puckc','check',f],capture_output=True,text=True); o=o.stdout+o.stderr
    m=re.search(r'Observed `?(\d+)',o)
    if not m: print(name,nm,o[:200]); continue
    open(f,'w').write(mk(nm,4,b,want=m[1])); r=subprocess.run(['out/both/plain',f],capture_output=True,text=True).stdout; print(name,nm,'today',m[1],'new','WRONG' if 'X004' in r else r.strip() or 'right')
