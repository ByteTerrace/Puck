# writes calls.puck: matches of 10, 12 and 16 runs whose arms call nothing, one of which calls, and all of which call
A=['wrap(sum += 1)','sum = sum ^ 0x5A5A5A5A','sum = wrap(sum * 3)','sum = (sum << 5) | (sum >> 27)','wrap(sum -= 77)','sum = sum | 0x1001','sum = sum & 0xFFFF7FFF','sum = wrap(sum * 9)',
'sum = sum >> 1','sum = wrap(0 - sum)','sum = (sum << 11) | (sum >> 21)','sum = sum ^ (sum >> 7)','wrap(sum += 0x1234567)','sum = wrap(sum * 5)','sum = sum ^ (sum << 3)','sum = (sum << 17) | (sum >> 15)']
o=['''/// A `match` of 10, 12 and 16 runs whose arms call nothing (`none`), of which the second calls (`one`) or all call (`all`), in
/// a loop and outside one. All arms are drawn evenly, or the first or the last is taken in 80 or 95 of 100 cases.
module Calls
import SplitMix64

/// Too long to be put into its callers.
export fn far(of: u32, by: u32) -> u32 {
  var x = of
  for k in 0..by {
    x = x ^ (x << 13)
    x = x ^ (x >> 17)
    x = x ^ (x << 5)
    x = wrap(x * 0x9E3779B1 + k)
    x = x ^ (x >> 15)
    x = wrap(x * 0x85EBCA77)
    x = x ^ (x >> 13)
    x = wrap(x * 0xC2B2AE3D)
    x = x ^ (x >> 16)
  }
  return x
}
''']
def arm(i,kind):
    return 'sum = far(of = sum, by = %d)'%(i%3+1) if kind=='all' or (kind=='one' and i==1) else A[i]
def body(n,kind,on,pad):
    L=['match %s {'%on]+['  %s { %s }'%(i if i<n-1 else 'else',arm(i,kind)) for i in range(n)]+['}']
    return '\n'.join(pad+l for l in L)
def draw(n,pos,p):
    if pos=='even': return 'u8((x >> 32) %% %d)'%n
    r='u8((x >> 32) %% %d)'%(n-1)
    return 'if x %% 100 < %d then %s'%(p,'0 else %s + 1'%r if pos=='first' else '%d else %s'%(n-1,r))
for n in (10,12,16):
    for kind in ('none','one','all'):
        i='in_%s_%d'%(kind,n); u='out_%s_%d'%(kind,n)
        for pos,p in (('even',0),('first',80),('first',95),('last',80),('last',95)):
            t='%s_%d'%(pos,p)
            f='%s_%s'%(i,t); g='%s_%s'%(u,t)
            o.append('''export fn %s(program: [u8], first: u32) -> u32 where length(program) == 256 {
  var sum = first
  for at in 0..256 {
%s
  }
  return sum
}

workload w_%s(seed: u64, first: u32) {
  let program = stack([u8; 256])
  for k in 0..256 {
    let x = SplitMix64.at(seed = seed, index = k)
    program[k] = %s
  }
  %s(program = program, first = first)
}
'''%(f,body(n,kind,'program[at]','    '),f,draw(n,pos,p),f))
            o.append('''export fn %s(op: u8, first: u32) -> u32 {
  var sum = first
%s
  return sum
}

workload w_%s(seed: u64, first: u32) {
  let x = SplitMix64.at(seed = seed, index = 0)
  %s(op = %s, first = first)
}
'''%(g,body(n,kind,'op','  '),g,g,draw(n,pos,p)))
open('/home/deck/Source/Puck/.worktrees/l136/out/bench/calls.puck','w').write('\n'.join(o))
