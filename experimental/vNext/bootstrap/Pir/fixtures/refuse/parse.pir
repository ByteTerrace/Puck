# expect: refuse PIR01
# A missing comma between operands.
module bad
fn @f(%a: i32) -> (i32) effect pure {
  %b = add %a %a
  return %b
}
