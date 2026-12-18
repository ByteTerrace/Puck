# expect: refuse PIR09
# @f calls itself.
module bad
fn @f(%a: i32) -> (i32) effect pure {
  %b = call @f(%a) -> (i32)
  return %b
}
