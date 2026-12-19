# expect: refuse PIR10
module duplicate

fn @work(%a: u32x3 @global_id, %b: u32x3 @global_id) -> () effect gpu stage compute local(1, 1, 1) {
  return
}
