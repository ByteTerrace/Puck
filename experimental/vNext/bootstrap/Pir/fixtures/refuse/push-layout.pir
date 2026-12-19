# expect: refuse PIR10
# A push block that puts a float32x4 at 8, where std430 puts it at 16.
module bad
push p size 24 {
  0 at: float32x2
  8 color: float32x4
}
