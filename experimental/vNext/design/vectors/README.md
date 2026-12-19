# Vectors in the language: a design

Nothing here is built. [`pieces/`](pieces) has the six pieces, each by name and as a loop. [`measured/`](measured) has the program behind every time given here, and its [results](measured/results.txt).

**The answer.** Vectors by name, 32 bytes each, of the numbers the language has: `u8x32`, `u32x8`, `u64x4`, `fixedx4`. The operators, `wrap`, `sat`, comparisons and `if` we have work in every lane.
Five words are new: `bits`, `even`, `odd`, `pack`, `load_part`. An operation without a short form is refused, and never done a lane at a time in silence. No loop that the compiler must take. No AVX-512 yet.

## 1. What an author writes

The bodies, by name and as a loop:

```puck
  for i in 0..64 {                                             for i in 0..256 together {
    let across = bounce4(xs[i], vxs[i] * drag)                   let across = bounce(x[i], vx[i] * drag)
    xs[i] = across.at                                            x[i] = across.at
    vxs[i] = across.speed                                        vx[i] = across.speed
  }                                                            }
```

By name there are four lines more above it, `let xs = &[fixedx4; 64](x)` and its like, since a vector is an element of a view. All six, in nanoseconds on the 4070's 7800X3D, the middle of three runs at 33 to 42% load:

| Piece (lines by name, as a loop) | One at a time | The loop, clang 19 | gcc 13 | By name | What the loop's rules would need |
|---|---|---|---|---|---|
| A line's end 232 bytes on (12, 6) | 55 | left | left | **3.9** | a `return` inside, and what may be read past it |
| 64 hex digits (15, 15) | 51 | 3.9 | left | **3.2** | two read and one written each turn |
| Numbers below a limit, each (17, 10) | 0.27 | left | left | **0.081** | a place that depends on every turn before |
| Cells, each (16, 12) | 0.71 | 0.055 | taken | **0.051** | nothing more |
| Bodies with drag, each (19, 15) | 4.0 | 2.7 | left | **1.3** | a product of 128 bits taken apart |
| XXH3 of a page (21, 18) | 205 | 304, slower | left | **71** | turns that write each other's lane |

- **Reading.** The loop reads better where a world's author is, in cells and bodies. By name reads better where shuffling is the work: `even(a, b)` says what two strides hide.
- **Promising.** Two mature compilers agree on one loop of six. One makes XXH3 a half slower with vectors and says nothing (without them it is level again). Ours would refuse instead of hoping, but each rule in the last column is one that an author must know to mend a refused loop.
  By name the compiler proves only what views prove now. Loads and stores stay in the order written, so views that overlap do no harm.
- **Not both.** The loop would carry two of the six without rules made for them, and say again what names say. It can come later as a shorthand for them, when a world has a dozen such loops.

All twelve forms go through the checker of `desktop-2060-views-build`: the loops whole, the named ones as one lane sees them ([`one-lane.py`](measured/one-lane.py)), with every proof that 32 bytes lie inside. Four planted mistakes are refused.

## 2. Types and operations

**A type** is 32 bytes of one number: lanes of 1, 2, 4 or 8 bytes, the first at the lowest address. Four carry the six pieces. `u16x16`, the signed ones and `fixed32x8` follow the same rules when something asks.
Comparing gives a mask, `boolx32`, `boolx8` or `boolx4`: one bool for each lane, and no number. `vec4<u32>` stays for the SHA steps. The CPU has no lanes of `f32`.

| Written | Means, for every lane | AVX2 instructions |
|---|---|---|
| `v + 1` | a number beside a vector stands in every lane | 1 |
| `+ -`, `wrap`, `sat`, `min max abs clamp` | `arithmetic.md`, as alone. One range covers all lanes | 1 to 8 |
| `fixedx4 + -` | exact, then held to ±(2^63 − 1) | 9 |
| `u32x8 *`, `u64x4 *` | the same. One instruction where both factors are proved below 2^32 | 1 to 8 |
| `fixedx4 *` | exact, rounded once to even, saturated. One factor is proved from 0 to 1, or both within ±32,767 | about 10 |
| `& \| ^ ~`, `<< >>` by one count | a count is proved below the lane's width (`R004`), as today | 1 or 2 |
| `== != < <= > >=`, then `and or not` | a mask. Both sides are always worked out, which nobody can tell | 1 to 3 |
| `if m then a else b` | `a`'s lane where the mask's is true. Both are worked out, so `m` proves nothing about them: write `wrap(c - 48)` | 1 |
| `bits(m)` | a `u32`, lane 0 lowest, zeros above. `tzcnt` finds the first, `popcount` counts, `!= 0` is any | 1 |
| `even(a, b)`, `odd(a, b)` | lanes 0, 2, 4… or 1, 3, 5… of `a`, then of `b` | 2 to 4 |
| `(d.y, d.x, d.w, d.z)` | four lanes in another order, as `vec4<u32>` has it | 1 |
| `pack(v, m)` | the lanes the mask keeps, in order, then the others in order. Lanes of 4 or 8 bytes | 3 |
| `load_part(u8x32, v)` | as many lanes as `v` has, then zeros | a routine, 3 ns |
| `table[v]` | an entry for each `u8` lane, from a constant table of up to 16. The index is proved inside, as for one (`R005`) | 1 |

