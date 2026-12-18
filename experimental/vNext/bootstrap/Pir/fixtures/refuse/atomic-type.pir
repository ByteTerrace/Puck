# expect: refuse PIR04
module m

fn @f(%p: ptr, %x: i32) -> (i32) effect node {
  %was = atomic.exchange i32, %p + 0, %x
  return %was
}
