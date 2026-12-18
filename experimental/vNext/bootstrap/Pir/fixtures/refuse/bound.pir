# expect: refuse PIR07
# A loop whose bound is 0: every loop has a static bound of at least 1.
module bad
fn @f(%a: i32) -> (i32) effect pure {
  %r = loop bound 0 carry(%v: i32 = %a) -> (i32) {
    next %v
  }
  return %r
}
