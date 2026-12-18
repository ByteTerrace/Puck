module hand

push draw size 32 {
  at: vec2<f32> @0
  size: f32 @8
  color: vec4<f32> @16
}

sim fn @tick(%shape: ptr, %env: ptr) -> () {
  %pad = load ptr, %env + 24
  %axes = load vec2<snorm16>, %pad + 0
  %direction = convert vec2<fixed>, %axes
  %scale = const fixed 0.004
  %impulse = mul %direction, %scale
  %old = load vec2<fixed>, %shape + 16
  %drag = const fixed 0.9
  %damped = mul %old, %drag
  %velocity = add %damped, %impulse
  store %velocity, %shape + 16
  %position = load vec2<fixed>, %shape + 0
  %moved = add %position, %velocity
  %lo = const vec2<fixed> (-1, -1)
  %hi = const vec2<fixed> (1, 1)
  %bounded = clamp %moved, %lo, %hi
  store %bounded, %shape + 0
  return
}

gpu fragment fn @paint() -> (vec4<f32> @location(0)) push draw {
  %rgba = push draw.color : vec4<f32>
  return %rgba
}
