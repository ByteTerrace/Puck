# expect: refuse PIR09
module m

extern @now win64 "kernel32.dll" "GetTickCount64" () -> (u64) effect node

fn @tick(%self: ptr, %env: ptr) -> () effect sim {
  %t = call @now() -> (u64)
  store %t, %self + 0
  return
}
