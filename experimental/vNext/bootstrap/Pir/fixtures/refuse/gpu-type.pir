# expect: refuse PIR11
# A fixed value in gpu code: fixed is converted on the CPU before it is pushed.
module bad
fn @fs(%c: vec4<f32> @location(0)) -> (vec4<f32> @location(0)) effect gpu stage fragment {
  %a = const fixed 0.5
  return %c
}
