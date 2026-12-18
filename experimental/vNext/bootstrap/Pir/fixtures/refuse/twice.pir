# expect: refuse PIR02
# %b is defined twice.
module bad
fn @f(%a: i32) -> (i32) effect pure {
  %b = add %a, %a
  %b = add %a, %a
  return %b
}
