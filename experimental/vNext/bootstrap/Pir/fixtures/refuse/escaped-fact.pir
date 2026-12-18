# expect: refuse PIR03
module m

fn @f(%a: u32, %b: u32) -> (u32) effect pure {
  %zero = const u32 0
  %some = ne %b, %zero
  if %some {
    %d = prove %b, 1, 4294967295
    yield
  }
  %x = div %a, %d
  return %x
}
