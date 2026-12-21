# 8. The graphics card works, not only draws

## The path

Follow `shown(light.glow[y][x])` in `worlds/nightshift/keeper.puck:162`. Paths below start under `bootstrap/`.

- `Compiler/Front/Lexer.cs:194` reads names. `Parser.cs:825` builds the pass and stages (`Syntax.cs:8`).
- `Checker.cs:491` visits passes. `Checker.Statements.cs:1837,2008` declares them and gives `n` the range `0..777`. `Checker.Calls.cs:1902,1755,1705` finds the owner's field and its strides. `Checker.Expressions.cs:1318` proves both indices.
- `Checker.Calls.cs:1836` makes a `Sampled` (`Bound.cs:141`) with stored type `u8`, result `u32` and range `0..=12`. `Bound.cs:327` lays out each sampled field once per pass.
- `Compiler/Lower/Lowering.cs:172,911,935,992` makes the entry, byte offset, `PushLoad`, `ShownLoad`, shift and mask. `Values.cs:736` removes dead instructions. `Pir/Verifier.cs:174,216,370` checks bindings, types and reads.
- `Compiler/Products/Build.cs:228` links reachable bodies and caches shader bytes. `SpirV/Backend.cs:14` verifies, lowers and checks the graph. `Lower.cs:240,246` emits loads and inlines calls. `Emitter.cs:106,156` emits binding zero, `OpAccessChain` and `OpLoad`. `GpuRules.cs:31` checks the words.
- `Compiler/Products/Compose.cs:277` makes presentation copies and `Formats/FrameProgram.cs:21` writes the program. `src/node/scheduler.puck:1216–1230` copies both ticks. `src/node/frames.puck:137,221` prepares and executes. `src/gpu/drawing.puck:701,855,949` makes pipelines, snapshots and draws.

## Three programs and their meaning

**1. Scale a marker exactly.** `shown_exact` takes the latest stored value. Existing interpolation stays unchanged.

```puck
module Marker
state { radius: fixed64 = 0.75 zoom: fixed64 = 1 }

pass marker: graphics(screen) {
  vertex(i: vertex_index) -> position {
    let r: fixed64 = shown_exact(radius) * shown_exact(zoom)
    return (corner(i) * float32(r), 0, 1)
  }
  fragment -> color0 { (1, 0.8, 0.2, 1) }
  draw 3
}
```

Two `Sampled` values become pairs of shown words joined into `i64`, then raw fixed values. `Operate` becomes PIR `mul` (`Lowering.cs:683,737`).

