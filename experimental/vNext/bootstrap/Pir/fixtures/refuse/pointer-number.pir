# expect: refuse PIR08
module m

fn @tick(%self: ptr, %env: ptr) -> () effect sim {
  %n = convert u64, %self
  store %n, %self + 0
  return
}
