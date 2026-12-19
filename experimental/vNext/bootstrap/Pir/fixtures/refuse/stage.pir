# expect: refuse PIR10
# A vertex entry without its @position result.
module bad
fn @vs(%i: i32 @vertex_index) -> (float32x4 @location(0)) effect gpu stage vertex {
  %z = const float32 0
  %p = vec float32x4, %z, %z, %z, %z
  return %p
}
