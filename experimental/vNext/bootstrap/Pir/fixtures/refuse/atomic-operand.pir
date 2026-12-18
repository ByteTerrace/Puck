# expect: refuse PIR04
module m

fn @f(%p: ptr, %x: u32) -> (u64) effect node {
  %was = atomic.add u64, %p + 0, %x
  return %was
}
