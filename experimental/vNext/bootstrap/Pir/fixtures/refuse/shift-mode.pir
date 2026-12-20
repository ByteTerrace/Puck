# expect: refuse PIR04
module m

fn @f(%a: u32) -> (u32) effect pure {
  %n = const u32 3
  %x = shl.sat %a, %n
  return %x
}
