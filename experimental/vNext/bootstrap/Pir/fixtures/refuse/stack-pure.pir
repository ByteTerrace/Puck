# expect: refuse PIR08
module m

fn @f() -> () effect pure {
  %p = stack 16
  return
}
