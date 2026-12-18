# expect: refuse PIR03
# %y is defined inside the if region and used after it: no definition reaches the use.
module bad
fn @f(%c: bool, %a: i32) -> (i32) effect pure {
  if %c {
    %y = add %a, %a
    yield
  }
  return %y
}
