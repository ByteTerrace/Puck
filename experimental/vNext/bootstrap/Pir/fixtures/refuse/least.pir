# expect: refuse PIR13
module m

fn @f(%a: i32, %b: i32) -> (i32) effect pure {
  %d = prove %b, -8, 8, nonzero
  %x = rem %a, %d
  return %x
}