**`fixed64` multiplication.** Emit [OpSMulExtended](https://registry.khronos.org/SPIR-V/specs/unified1/SPIRV.html#OpSMulExtended) on signed 64-bit raw operands. Extract low and high words. Arithmetic-shift the pair right 16 for floor quotient `q`. With `r = low & 65535`, increment when `r > 32768` or `r == 32768` and `q` is odd. Carry into the high word before clamping to `[-9223372036854775807, 9223372036854775807]`. This handles negative ties too (`Formats/Fixed.cs:20,38,66`). `unit64` shifts 62 and admits MIN. Compound formulas retain `Lower/Formulas.cs:558` and round once after accumulation.

**2. How many pages exceed each allowance?**

```puck
module Meters
import Wholes
state {
  bytes: [u64; 64]
  allowance: [u64; 64]
}

pass excess: compute(64) {
  kernel(i: element_index) -> u64 {
    let pages = Wholes.ceil_divide(a = shown_exact(bytes[i]), b = 4096)
    return sat(pages - shown_exact(allowance[i]))
  }
}
```

The checker specializes `Wholes.ceil_divide` for `u64`. Its `Invoke` becomes an inlined branch, subtraction, unsigned division and addition. Saturating subtraction selects zero on borrow. Store two words per result. A later pass reads `excess[n]`.

**3. Night Shift's advancing light.** Before, `light.puck:23–30` and `keeper.puck:162`:

```puck
if walls[y][x] { next[y][x] = 0 continue }
var brightest: u8 in 0..=power = own.glow[y][x]
for i in 0..4 {
  let by = directions[i]
  let there = own.glow[y + by.y][x + by.x] else 0
  brightest = max(brightest, there)
}
next[y][x] = max(brightest - 1, 0)

// In floor
let glow = float32(shown(light.glow[y][x])) / Light.power
```

After, immediately before `floor` in Keeper:

```puck
pass spreading: compute(Greenhouse.area) {
  kernel(n: element_index) -> u32 {
    let x = n % Greenhouse.width
    let y = n / Greenhouse.width
    var b = shown(light.glow[y][x])
    b = max(b, shown(light.glow[y][max(x - 1, 0)]))
    b = max(b, shown(light.glow[y][min(x + 1, Greenhouse.width - 1)]))
    b = max(b, shown(light.glow[max(y - 1, 0)][x]))
    b = max(b, shown(light.glow[min(y + 1, Greenhouse.height - 1)][x]))
    return if shown(house.walls[y][x]) then 0 else max(b, 1) - 1
  }
}

// In floor
let glow = float32(max(shown(light.glow[y][x]), spreading[n])) / Light.power
```

Clamping a missing neighbour repeats the centre, already included in the maximum. This previews one spread step. The tick retains lamp replenishment and authoritative glow.

**How long?** Twelve source lines. I compiled the same six reads and arithmetic through a minimal vertex entry. `spirv-val` accepted **183 instructions, 3,408 bytes**. Expect roughly 200 instructions with dispatch guard and storage output. Today's complete floor vertex is 206 instructions, 3,632 bytes. `puckc ask Light.spread` estimates 3.2 µs on the Deck CPU. GPU time remains unknown.

## Execution and mistakes

Use existing PIR `compute local(64,1,1)` and `@global_id`. The checker proves `element_index` in `0..N`. Dispatch thirteen groups for 777 tiles. Guard the 55 excess invocations before any access. Add one `@element` result binding, lowered to a store at the invocation's own index. No arbitrary writes.

Allocate binding one per program slot with separate space per frame in flight. Dispatch before rendering. Insert compute-write to compute/vertex/fragment-read barriers. Skip dependent consumers when their snapshot is unavailable.

- `shown(light.glow[y][x + 1])` — **R005**, reproduced. “Cannot prove that index `x + 1` is inside `light.glow[y]`. The inferred range is `1..=37`. Valid indices are `0..=36`. Check `x + 1 < 37` before use.”
- Reading `spreading[n]` inside `spreading` — proposed **E003**. “`spreading` is still being computed. Read an earlier pass or the previous tick's state.”

## Files and agreements

- `Front/Parser.cs`, `Syntax.cs`, `Formatter.cs`, `Bound.cs`, `Checker*.cs`, `Formula.cs` for kernels, exact reads, ranges and eligibility. Coordinate `Checker.Generics.cs:517` with behaviour. Update `Symbols`, `Rename`, `Reference`, `Explain.Codes`.
- `Lower/Lowering.cs`, `Pir/{Model,Verifier,Interpreter,Parser,Text}.cs`, `SpirV/{Lower,Cfg,Ops,Assembler,Emitter,GpuRules}.cs` for bindings, wide arithmetic, constants and width-aware proofs.
- `Products/{Build,Relied,Shelf,Compose}.cs`, `Formats/{FrameProgram,Closure}.cs` for dependencies, products, offsets and validation. Preserve unused graphics bytes.
- `Vulkan/engine.txt`, regenerated `vulkan.puck`, `device.puck`, `drawing.puck`, GPU laws and interpreters, Keeper and `spec/{lang,pir,frame}.md`.

## Three plants

1. Round every midpoint upward. `spirv/values` and `gpu/values` compare raw products of ±1 and ±3 with 0.5 against PIR.
2. Admit index 777. `front/refused` rejects that literal. `gpu/values` checks a sentinel immediately following the output.
3. Omit the barrier. Extend `gpu/edits`' stand-in to require the dependency before the first consumer.

## Where I disagree

PIR already has compute entries (`Verifier.cs:191,211`), but forbids results. Wider types alone leave CPU memory, tables and faulting loops unavailable. Existing `SpirVMeaning.cs:40` treats every integer as 32 bits.

Require [shaderInt64](https://docs.vulkan.org/spec/latest/chapters/features.html) only for programs using it. Report “FRM10. This program needs 64-bit shader integers. Choose a supporting device or run headless.” Keep the previous program on refusal.

**No state readback in this part.** Keeper heat and moth behaviour consume glow (`keeper.puck:138`, `moths.puck:140,147`). Future readback needs a fixed delivery tick, saved pending inputs, identical CPU execution without a card or window, and replay independent of fence timing.

The baseline device was a 4070. Wide GPU results, driver compilation time, RADV, Intel and 2060 remain unverified. No feature changes or fixing commits.

**This page ends** when its part is built.
