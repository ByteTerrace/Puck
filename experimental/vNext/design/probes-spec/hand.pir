module hand

push draw size 32 {
  0 at: vec2<f32>
  8 size: f32
  16 color: vec4<f32>
}

fn @tick(%shape: ptr, %env: ptr) -> () effect sim {
  %pad = load ptr, %env + 24
  %axes = load vec2<snorm16>, %pad + 0
  %direction = convert vec2<fixed>, %axes
  %scale = const fixed 0.004
  %impulse = mul %direction, %scale
  %old = load vec2<fixed>, %shape + 16
  %drag = const fixed 0.9
  %damped = mul %old, %drag
  %pushed = add %damped, %impulse
  %least = const vec2<fixed> (-0.00002, -0.00002)
  %most = const vec2<fixed> (0.00002, 0.00002)
  %rest = clamp %old, %least, %most
  %velocity = sub %pushed, %rest
  store %velocity, %shape + 16
  %position = load vec2<fixed>, %shape + 0
  %moved = add %position, %velocity
  %lo = const vec2<fixed> (-1, -1)
  %hi = const vec2<fixed> (1, 1)
  %bounded = clamp %moved, %lo, %hi
  store %bounded, %shape + 0
  return
}

fn @paint() -> (vec4<f32> @location(0)) effect gpu stage fragment push draw {
  %rgba = push draw.color : vec4<f32>
  return %rgba
}
