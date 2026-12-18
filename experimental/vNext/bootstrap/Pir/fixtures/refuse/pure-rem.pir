# expect: refuse PIR11
module reached

fn @mod(%n: i32) -> (i32) effect pure {
  %two = const i32 2
  %r = rem %n, %two
  return %r
}

fn @helper(%n: i32) -> (i32) effect pure {
  %r = call @mod(%n) -> (i32)
  return %r
}

fn @work() -> () effect gpu stage compute local(1, 1, 1) {
  %n = const i32 -3
  %r = call @helper(%n) -> (i32)
  return
}
