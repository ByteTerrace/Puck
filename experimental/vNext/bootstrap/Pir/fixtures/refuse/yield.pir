# expect: refuse PIR06
# The then region yields an float32 where the if declares i32.
module bad
fn @f(%c: bool, %a: i32, %x: float32) -> (i32) effect present {
  %r = if %c -> (i32) {
    yield %x
  } else {
    yield %a
  }
  return %r
}
