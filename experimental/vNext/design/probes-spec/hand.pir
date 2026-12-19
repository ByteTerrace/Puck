module hand

push draw size 32 {
  0 at: float32x2
  8 size: float32
  16 color: float32x4
}

fn @tick(%shape: ptr, %env: ptr) -> () effect sim {
  %pad = load ptr, %env + 24
  %axes = load snorm16x2, %pad + 0
  %direction = convert fixed64x2, %axes
  %scale = const fixed64 0.004
  %impulse = mul %direction, %scale
  %old = load fixed64x2, %shape + 16
  %drag = const fixed64 0.9
  %damped = mul %old, %drag
  %pushed = add %damped, %impulse
  %least = const fixed64x2 (-0.00002, -0.00002)
  %most = const fixed64x2 (0.00002, 0.00002)
  %rest = clamp %old, %least, %most
  %velocity = sub %pushed, %rest
  store %velocity, %shape + 16
  %position = load fixed64x2, %shape + 0
  %moved = add %position, %velocity
  %lo = const fixed64x2 (-1, -1)
  %hi = const fixed64x2 (1, 1)
  %bounded = clamp %moved, %lo, %hi
  store %bounded, %shape + 0
  return
}

fn @paint() -> (float32x4 @location(0)) effect gpu stage fragment push draw {
  %rgba = push draw.color : float32x4
  return %rgba
}