- **Nothing is left to the processor.** x86's shuffle gives zero for an index of 128 and up and wraps the rest; Arm's gives zero past the table. A proof means nobody meets either. Shifts likewise.
- **`pack` keeps the dropped lanes** because zeros cost 30% more on AVX2 (0.105 against 0.081 ns), and "unspecified" would be a hole in a replay.
- **Refused:** `/`, `%`, bytes times bytes, and `fixedx4` products outside those ranges. The message says which range to prove or how to go lane by lane. None of the six needs `table[v]`; writing hex does, and it costs no new word.
- **What worlds would add.** Drawstring's 4,096 edge tests a tick are `fixedx4` products within ±32,767, and Reef's ripple is piece 4. The terrarium's falling sand needs `zip`, which undoes `even` and `odd`. It waits for that world.

## 3. One meaning, several machines

- **AVX2 is the form,** on all five. The table above belongs in `spec/pir.md` with a column for each instruction set, and no operation but `load_part` may take more than 12 instructions in any. That is the promise about speed: what a processor lacks shows as a number there, the budget counts the largest, and nothing is a loop in disguise.
- **32 bytes, not 16.** At 16 the pieces take 1.35 to 2 times as long, and 0.7 ns less on texts under 60 bytes. Only two machines have 64.
- **AVX-512: not now.** Compiled for it, the same source is 1.4 times as fast on bodies, 1.3 on hex, 1.25 on the filter and level on the rest, on two machines of five. The Deck has none of it.
  The door is open. A slot filled when an image is mapped already chooses between two platforms' thunks (`spec/image.md` §2, kind 3), and could choose between two bodies: no branch, no new language, and a law that runs both on the same inputs.
- **AArch64** holds one in two 16-byte registers, so most operations are two instructions. `bits` is the dear one, about six by my estimate, and `bits(m) != 0` need not pay it.
- **Shaders** have none: graphics SPIR-V stops at four lanes (more takes `Vector16`, which needs `Kernel`), and the GPU already runs one program in many lanes. `E003` says so.

## 4. Where they live

- **In values:** `let`, `var`, a struct that is a value, parameters and results inside a module.
- **Not in state,** nor a struct in memory, an input, a push block, an export or a foreign call. State holds `[fixed; 256]`, and a machine's width stays out of layouts, hashes and migrations. An export takes views.
- **In memory, through a view.** `&[fixedx4; 64](x)` sees a `[fixed; 256]` as 64 vectors, which is new in views. `load(u8x32, v[at..])` takes 32 lanes from any place, proved inside or with an `else`.
- **Alignment is not asked.** Arrays 8 bytes off cost 7% at most, so frames need not align either.
- **The tail.** A state's array is made a multiple. For text, `load_part(u8x32, v)` gives as many lanes as `v` has and zeros after, and **reads no byte past the end**: it was run against a page that nobody may read, at every length to 130. Texts of 1 to 60 bytes take 8.1 ns so, and 8.6 a byte at a time. Writing a tail is a plain loop, as in piece 3.

## 5. The same bits everywhere

A tick may use all of it. Every operation is defined lane by lane in exact whole numbers, the width stands in the source, and nothing asks the processor, as the SHA steps and `cpuid` do.

Laws hold it there: the interpreter does each lane by itself, every byte operation is compared on all 65,536 pairs, random programs with vectors run both ways, and each piece is compared with its loop. A tick needs arrays first, and the right to write its own state through such a view, which is node's alone today.

## 6. What it costs in the compiler

The interpreter keeps lanes already, and a proved range covers them all. These break:

