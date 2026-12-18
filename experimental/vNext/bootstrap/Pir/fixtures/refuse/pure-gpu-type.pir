# expect: refuse PIR11
module hidden

fn @helper() -> (u32) effect pure {
  %a = const fixed 0.004
  %n = round u32, %a
  return %n
}

fn @work() -> () effect gpu stage compute local(1, 1, 1) {
  %r = call @helper() -> (u32)
  return
}
