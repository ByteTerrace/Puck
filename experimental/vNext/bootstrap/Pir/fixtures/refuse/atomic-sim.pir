# expect: refuse PIR08
module m

fn @tick(%self: ptr, %env: ptr) -> () effect sim {
  %one = const u32 1
  %was = atomic.add u32, %self + 0, %one
  return
}
