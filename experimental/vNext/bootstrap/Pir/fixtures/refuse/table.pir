# expect: refuse PIR04
module m

table @k u32 [1]

fn @f(%i: u32) -> (u64) effect pure {
  %x = lookup u64, @k, %i
  return %x
}
