# Layout

Layouts are machine-independent. Blocks contain no pointers, code addresses or OS handles.

## 1. Blocks and rules

Each block's layout is described by a `PUCKLAY` product (§4) whose SHA-256 is its layout hash, under one of two rules:
- **`state` (1):** CPU state, `_world`, seat commands, export records and present blocks; allows every type except
  `float16` and `float32` (`LAY04`).
- **`gpu` (2):** push and uniform blocks (std430); allows `i32`, `u32`, `float32`, `float16` and their
  vectors, arrays and structs (`LAY04`).

## 2. Sizes and alignment

Scalar size and alignment are 1 (`bool` `0` or `1`, `u8`, `i8`),
2 (`u16`, `i16`, `snorm16`, `float16`), 4 (`u32`, `i32`, `fixed32`, `float32`), 8 (`u64`, `i64`, `fixed64`, `unit64`), and 16 (`u128`,
`i128`, low word first). With element size `s`, alignment `a`, and `round(x, a)` rounding up to a multiple of `a`:

| Type | Size | Alignment |
|---|---|---|
| `TxN` (`N = 2, 3, 4`), rule `state` | `N × s` | `a` |
| `Tx2` / `Tx3` / `Tx4`, rule `gpu` | `2s` / `3s` / `4s` | `2a` / `4a` / `4a` (a following scalar packs into `Tx3`'s fourth slot, as in std430) |
| `[T; N]` (`N ≥ 1`) | `N × round(s, a)` | `a` |
| struct | fields in declaration order at `round(previous end, field alignment)`; size `round(end, alignment)` | largest field alignment (1 if empty) |
| `pool<T, N>` (state only) | §3 | `max(8, a)` |
| `handle<pool>` (state only) | 8 (`u32 index`, `u32 generation`) | 4 |
| enum with values or `T?` (state only) | below | below |
| enum or set (state only) | its underlying integer type (`u8`..`i64`) | its underlying integer type |
| `stream` (state only; forbidden inside arrays or pools, `LAY14`) | 16 (`u64 state`, `u64 inc`, `spec/arithmetic.md` §4) | 8 |

For an enum with values, store the one-byte tag at offset 0. Let `a` and
`s` be the largest alignment and largest size among the payloads.
Reserve `s` bytes at `round(1, a)`. For an end offset up to 8, size and
alignment are the smallest power of two covering it. Otherwise align
to `max(8, a)` and round the size up to that alignment. Zero unused bytes.

## 3. Pools, handles, generations

`pool<T, N>` holds up to `N` values of `T`, with `W = ceil(N / 64)` and slot stride `round(s, a)`:

| Offset | Field |
|---|---|
| `0` | `occupancy: [u64; W]`: bit `i % 64` of word `i / 64` is 1 while slot `i` is live; bits `≥ N` are zero |
| `8W` | `generation: [u32; N]` |
| `round(8W + 4N, a)` | `slot: [T; N]` at `slots`. Total pool size is `round(slots + N × stride, max(8, a))` |

The occupancy bits and generations determine allocation without a free list. Insert into the lowest free slot whose
generation is below `0xFFFFFFFF`. Set its bit, increment its generation and return both index and generation. A full
pool returns none. Removal clears the bit and slot bytes but keeps the generation, retiring the slot at `0xFFFFFFFF`.
Generations start at zero. A handle `(i, g)` is live only in its named pool when slot `i` is occupied and has generation
`g ≠ 0`. The null handle is `(0, 0)`. The pool path must resolve within the block (`LAY13`).
Growing a pool zero-extends it. Shrinking to `M` refuses at the switch if any slot from `M` on is live. Clear handles
into the discarded range so stale handles cannot revive on regrowth.
Keep handles out of ports and exports (`LAY09`). The node refuses pools and handles (`NOD02`).

## 4. The layout descriptor

```
off  size  field
0    8     magic 50 55 43 4B 4C 41 59 01 ("PUCKLAY", version 1; LAY02)
8    4     rule: 1 state, 2 gpu
12   4     size of the block
16   4     alignment of the block
20   4     T, the number of type records
24   4     root: index of the root struct type, always T - 1
28   4     R, the number of default runs
32         T type records, then R default runs {u32 offset, u32 length, bytes[length]}, or, with bit 31 of the length set,
             {u32 offset, u32 length, u32 count, u32 stride, bytes[length]}: the same bytes count times, each a stride after the last
```

Each type record begins with `u8 kind` and three zero bytes except for kind 26 (`LAY01` on truncation).
- `1..14`: `bool u8 i8 u16 i16 u32 i32 u64 i64 fixed64 fixed32 snorm16 float16 float32` (no payload); `21`: `stream`; `22, 23`: `u128`, `i128`; `25`: `unit64`.
- `26` bounded scalar replaces the header with `u8 26, u8 kind, u16 0`, then inclusive low and high in the whole or fixed kind’s representation. Bounds apply per vector lane. They change layout and interface hashes but preserve size and alignment. Unrestricted scalars keep their encoding. Interface form 11 uses form 1’s kind and lane count followed by both bounds.
- `16` `TxN`, `17` `[T; N]`, `19` `pool<T, N>`: `u32 element`, `u32 N`.
- `18` struct: `u32 F`, `F` fields `{str key, str name, u32 type, u32 offset, u16 was_count, str was[]}`, `u16 retired_count, str retired[]`.
- `20` `handle`: `str pool` (field path in this block).
- `24` enum or set has `u32 element` (type index for `u8` through `i64`), then
  `u32 form` (0 enum, 1 set, 2 enum with values, 3 `T?`). Implicit numbers
  count from zero in declaration order as `u8`.

Kind 24 has two lists, live then retired, each `u32 count` followed by
these entries. Current enums have zero retired entries.

```text
str key, u64 number, u16 was_count, str was[was_count]   (sign-extend signed numbers)
forms 2 and 3 only:
  u32 type                         payload type index or 0xFFFFFFFF for none
  if type != 0xFFFFFFFF:
    u32 begins                     1 if migration may use the default, else 0
    u32 length, bytes[length]      initial payload, length 0 for all zeros
  u16 bare_count, str bare[bare_count]
```

`bare` lists aliases in `was` whose payloads are discarded (`LAY06`).
Even without payloads, any bare alias requires form 2.
Form 3 has exactly `none` (no payload) and `some` (T).

Start with a zero block. Default runs give the sorted maximal stretches of nonzero bytes inside it (`LAY12`).
Flatten nested arrays. If all elements are identical, nonzero and number at least two,
end any preceding run at the array boundary and encode the first element’s runs with
count and stride. Encode arrays inside an element literally.
State defaults must pass §8 with streams zero. Genesis seeds them by path (`arithmetic.md` §4).
For canonical bytes (`LAY99`), visit fields in declaration order and emit each structurally distinct type on its
first post-order visit. Every type index points backward (`LAY03`). Sort each enum list by number and use §2's
sizes, alignments and offsets (`LAY05`).

## 5. Field identity and lineage

Keys are `1..64` ASCII characters of `[A-Za-z0-9_]` (`LAY11`). A rename (`level: fixed64 = 0 from height`) retains prior
keys in `was`, and removing a field records its key and lineage in `retired`. Within a struct or enum, live keys, `was`
entries and retired keys are pairwise distinct (`LAY06`), and live and retired enum numbers are pairwise distinct and in
range (`LAY15`). Keep all earlier aliases across edits, including those of retired values. The name is the field: who takes
a key again, after a rename or a retirement, has the same one again. An older save brings its value, and a world that had
let it go begins at the default. So what is new never takes a key that another one had. A field path joins keys
from the root with `/` (`body/vel`). Array elements share a path, so they cannot seed distinct streams.
For source fields the display name equals the key. Instances have their own key and `was` in the plan.

## 6. The world arena

A world's arena holds values and handles only, sized to a multiple of 4096 bytes with zeroed gaps:
1. At offset zero, `_world` holds seats by key, ports by key, then `prev` shadows in plan order. Prefix keys
   with `seat_` or `port_` but keep the unprefixed display name. A seat holds its command. Sampled port members
   are `sender: [u8; 32]`, `sender_tick: u64` and `record` in order. Event ports follow `input.md` §5. Defaults
   are zero except outbound `next_seq = 1`. Shadow `prev_<i>` has its source field's path as name and its type.
2. Instance blocks follow in plan order at 64-byte boundaries.

## 7. Zeroing, and what migrations derive

Padding, gaps, free slots and unused occupancy bits are zero at tick boundaries. Derive migrations (`plan.md` §6)
by matching each new instance and field to its old key, directly or through `was`.
- Copy unchanged values even when moved. Seed added streams. A field missing from a save takes
  its default from the first plan that adds it to that save. Record dropped blocks and field paths
  once in `Derive.Result.Dropped`. Retire removed fields’ keys that no field has
  again, except in `_world` (`LAY07`).
- Carry a range into any containing range. Narrowing it or shortening an array requires an authored migration
  (`LAY08`). Under `puckc run` a number goes to the nearest end of its range instead, an array keeps its
  first elements, and the log says what that changed ([hold and gone](plan.md#6-migration-programs)).
- Widen integers through 128 bits, preserving signedness or going unsigned to wider signed. Sign-extend `fixed32`
  to `fixed64`. Recurse through structs, equal-width vectors, nonshrinking arrays and pools (§3).
- A seat that changes type starts empty.
- To migrate T to `T?`, initialize `some` and migrate the old value into it. The reverse needs
  an authored migration (`LAY08`).
- Match every live or retired enum name by key or alias, ignoring numbers. Several may map to one.
  A missing name gives `LAY07`. Initialize the new payload, then migrate the old one recursively
  unless its key is in `bare`. Enum–integer changes require an authored migration (`LAY08`).
- A direct upgrade must agree with every intermediate edit. These changes fail with `LAY08`.
  - A name loses its payload without changing key or without a bare alias.
  - For an earlier alias, the new `bare` flag differs from the logical OR of its old flag
    and the new flag for the old key.
  - A payload is added or replaces a discarded one without a default or authored migration.
- Between an integer and a set, copy or widen the number. Between two sets also preserve each value by key or alias,
  or retire it. Lost lineage is `LAY07`. Retired numbers stay reserved because live state can hold them. A changed
  live number or other nonderivable change needs an authored migration (`LAY08`).

## 8. Restore

At genesis, restore and migration, check every lane against its bounds
(`LAY10`), including commands and samples on replay (`INP14`).
Seats must accept all zeros.

- A `bool` is 0 or 1. `fixed64` and `fixed32` exclude `MIN`, `unit64`
  admits all bits and `snorm16` excludes −32768.
- A set admits every number. An enum requires a live or retired number.
  Validate its payload and treat the remaining space as padding.
- Enforce §7’s zeros, including padding inside live slots. Occupied slots
  require nonzero generation. Live streams require odd `inc` even when
  `state` is zero. Only an unseeded default permits two zero words.

## 9. The state hash

After tick `t` (and at genesis, `t = 0`), with `n = arena size / 4096` and `block_hash[i]` the XXH3-128 of arena bytes
`[4096 i, 4096(i + 1))` (seed 0, default secret, canonical 16-byte big-endian high-then-low form;
[XXH3 reference answers](vectors/README.md))

```
state_t = XXH3-128(tag("puck.state.v2") ‖ world[32] ‖ u64 t ‖ sim_plan[32] ‖ u32 n ‖ block_hash[0] ‖ … ‖ block_hash[n-1])
```

Verify a fetched snapshot by its SHA-256 name before checking this fingerprint.

## 10. Present blocks and snapshot tags

A world's present region is `64 + 3 × stride` bytes (64-aligned, `stride = round(64 + round(P, 8) + P, 64)`):
`u64 latest = (publication << 2) | slot` at offset 0 (zero before the first publish), followed by three slots at
`64 + k × stride`:

```
off              size  field
0                8     publication (0 while unwritten or being written)
8                8     tick of the current half
16               32    present schema (spec/plan.md §2)
48               4     pins (atomic reader count)
52               4     flags (bit 0: previous half is valid; other bits zero)
56               8     zero
64               P     previous: present fields after tick - 1
64 + round(P, 8) P     current: present fields after tick
```

Zero the region initially. With `n = latest >> 2`, the tick thread tries the two slots following `latest & 3` cyclically.
Exchange `publication` with zero before checking pins. Skip pinned slots and skip publication if both are pinned.
Write both halves from the arena before and after the tick, the tick number, schema and flags. Clear bit 0 on
schema change. Release-store `publication = n + 1`, then `latest = ((n + 1) << 2) | s`. Simulation never waits.
The reader acquire-loads `latest` and stops if `n = 0`. Pin slot `s` atomically before rechecking `publication == n`.
The exchange and pin are sequentially consistent so either the writer sees the pin or the reader sees the closure.
Copy both halves only on a matching schema (`FRM09`) and release the pin on every path. Try up to three times.
For an earlier frame time try publication `n − 1` under the same protocol (`frame.md` §6).

## Example of a state descriptor

The slice's `shape` has `pos` and `vel`, both `fixed64x2`, at offsets 0 and 16. The state occupies
32 bytes aligned to 8. All defaults are zero, so there are no default runs. The 98 descriptor bytes are

```text
50 55 43 4b 4c 41 59 01 01 00 00 00 20 00 00 00
08 00 00 00 03 00 00 00 02 00 00 00 00 00 00 00
0a 00 00 00 10 00 00 00 00 00 00 00 02 00 00 00
12 00 00 00 02 00 00 00 03 00 70 6f 73 03 00 70
6f 73 01 00 00 00 00 00 00 00 00 00 03 00 76 65
6c 03 00 76 65 6c 01 00 00 00 10 00 00 00 00 00
00 00
```

Their SHA-256 is `450630a02313ec9f68578a683173725b787c1b28b2ce1f0167c3ed36ee231669`.
