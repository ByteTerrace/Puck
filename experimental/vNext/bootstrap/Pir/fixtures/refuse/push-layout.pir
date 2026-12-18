# expect: refuse PIR10
# A push block that puts a vec4<f32> at 8, where std430 puts it at 16.
module bad
push p size 24 {
  0 at: vec2<f32>
  8 color: vec4<f32>
}
