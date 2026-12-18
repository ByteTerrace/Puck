# expect: refuse PIR10
# A vertex entry without its @position result.
module bad
fn @vs(%i: i32 @vertex_index) -> (vec4<f32> @location(0)) effect gpu stage vertex {
  %z = const f32 0
  %p = vec vec4<f32>, %z, %z, %z, %z
  return %p
}
