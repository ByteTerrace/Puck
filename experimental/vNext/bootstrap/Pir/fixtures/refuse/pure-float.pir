# expect: refuse PIR08
# A sim function calling a pure function that uses floats.
module bad
fn @half(%x: i32) -> (i32) effect pure {
  %f = convert f32, %x
  return %x
}
fn @tick(%self: ptr, %env: ptr) -> () effect sim {
  %a = const i32 3
  %b = call @half(%a) -> (i32)
  return
}
