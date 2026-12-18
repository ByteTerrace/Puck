# expect: refuse PIR04
module condition

fn @choose(%c: i32) -> (i32) effect pure {
  %r = if %c -> (i32) {
    yield %c
  } else {
    %z = const i32 0
    yield %z
  }
  return %r
}