| Today | Where | Becomes |
|---|---|---|
| A vector is a register for each lane, `vec4<u32>` apart | `X64/Machine.cs:170` | one register |
| An operation without a packed form goes lane by lane, in silence | `X64/Packed.cs:99` | refused in the checker, for the new types |
| Packed or not: one slot or two | `X64/Allocator.cs:47` | a size of 8, 16 or 32, also where `land-codegen` joins registers |
| Whatever is in an xmm across a call lives in memory all its life | `X64/Allocator.cs:56` | the same: the ABI keeps none. So no calls in a hot loop |
| A call passes lanes as integers | `X64/Machine.cs:209` | a function that takes or gives a vector is always inlined, so the ABI does not change |
| SSE encodings | `X64/Assembler.cs:373` | VEX ones, which keep both operands. SHA's steps have only the old form, so `vzeroupper` goes before them |
| An operation is one lane's result | `Products/Cost.cs:28` | §3's table. A byte add would count 32, and no such function would pass the inliner's limit of 8 |
| Compare and select take scalars | `Pir/Verifier.cs:411` | lanes, and `vecN<bool>` |
| Constants are 64 bits in an instruction | `X64/Packed.cs` | 32 bytes in the const section |

**The order,** after `land-codegen` and views:

1. VEX encodings and homes by size. No language change; `f32` and packed code lose copies.
2. `u64x4`, loads, four lanes in order: **XXH3 2.9 times faster,** which every changed block of state pays each tick. No masks needed.
3. `u8x32`, comparisons, masks, `if`, `bits`, `load_part`: equal, length, line's end and blank in std.
4. `even`, `odd`, `table[v]`: hex, for manifests.
5. With arrays in a tick: `fixedx4` in simulation, and the budget's count.
6. `u32x8` and `pack`, when a world filters a list.

Each stands alone. After the second I would stop and measure on the Deck.

## 7. What I looked at

| | Taken | Left |
|---|---|---|
| [ISPC](https://ispc.github.io/ispc.html#data-races-within-a-gang) | warnings about slow forms, here made refusals | `foreach`: the author answers for races, and "it is possible to write ispc programs that compute different results when run with different gang sizes" |
| [Zig](https://ziglang.org/documentation/master/#Vectors) | vectors by name with the ordinary operators | what has no instruction is done "one at a time" without a word; no layout in memory |
| [Rust](https://doc.rust-lang.org/std/simd/struct.Simd.html), still nightly | `load_or_default`, which is `load_part` | operators that wrap unasked; zero for a wild index |
| [Highway](https://google.github.io/highway/en/master/quick_reference.html) | `Compress` as a partition; two bodies and a table to choose | a width known only when it runs; lanes and shifts that are "implementation-defined" |
| [Mojo](https://mojolang.org/docs/std/builtin/simd/SIMD) | nothing new | any power of two as a length, split over registers |
| [Halide](https://github.com/halide/Halide/blob/main/src/Schedule.h) | the choices for a tail: round up (state), guard (text) | a second language that says how the first one runs |
| [WebAssembly](https://github.com/WebAssembly/simd/blob/main/proposals/simd/SIMD.md) | one fixed width with one meaning everywhere | counts taken modulo the width. Its [relaxed](https://github.com/WebAssembly/relaxed-simd/blob/main/proposals/relaxed-simd/Overview.md) half gave that meaning up for speed |
| [LLVM](https://llvm.org/docs/Vectorizers.html) | nothing | guessing, with a check at run time whether arrays overlap |

The product of a wide `fixed` and a factor from 0 to 1 is Codex's (`design/instructions/codex.md` 3, branch `vnext-ideas-codex`), and XXH3 at 2.9 times agrees with their second measurement of Gemini's.

## What I am unsure of

- **One machine.** Zen 4 alone was timed. `build.sh` runs on Linux too, and the Deck should say whether 32 bytes beats 16 there.
- **clang's code, not ours.** The C has each operation by hand. `puckc`'s gains will be smaller at first, and the pieces themselves cannot run yet.
- **Intel with both encodings.** A 32-byte instruction followed by an old SSE one is said to be slow there. I could not measure it. The 2060 can, and it decides whether step 1 is needed or only tidy.
- **Always inlining** has no limit on size. I would count it on std before believing in it.
- **AArch64** is estimated, and so is the `fixedx4` product of two factors within ±32,767, which I did not time.
- **The lists in worlds are often structs,** `[Body; 256]` and not four arrays. This design makes the author choose arrays. Turning structs into arrays in the layout is another design, and changes hashes.

## Three questions for the owner

1. **By name alone, with no `together` loop?** It costs a world's author four lines of views on the bodies. I say yes.
2. **Refuse what has no short form?** `fixedx4 * fixedx4` without a range would be an error, though `fixed * fixed` needs none. I say yes: it is the only way that "in lanes" means fast.
3. **No AVX-512 until the Deck meets its budget?** It is up to 1.4 times as fast on two machines of five, for a second body of whatever uses vectors. I say yes.
