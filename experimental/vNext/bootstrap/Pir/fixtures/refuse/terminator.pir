# expect: refuse PIR05
# The function body does not end with return.
module bad
fn @f(%a: i32) -> (i32) effect pure {
  %b = add %a, %a
}
