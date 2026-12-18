# B · One module and its worlds

Use the order and punctuation shown. Whitespace is flexible. Names are case sensitive (ASCII letters, digits and underscore, no leading digit). Use distinct names. Built-ins need no imports. Tag each command, state, tick, view, pass, instance, export and import with a positive number unique per kind in its scope. Other declarations take none. References omit tags.

### 1 · Local lift

```puck
module Lift {
  command lever#1: Stick
  state height#1: fx = 0fx
  state offset#2: fx = 0.1fx
  const stride = 0.01fx
  tick rise#1 prev(height) read(lever) write(height) {
    height = clamp(prev.height + axis(lever).y * stride, -1fx, 1fx)
  }
  view point#1 read(offset, height) = float2(offset, height)
  pass paint#1 raster(vertices=3, samples=1)
    read(point) write(surface.clear(0f, 0f, 0f, 1f)) {
    push { at: f32x2 = point, ink: f32x4 = (0f, 1f, 1f, 1f) }
    vertex(i) { return clip(corner(i) + at, 0f, 1f) }
    fragment() = ink
  }
}
world Hall {
  rate 60
  seat pad: Stick
  use Lift as lift#1
  bind pad -> lift.lever
  budget { cpu 64KiB gpu 1MiB }
}
```

List accesses in comma-separated sets. Put new fields in every set that uses them. Tick reads previous state via `prev`, current input via `read` and assigns only `write` state. Constants need no entry. Unwritten fields persist. Add state declarations before the constant. Stick components `axis(lever).x` and `axis(lever).y` range from −1 to 1. Use parentheses, unary minus, multiplication before addition and subtraction, and `clamp(value, low, high)`.

Suffix whole or decimal values in metres with `fx` (wide Q48.16) or `fx32` (narrow Q16.16). Arithmetic saturates and rounds to nearest, ties to even. Use `wide(value)` before arithmetic on narrow state and `narrow(value)` to saturate back. Each field requires a numeric default for additions. Constant edits preserve state.

Only presentation uses floats (suffix `f`). The view converts current state to screen units (one per metre). Push its horizontal, vertical pair and an RGBA tuple. For indices 0 to 2, `corner` supplies triangle offsets. Clip appends depth and w. Use the raster settings shown.

### 2 · Narrowing and renaming

Change the offset declaration and insert the migration between tick and view. Assign every field once from the previous layout.

```puck
state offset#2: fx32 = 0.1fx32
migrate from previous(old: Old) -> New {
  height = old.height
  offset = narrow(old.offset)
}
```

At the next edit remove that migration. Tags carry identity. To rename height, write `state level#1: fx = 0fx` and use level for its state references. Never recycle a tag.

### 3 · Remote lift

Replace the local world with these two. Each declares ticks per second and CPU and GPU limits. Export the seat directly. Bind the input to a typed import sampling the newest completed export, at least one tick late.

```puck
world Pilot {
  rate 60
  seat pad: Stick
  export drive#1: Stick = pad
  budget { cpu 64KiB gpu 1MiB }
}
world Hall {
  rate 60
  import link#1: Stick from Pilot.drive
  use Lift as lift#1
  bind link -> lift.lever
  budget { cpu 64KiB gpu 1MiB }
}
```
