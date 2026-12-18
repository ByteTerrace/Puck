# expect: refuse PIR13
module m

fn @f(%a: u32, %b: u32) -> (u32) effect pure {
  %x = div %a, %b
  return %x
}
