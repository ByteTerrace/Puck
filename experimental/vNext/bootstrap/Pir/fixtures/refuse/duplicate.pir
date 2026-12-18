# expect: refuse PIR12
# Two functions named @f.
module bad
fn @f() -> () effect pure {
  return
}
fn @f() -> () effect pure {
  return
}
