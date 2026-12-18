# expect: refuse PIR11
# A signed remainder in gpu code.
module bad
fn @fs(%c: vec4<f32> @location(0)) -> (vec4<f32> @location(0)) effect gpu stage fragment {
  %a = const i32 -7
  %b = const i32 2
  %r = rem %a, %b
  return %c
}
