# expect: refuse PIR13
module m

table @k u32 [1, 2]

fn @f(%i: u32) -> (u32) effect pure {
  %x = lookup u32, @k, %i
  return %x
}
