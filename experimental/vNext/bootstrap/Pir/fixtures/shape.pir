# The slice in PIR as spec/pir.md §7 gives it, with the rest step of 32a7ec74d2 (design/claude/core.md §9 is its dated first form). The scalar form-A program is design/probes-spec/T1/slice.puck.
# Canonical text: the printer gives these instructions without the comments (law pir/shape).
module shape

# The draw pass's push block, laid out by the gpu rule (std430): spec/vectors/layout/push-draw.
push draw size 32 {
  0 at: vec2<f32>
  8 size: f32
  16 color: vec4<f32>
}

# tick(self, env), the Puck ABI (spec/abi.md §1). self is shape's block: pos at 0, vel at 16 (layout/slice-shape).
# env is its TickEnv: read[0], at env + 24, points at the seat pad's Stick (x, y snorm16; buttons u16).
#   vel = vel * drag + steer.dir * accel - clamp(vel, (-unit, -unit), (unit, unit)), unit = 2^-16
#   pos = clamp(pos + vel, (-1, -1), (1, 1))
fn @tick(%self: ptr, %env: ptr) -> () effect sim {
  %pos = load vec2<fixed>, %self + 0
  %vel = load vec2<fixed>, %self + 16
  %steer = load ptr, %env + 24
  %sx = load snorm16, %steer + 0
  %sy = load snorm16, %steer + 2
  %dx = convert fixed, %sx
  %dy = convert fixed, %sy
  %dir = vec vec2<fixed>, %dx, %dy
  %drag = const fixed 0.9
  %accel = const fixed 0.004
  %slowed = mul %vel, %drag
  %push = mul %dir, %accel
  %pushed = add %slowed, %push
  %ulo = const vec2<fixed> (-0.00002, -0.00002)
  %uhi = const vec2<fixed> (0.00002, 0.00002)
  %step = clamp %vel, %ulo, %uhi
  %vel2 = sub %pushed, %step
  %moved = add %pos, %vel2
  %lo = const vec2<fixed> (-1, -1)
  %hi = const vec2<fixed> (1, 1)
  %pos2 = clamp %moved, %lo, %hi
  store %pos2, %self + 0
  store %vel2, %self + 16
  return
}

# The vertex shader: three corners around 'at', scaled by 'size'.
#   corner = ((i - 1) * 0.5, if i == 1 then 0.5 else -0.5)
fn @draw_vertex(%i: i32 @vertex_index) -> (vec4<f32> @position) effect gpu stage vertex push draw {
  %one = const i32 1
  %im1 = sub %i, %one
  %fx = convert f32, %im1
  %half = const f32 0.5
  %x = mul %fx, %half
  %top = eq %i, %one
  %up = const f32 0.5
  %down = const f32 -0.5
  %y = select %top, %up, %down
  %corner = vec vec2<f32>, %x, %y
  %size = push draw.size : f32
  %at = push draw.at : vec2<f32>
  %scaled = mul %corner, %size
  %xy = add %scaled, %at
  %px = extract %xy, 0
  %py = extract %xy, 1
  %z = const f32 0
  %w = const f32 1
  %p = vec vec4<f32>, %px, %py, %z, %w
  return %p
}

# The fragment shader: the push block's colour.
fn @draw_fragment() -> (vec4<f32> @location(0)) effect gpu stage fragment push draw {
  %c = push draw.color : vec4<f32>
  return %c
}
