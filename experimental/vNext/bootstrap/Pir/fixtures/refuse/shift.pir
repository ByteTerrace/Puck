# expect: refuse PIR13
module m

fn @f(%a: u32, %b: u32) -> (u32) effect pure {
  %n = prove %b, 0, 32
  %x = shl %a, %n
  return %x
}
