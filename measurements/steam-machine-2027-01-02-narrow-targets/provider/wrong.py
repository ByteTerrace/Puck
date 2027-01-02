import sys
p,kind=sys.argv[1:]; t=open(p).read()
def r(a,b):
    global t; assert t.count(a)==1,(t.count(a),a); t=t.replace(a,b)
if kind=='narrow':
    r('export fn close(pipe: u64) { if pipe != 0 { drop(descriptor = fd(of = pipe)) } }','export fn close(pipe: u64 in 1..) { drop(descriptor = fd(of = pipe)) }')
    r('  close(pipe = running.handle)\n','  let handle = running.handle\n  if handle != 0 { close(pipe = handle) }\n')
    r('  close(pipe = running.group)\n','  let group = running.group\n  if group != 0 { close(pipe = group) }\n')
if kind=='where':
    r('export fn close(pipe: u64) { if pipe','export fn close(pipe: u64) where pipe != 0 { if pipe')
    r('  close(pipe = running.handle)\n','  let handle = running.handle\n  if handle != 0 { close(pipe = handle) }\n')
    r('  close(pipe = running.group)\n','  let group = running.group\n  if group != 0 { close(pipe = group) }\n')
if kind=='frame':
    r('export fn own() -> u32 { return unsafe { wrap(u32(c_getpid())) } }','export fn own() -> u32 {\n  let big = stack([u8; 1000000])\n  big[7] = 1\n  return max(unsafe { wrap(u32(c_getpid())) }, big[8])\n}')
if kind=='noimpl': r('module LinuxProcesses implements Processes','module LinuxProcesses')
if kind=='rename': r('module LinuxProcesses implements Processes','module OtherProcesses implements Processes')
open(p,'w').write(t)
