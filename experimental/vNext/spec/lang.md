# The language: one page

The surface of vNext's language for the slice, normative for the compiler's parser (P1). Chosen by the syntax test
(`../design/syntax/results.md`, form A); its semantics are `../design/choice.md` decision 20, field identity is
`layout.md` §5 (names, with `from` lineage), and every number's exact meaning is `arithmetic.md`. It grows with the
language, one construct at a time, each with its diagnostic. A diagnostic has a code (one letter, three digits), the
problem in one sentence and a fix the tools can apply.


The order and punctuation shown are the grammar; whitespace is flexible. Names are case sensitive (ASCII letters, digits and underscore, no leading digit). Use distinct names. Built-ins need no imports. The slice uses one input, state block, constant, tick and pass per module.

### 1 · Local lift

```puck
module Lift
input lever: Stick
state {
  height: fixed = 0
  offset: fixed = 0.1
}
const stride: fixed = 0.01
tick {
  height = clamp(height + lever.y * stride, -1, 1)
}
pass paint: graphics(screen, clear = (0, 0, 0, 1)) {
  push { at: f32x2 = (shown(offset), shown(height)),
         ink: f32x4 = (0, 1, 1, 1) }
  vertex(i: vertex_index) -> position {
    (corner(i) + at, 0, 1)
  }
  fragment -> color0 { ink }
  draw 3
}

world Hall {
  rate 60
  seat pad: Stick
  Lift(lever = pad)
  budget { cpu 64 KiB, gpu 1 MiB }
}
```

The block sets the effect. In a tick, read state, input and constants by name. Assign only state. Assignments take effect immediately. An unassigned field keeps its value. Stick components like `lever.x` and `lever.y` are normalized to −1 through 1. Use parentheses, unary minus, multiplication before addition and subtraction, and `clamp(value, low, high)`.

Write whole or decimal numbers without suffixes. Context supplies the type. Simulation uses saturating fixed point in metres, wide `fixed` (Q48.16) or narrow `fixed32` (Q16.16). Round to nearest, ties to even. Use `wide(value)` before arithmetic on a narrow field and `narrow(value)` to saturate back. Every state field needs a numeric default. A new field starts there. Changing a constant leaves live state alone.

Only the pass uses floats. In the push block, `shown` converts a state snapshot to screen units (one per metre). Push a pair in horizontal, vertical order and an RGBA tuple. The vertex result joins a pair with depth and w. For indices 0 to 2, `corner` supplies a triangle's three offsets. The fragment result colours it. Use the screen and draw settings shown.

### 2 · Narrowing and renaming

Change the offset declaration and insert the migration between the tick and pass. Assign every field once from the previous layout.

```puck
offset: fixed32 = 0.1
migrate {
  height = old.height
  offset = narrow(old.offset)
}
```

At the next edit remove that migration. Names carry identity. To rename height, write `level: fixed = 0 from height` and use level for its state references. Keep that lineage on later edits.

### 3 · Remote lift

Replace the local world with these two. Each declares ticks per second and CPU and GPU limits. Export the seat directly. Bind the input to a typed port sampling the newest completed export, at least one tick late.

```puck
world Pilot {
  rate 60
  seat pad: Stick
  export drive: Stick = pad
  budget { cpu 64 KiB, gpu 1 MiB }
}
world Hall {
  rate 60
  port link: Stick from Pilot.drive
  Lift(lever = link)
  budget { cpu 64 KiB, gpu 1 MiB }
}
```
