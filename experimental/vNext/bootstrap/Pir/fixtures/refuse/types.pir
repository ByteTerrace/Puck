# expect: refuse PIR04
# add of an i32 and a u32.
module bad
fn @f(%a: i32, %b: u32) -> (i32) effect pure {
  %c = add %a, %b
  return %c
}
