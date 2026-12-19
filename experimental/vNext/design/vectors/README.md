# Vectors by name

The owner's decision: an author names the vector; an operation without a quick form is refused, for a position in a tick as for a list; AVX-512 waits. "Auto vectorization later when it makes
sense": no loop becomes vectors in silence. The first design, its sketches and its C probe stand in history at `47776839fd`.

XXH3's lanes, for the 30 lines of `Xxh3.accumulate`:

```puck
struct Lanes { low: u64x4, high: u64x4 }

fn mix(sum: u64x4, data: u64x4, key: u64x4) -> u64x4 {
  let m = data ^ key
  return wrap(sum + (data.y, data.x, data.w, data.z) + (m & 0xffffffff) * (m >> 32))   // both factors fit 32 bits: one multiply
}
fn accumulate(sum: Lanes, stripe: [u8; 64], under: [u8; 64]) -> Lanes {
  return Lanes(
    low = mix(sum = sum.low, data = load(u64x4, stripe), key = load(u64x4, under)),
    high = mix(sum = sum.high, data = load(u64x4, stripe[32..]), key = load(u64x4, under[32..])))
}
```

## Who would use them

Nanoseconds on the Deck: what `puckc` emits today, and the same work by hand in AVX2 ([program](measured/VecTimes.cs), [figures](measured/results.txt)).

| Function | How often | Today | 32 bytes | Needs |
|---|---|---:|---:|---|
| `Xxh3.accumulate`, `scramble` (4 KiB) | each block of each world's arena, each tick | 358 | 109 | `u64x4`: `load`, `+ ^ & >>`, 32-bit halves multiplied, lanes put together |
| `Seine`: ripples (2,356 cells) | each tick | 3,810 | 242 | `u16x16`: from 16 bytes and back, `+ << >>`, `sat(a - 1)` |
| `Seine.crosses` (127 chords, one fish) | 32 a tick | 202 | 116 | `fixed64x4`: `- *`, `bits(a > b)`, lanes put together |
| `Seine`: grass (256 blades) | each tick | 519 | 13 | `u8x32`: `+ - & <<`, `min max`, `sat(a + b)` |
| `Bytes.equal` (a digest) | 100 callers, none hot | 15 | 1 | `u8x32`: `load`, `bits(a == b)` |
| `Bytes.copy_wide` (60 KiB) | a save, once a minute | 2,290 | 1,120 | `u8x32`: `load`, `store` |

XXH3 comes first, since every world pays it. The second world (`Seine`) would go from 16.2 us a tick to 5.6, of the 200 it may take, its 15 blocks' hash counted. The 109 ns are
the lanes without the merge at the end. The last two rows come with `u8x32` and are no reason for it.

## The types

Kind, bits, lanes. Up to four lanes they are what they are today, in state too. `u8x16`, `u8x32` and `u16x16` are new: locals, parameters and results inside a module,
never state, exports or foreign calls. `fixed64x4` is one type, for a place in a world and for four numbers of a list:

| `fixed64x4` | In a tick and in a node | In a shader |
|---|---|---|
| itself | a local, a field of state | none: `shown(v)` gives `float32x4`, with all that floats have |
| `+ -`, `abs min max clamp round floor` | yes, saturating as `fixed64` does | |
| `a * b` | where one of two quick forms is proved | |
| `a / b`, any other `a * b` | refused; the fix writes the lanes, `(a.x / b, a.y / b, ...)` | |
| `bits(a < b)` | yes | |
| `(a.x, b.x, a.z, b.z)` | where one or two instructions do it | |
| `load(fixed64x4, list[i..])` | yes | |
| `store(fixed64x4, &list[i..], v)` | a node; a tick into its own state, once ticks have arrays | |

**The quick products.** One factor proved from 0 to 32,767, and the product to fit: 10 instructions. Or both within ±32,767: 7. Each was exact on some two million random pairs, ties
among them. `fixed64x2` and `x3` keep the same rule, or one word would mean two things, and to allow more later breaks nothing. It refuses nothing in the slice. In the second world, by reading, it refuses `disk`'s
division, `snap`'s `p * 256` and `Ocean`'s `* strength`, until a `clamp` proves more or the lanes are written.

## The rules

- **In each lane** an operation means what it means alone, `wrap` and `sat` too, and ranges are proved for all. A scalar beside a vector stands in every lane. A shift is by one constant.
- **No masks.** Vectors are compared only in `bits(a < b)`, a `u32` whose bit 0 is the first lane. `popcount`, `tzcnt`, `&` and `^` do the rest. Choosing lane by lane waits for a function that needs it.
- **Memory** is views: `load` and `store` at any element, proved inside or with an `else`. Views may overlap, so nothing is moved across a store.
- **A tail** is a plain loop. Padded to a whole vector it loses at 32 bytes: 17.2 ns against 14.0 with the loop, for texts of 1 to 60 bytes (at 16 bytes 14.0 and 15.7). Where doing some
  elements twice gives the same answer, the last vector may lie over the one before: the ripples' 62 columns are four of 16.
- **Refused** is at compile time, with a fix, and never a hidden loop over lanes.

## `compress`, drawn anew

The first one asked for room and stored just what was kept, and 32 bytes lost to 16: 1.22 ns a number against 1.08. The masked store was why: in one and the same loop it takes 0.84, a whole
store 0.15, and 0.27 at 16 bytes. So `compress` no longer stores. It puts the lanes whose bit is set first, then the others, both in order, so every lane is defined:

```puck
let few = bits(numbers < limit)
store(u32x8, &to[n..], compress(numbers, few))   // 8 places, proved
n = n + u64(popcount(few))
```

It runs while 8 places are left and a plain loop does the rest, so a list with just enough room is still filled (0.16). **No function in `src/` or the second world filters a list,** so it waits, with
`u32x8`, for one that does. `unzip` goes: only hex digits used it, at 73 ns a digest, a few times a launch.

## What the compiler learns, XXH3 first

1. PIR: more than four lanes, `bits`, proofs per lane. The interpreter learns each operation with its first user, and emitted code is held to it.
2. `Packed.cs` knows only `u32x4` and does lane by lane what it has no form for; that way ends. Values get 32-byte homes, spills and moves, and upper halves are cleared before SSE code (SHA-256).
3. A function that takes or gives a vector is always inlined, so no ABI changes.

Then `u8x32` with `Bytes`; `u16x16` and `fixed64x4` with the second world, once ticks have arrays.

**Being measured,** in a study of its own: five named operations. A byte looked up in a table of 16, a random number scaled to 0..N without a division, marking what stands between pairs,
multiplying pairs and adding, and a loop over a mask's set bits.

**Not known:** what `puckc` will reach (the 32-byte column is .NET's compiler); Intel and Windows; the second world's real wakes (its loops ran as node code over made-up data, where the
plain chord loop gains by leaving early).
