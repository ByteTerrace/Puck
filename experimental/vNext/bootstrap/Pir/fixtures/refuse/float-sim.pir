# expect: refuse PIR08
# A sim function that computes in f32.
module bad
fn @tick(%self: ptr, %env: ptr) -> () effect sim {
  %dt = const f32 0.016
  return
}
