# Independent slice checks

From `experimental/vNext` after the Release build, run the probes with
`dotnet run --project bootstrap/Laws -c Release --no-build -- probe/`.
The law project compiles these test files. No product depends on them.

- `Decode.cs` consumes the packed bytes in [image](../../spec/image.md) §2 and [input](../../spec/input.md)
  §2 and §5. It knows the seat and port shapes of the fixture plans. `Compare.cs` checks the file's expected
  outcome, then compares every decoded field or refusal code with Formats. This includes nonempty tables,
  unwind rows, slot dimensions, a repeated route, a changed route, and a command omitted for neutrality.
- `hand.pir` uses a two-lane SNORM load and conversion and an independently written fragment entry.
  `probe/pir-hand` parses, verifies, prints, parses and verifies again, checks stable printing, and runs the
  tick against the reference for 600 ticks. It uses the vector layouts in [pir.md](../../spec/pir.md) §7.
- [The complete world](T1/slice.puck) uses the surface in [lang.md](../../spec/lang.md) §1. To check it,
  build `design/syntax/checker/Syntax.csproj` in Release and run
  `dotnet design/syntax/checker/bin/Release/net11.0/Syntax.dll a design/probes-spec/T1`.
  The checker uses T1 for the local topology and requires the names Mover, stick, step and Zone.
  It checks syntax and types. The motion here is the velocity-based slice, independent of T1's exercise values.

## What the source means

| Source | Meaning and defining section |
|---|---|
| `module Mover`, `input stick: Stick`, `Zone`, `seat pad`, `Mover(stick = pad)` | One instance. The command is two snorm16 axes and u16 buttons. The input read points to the seat. See lang §1, plan §3, input §2, layout/stick. |
| `rate 60`, `cpu 64 KiB`, `gpu 1 MiB` | 60 ticks per second, 65536 and 1048576 bytes declared. See plan §2 and budget §§2–3. |
| `state`, `fixed`, defaults, `const step` | Four zero i64s at 0, 8, 16, 24. The constant is raw 262. See layout §§2, 4–5 and arithmetic §2. |
| `tick`, `stick.x`, `stick.y`, products, sums, `clamp`, unary minus | SNORM to wide fixed. Multiply velocity by raw 58982 and axis by 262, rounding each product before adding. Store velocities first, then add them to positions and clamp to ±65536. See lang §1 and arithmetic §2. |
| `pass`, `graphics`, `screen`, `clear`, `push`, `shown`, `f32x2`, `f32x4` | Clear to opaque black. The shown pair is at push offset 0 and linear RGBA at 16. See frame §§3–4 and layout §§2, 10. |
| `vertex`, `vertex_index`, `corner`, pair addition, `position`, `fragment`, `color0`, `draw 3` | Add the per-index offset to the centre, append z = 0 and w = 1, return the push colour. See frame §3 and pir §§3, 5. |

The two fixtures exercise different interfaces. The source uses four scalar fields, the vector plan uses two
named pairs. The shape bytes agree but their descriptors cannot have the same hash (layout §5). The source
uses a built-in triangle and two push members. The PIR fixture has an extra size member, and frame/slice
uses a different clear colour. Do not compare a compiler's hashes for this source with the vector plan.

## Adding spin at tick 2

`probe/switch-spin` in [Spin.cs](Spin.cs) starts with [state/slice-tick1](../../spec/vectors/state/slice-tick1.hex)
and branches from the 600-tick trace. All offsets below are decimal. Ranges are half-open. The epoch is 0.
The edit adds `spin: fixed = 0` and updates it by `stick.x * 0.01` after the motion rule (`spec/pir.md` §7).

1. Prepare [plan/slice-spin](../../spec/vectors/plan/slice-spin.hex) against plan/slice. Its 565 bytes are
   32 header, 371 sim, 60 present and 102 budget. The shape descriptor grows from 32 to 40 bytes.
   With readiness established, seal [input/slice-spin](../../spec/vectors/input/slice-spin.hex) (input §6).
2. In the 61-byte input, [0,8) is tick 2, byte 8 is 01 and [9,41) contains SHA-256 of the complete new plan.
   [41,43) is zero routes. [43,49) is one command, seat 0, length 6. [49,55) is `01 80 00 40 01 00`
   (−32767, 16384, buttons 1). The final six zero bytes count samples, events and acks.
3. In the plan, [315,319) is one migration and [319,351) names the old arena digest. [351,355) is count 3.
   At 355, 371 and 387 each op starts with `01 00 00 00` then three u32s. Copy (0,0,6), (64,64,16),
   (80,80,16) into the fresh defaults. The new spin at [96,104) stays zero. At this point all 4096 bytes
   match the predecessor, which remains untouched. There are no prev copies (plan §§4, 6).
4. Clear [0,6) and apply the new command. The fixed axes are −65536 and 32769. Raw velocity (262,0)
   becomes (−27,131), position (262,0) becomes (235,131), and spin becomes −655. The entire arena is
   zero except the command and these bytes starting at 64, grouped as x, y, vx, vy, spin.

   ```text
   eb00000000000000 8300000000000000 e5ffffffffffffff 8300000000000000 71fdffffffffffff
   ```

5. Hash the single 4096-byte block. Layout §9 uses the new sim hash and input §3 uses the new full plan
   hash and all 61 input bytes, including the switch. The values are pinned in the law, the chain calculated independently. The law
   also writes out the 106 bytes under the state hash from the text of Layout §9 and hashes them without `StateHash`; the XXH3 under both is
   Formats', which `xxh3/reference` holds to xxHash's published values.

   ```text
   block  2a51f234824e1b3432feee0e85b5efbb
   state  e0d1ce95a77f72f3b3ba137b333cd24c
   chain  1c9199b164c40693f833a09ab4d8255c185398e61030a6d7eb2cd3a4f1267364
   ```

6. The present schema is unchanged. Copy [64,80) from the old and new arenas into the slot at offsets
   64 and 80 respectively. Previous-valid is 1. Neither velocity nor spin reaches the frame.
