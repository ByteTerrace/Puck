# C · One module and its worlds

Use the order and punctuation shown. Whitespace is flexible. Names are case sensitive (ASCII letters, digits and underscore, no leading digit). Use distinct names. Built-ins need no imports. Give state fields distinct positive ids. Keep State, View and the modes and annotations shown.

### 1 · Local lift

```puck
module Lift {
  const stride: q48<m> = 0.01m
  state State {
    @id(1) height: q48<m> = 0m,
    @id(2) offset: q48<m> = 0.1m
  }
  view View { at: vec2<q48<m>> }
  tick rise(mut s: State, in lever: Stick, out v: View)
    @phase(integrate) @budget(ops: 128) {
    s.height = clamp(s.height + q48::from_q15(lever.y) * stride, -1m, 1m)
    v = View { at: vec2(s.offset, s.height) }
  }
  render_pass paint(in v: View, out col: ColorAttachment<RGBA8>)
    @place(gpu) @budget(ops: 256) {
    push { point: vec2<f32> = float2(v.at), ink: vec4<f32> = vec4(0, 1, 1, 1) }
    vertex(i: u32) -> vec4<f32> { return vec4(corner(i) + point, 0, 1) }
    fragment() -> vec4<f32> { return ink }
  }
}
world Hall(rate: 60 Hz) {
  seat pad: Stick
  use lift = Lift
  bind lift.lever = pad
  budget { cpu: 64 KiB, gpu: 1 MiB }
}
```

Tick updates only mutable state in order, then emits the view. Unwritten fields persist. Convert read-only stick components `lever.x` and `lever.y` with `q48::from_q15` to −1 through 1. Use parentheses, unary minus, multiplication before addition and subtraction, and `clamp(value, low, high)`.

Suffix whole or decimal metres with `m`. Fixed point saturates and rounds to nearest, ties to even. Use `wide(value)` to widen narrow Q16.16 to Q48.16 before arithmetic and `narrow(value)` to saturate back. Numeric defaults are required for all fields and initialize additions. Constant edits preserve state.

Only presentation uses floats. The view widens narrow coordinates automatically. Push the horizontal, vertical pair (one screen unit per metre) and RGBA vector. For indices 0 to 2, `corner` supplies triangle offsets. Append depth and w. The pass draws three vertices on opaque black.

### 2 · Narrowing and renaming

Change the offset declaration and insert the migration between tick and pass. Assign every field once from the previous layout.

```puck
@id(2) offset: q16<m> = 0.1m
migrate from previous(old: State) -> State {
  height = old.height,
  offset = narrow(old.offset)
}
```

At the next edit remove that migration. Ids carry identity. To rename height, write `@id(1) level: q48<m> = 0m` and use level for its state references. Never recycle an id.

### 3 · Remote lift

Replace the local world with these two. Each declares ticks per second and CPU and GPU limits. Export the seat directly. Bind the input to a typed port sampling the newest completed export, at least one tick late.

```puck
world Pilot(rate: 60 Hz) {
  seat pad: Stick
  export drive: Stick = pad
  budget { cpu: 64 KiB, gpu: 1 MiB }
}
world Hall(rate: 60 Hz) {
  port link: Stick from Pilot.drive
  use lift = Lift
  bind lift.lever = link
  budget { cpu: 64 KiB, gpu: 1 MiB }
}
```
