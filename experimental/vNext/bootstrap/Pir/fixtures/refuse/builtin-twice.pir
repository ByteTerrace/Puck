# expect: refuse PIR10
module duplicate

fn @work(%a: vec3<u32> @global_id, %b: vec3<u32> @global_id) -> () effect gpu stage compute local(1, 1, 1) {
  return
}
