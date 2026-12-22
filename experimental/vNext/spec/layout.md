# Layout

Layouts are machine-independent. Blocks contain no pointers, code addresses or OS handles.

## 1. Blocks and rules

The layout hash is the [content digest](README.md#conventions) of a block’s `PUCKLAY` descriptor (§4).

- **`state` (1)** covers CPU state, `_world`, seat commands, export records and present blocks.
  It allows every type except `float16` and `float32` (`LAY04`).
- **`gpu` (2)** covers push and uniform blocks (std430). It allows `i32`, `u32`, `float32`, `float16` and their
  vectors, arrays and structs (`LAY04`).

## 2. Sizes and alignment

Scalar size and alignment are 1 (`bool` `0` or `1`, `u8`, `i8`),
2 (`u16`, `i16`, `snorm16`, `float16`), 4 (`u32`, `i32`, `fixed32`, `float32`), 8 (`u64`, `i64`, `fixed64`, `unit64`), and 16 (`u128`,
`i128`, low word first). `u256` and `i256` are 32 bytes, four words with the lowest first, aligned to 8 as each word is. With element size `s`, alignment `a`, and `round(x, a)` rounding up to a multiple of `a`:

| Type | Size | Alignment |
|---|---|---|
| `TxN` (`N = 2, 3, 4`), rule `state` | `N × s` | `a` |
| `Tx2` / `Tx3` / `Tx4`, rule `gpu` | `2s` / `3s` / `4s` | `2a` / `4a` / `4a` (a following scalar packs into `Tx3`'s fourth slot, as in std430) |
| `[T; N]` (`N ≥ 1`) | `N × round(s, a)` | `a` |
| struct | members in declaration order at `round(previous end, member alignment)`, size `round(end, alignment)` | largest member alignment (1 if empty) |
| `pool<T, N>` (state format only) | [§3](#3-pools-handles-generations) | `max(8, a)` |
| `handle<pool>` (state format only) | 16 (`u32 index`, `u32 generation`, `u64 number`) | 8 |
| enum with payloads or optional value `T?` (state only) | below | below |
| payload-free enum or flag set (state only) | its underlying integer type (`u8`..`i64`) | its underlying integer type |

For enums with payloads and optional values, store the one-byte tag at offset 0. Let `a` and
`s` be the largest alignment and largest size among the payloads.
Reserve `s` bytes at `round(1, a)`. For an end offset up to 8, size and
alignment are the smallest power of two covering it. Otherwise align
to `max(8, a)` and round the size up to that alignment. Zero unused bytes.

## 3. Pools, handles, generations

A [population](lang.md#populations) lies in the state as `pool<T, N>`, and the name of a member as a `handle`.
[`Measures`](../src/std/measures.puck) defines `pool<T, N>` with `W = ceil(N / 64)` and slot stride `round(s, a)`.

| Offset | Field |
|---|---|
| `0` | `occupancy: [u64; W]`: bit `i % 64` of word `i / 64` is 1 while slot `i` is live; bits `≥ N` are zero |
| `8W` | `generation: [u32; N]` |
| `round(8W + 4N, 8)` | `number: u64`: tells the pool from all others of its world |
| `round(8W + 4N, 8) + 8` | `made: u64`, only where the members hold pools: how many pools the pool has made for its members |
| `round(round(8W + 4N, 8) + 8 + M, a)`, `M` 8 where there is `made`, else 0 | `slot: [T; N]` at `slots`. Total pool size is `round(slots + N × stride, max(8, a))` |

Generations start at zero. The allocation rule picks the lowest free slot
below generation `0xFFFFFFFF`, sets its bit, increments its generation
and returns the index and new generation. With no eligible slot it returns
`none`. Removal clears the bit and slot bytes but keeps the generation,
retiring the slot at `0xFFFFFFFF`.

A live handle `(i, g, n)` names the occupied slot `i` of generation `g ≠ 0`
in the pool of number `n`. `(0, 0, 0)` is null. A pool that a plan brings gets its number when it begins: its upper 32 bits are the first four bytes of
`SHA-256("puck.population.v1" ‖ 0 ‖ str instance ‖ way ‖ u64 tick)`, with the oldest key of its module instance and
the tick whose plan brought it, 0 at genesis, and its lower 32 bits are zero. `way` leads from the state to the pool: `str key` for a member and
`u32 index` for an element, so `camps[3].army` has another number than `camps[4].army`. A migration carries the number over with the pool. So instances of one
module tell their members apart, and one that was taken out and comes back is another. In examples the pools of a state
are numbered from 0 on, in the upper half too. A pool in a member of a pool is made when `add` makes the member: its number is
the number of the pool that holds the member, plus its `made` after one more, so the first is the pool's number plus 1 and
none is the pool's own. After 2^32 - 1 pools made, `add` gives `none` for good. The restore check refuses a live member whose
pools have numbers that its pool has not made. A local population, whose number is 0, cannot hold members with pools. The pool can be one of another
block of the same world. Worlds exchange no handles: [a name](lang.md#populations) means nothing in another world.

Growth zero-extends the pool. [Migration](plan.md#6-migration-programs)
refuses to discard live slots (`shrink`) and clears handles into the
removed range (`nullh`) so they cannot revive on regrowth.

## 4. The layout descriptor

```
off  size  field
0    8     magic 50 55 43 4B 4C 41 59 02 ("PUCKLAY", version 2; LAY02)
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
- `1..14`: `bool u8 i8 u16 i16 u32 i32 u64 i64 fixed64 fixed32 snorm16 float16 float32` (no payload); `22, 23`: `u128`, `i128`; `25`: `unit64`; `28, 29`: `u256`, `i256`.
- `26` bounded scalar replaces the header with `u8 26, u8 kind, u16 0`, then inclusive low and high in the integer or fixed-point representation. Declared ranges apply per lane and change layout and interface hashes without changing size or alignment. Interface form 11 uses form 1’s kind and lane count followed by both bounds.
- `16` `TxN`, `17` `[T; N]`: `u32 element`, `u32 N`. A lane has at most 128 bits.
- `19` `pool<T, N>`: `u32 element`, `u32 N`, `u32 length`, `bytes[length]`: what a member begins as, length 0 for all
  zeros. The default runs know no members, and a migration that adds a part to those that live takes its value from here.
- `18` struct: `u32 F`, `F` members `{str key, str name, u32 type, u32 offset, u16 was_count, str was[]}`, `u16 retired_count, str retired[]`.
- `27` struct that says facts: as `18`, then `u16 count` and each fact as `bytes[16] plus` (`i128`), `u16 terms` and
  that many `{u32 at, u8 size, u8 signed, u8 kind, u8 0, i64 times}`, in order of `at`: the number at byte `at` of the
  struct, `times` over. The terms and `plus` add up to at most 0 in every value (`LAY10`). A fixed-point number
  counts its steps. A struct without facts stays `18`.
- `20` `handle`: `str pool` (its field), `u32 N` (the slots of that pool). An index is below `N`, also in a save (`LAY10`).
- `24` enum, flag set or optional value has `u32 element` (type index for `u8` through `i64`), then
  `u32 form` (0 enum, 1 flag set, 2 enum with payloads, 3 `T?`). Implicit numbers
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
State defaults must pass §8.
For canonical bytes (`LAY99`), visit members in declaration order and emit each structurally distinct type on its
first post-order visit. Every type index points backward (`LAY03`). Sort each enum list by number and use §2's
sizes, alignments and offsets (`LAY05`).

## 5. Field identity and lineage

Keys contain 1 to 64 ASCII characters from `[A-Za-z0-9_]` (`LAY11`).
Keep every earlier key in `was` on rename. On removal record the key
and its lineage in `retired`. Within a struct, enum or flag set, live,
earlier and retired keys must be distinct (`LAY06`). Live and retired
numbers must be distinct and in range (`LAY15`).

Reusing a key restores the same state field or member. A save that
still has it supplies the old value. A save that dropped it uses the
default. Give new data a new key.

Join keys from the root with `/` (`body/vel`). Array elements share
a path. Source display names
equal their keys. The [plan](plan.md#the-sim-section-in-order) records
each module instance’s key and `was` list.

## 6. The world arena

The arena ends with the last block, rounded up to 64 bytes. Gaps are zero.

1. At offset zero, `_world` holds seat commands, [ports, asks and rows of answers](input.md#5-ports),
   each by key, then `prev` shadows in plan order. Only the keys carry `seat_`, `port_`, `ask_`
   or `answer_` prefixes. Display names stay unchanged. Each `prev_<i>` takes its source field’s
   path as name and its type. All defaults are zero. The key of an ask is `ask_<n>_<world>_<export>`, with
   the length n of the world's name, so an ask outlives the name of its port. An export of a function
   takes [earlier names](lang.md#ports) with `from`, and the asks for it follow.
2. Module instance blocks follow in plan order at 64-byte boundaries.

## 7. Zeroing, and what migrations derive

Zero padding, gaps, free slots and unused occupancy bits at tick boundaries.
Derive [migration steps](plan.md#6-migration-programs) by matching module
instances, state fields and members by key or `was`.

- Copy unchanged values even when moved. Missing
  fields take defaults from the first plan that adds them to that save.
  Report dropped blocks and field paths once. Retire removed keys unless reused or in `_world` (`LAY07`). Refuse a new function export beside a removed one
  without `from` (`LAY07`), as it can be a rename that would lose the rows.
- Carry values into a containing range. Narrowing a range or shortening
  an array requires an authored migration (`LAY08`). For local play,
  [`puckc run`](plan.md#6-migration-programs) can clamp values and keep
  the array prefix.
- Widen integers through 256 bits, keeping signedness or going unsigned
  to wider signed. Sign-extend `fixed32` to `fixed64`. Recurse through
  structs, equal-width vectors, nonshrinking arrays and pools (§3).
- In a pool only the members that live are migrated: each begins as the new element does and then keeps what it had. A new
  part whose type has no zero needs a default (`LAY08`). A handle follows its pool to a new name.
- In `_world` a changed type never refuses an edit, because no module's state is in it.
  - A seat or port starts empty, and the next input fills it.
  - An ask keeps its world, and each place keeps its record. If the type of the question or answer changed, a place
    keeps only `answered`, and an open question is withdrawn: `waits` is false, `asked` is `answered`,
    and no answer comes. It was not decided, for an [edit](input.md#under-an-edit) waits for decided answers, or a script
    works on it, and nobody takes that answer.
    More places start empty, and fewer places withdraw the questions of the others.
  - Rows keep world, place, `decided` and `runs`, and lose an answer of another type. Fewer rows are refused (`LAY08`), or
    dropped with a note by `puckc run`.
- From T to `T?`, initialize `some` and migrate into its payload.
  The reverse requires an authored migration (`LAY08`).
- Match live and retired variants by key or alias, ignoring numbers.
  Several may map to one. A missing variant gives `LAY07`. Initialize
  the new payload, then migrate the old one recursively unless its key
  is in `bare`. Enum–integer changes require an authored migration (`LAY08`).
- A [script](lang.md#scripts) is a field of `due: u64` and an enum `at` of `none`, `start` and one variant for each `wait`, named
  `<text>_<nth>_of_<count>`. One that returns something also has `answer`, an optional value. The variants need no
  successor. A script goes on where its key is still there and holds no new local. Else it stops, which a `gone` op with `kept` 0 reports in `puckc run`, and other plans refuse with `LAY07`. The field `_clock` of a
  module whose passes show `left` comes and goes. So does `_due: [u64; n]`, the last field of a module whose populations have scripts
  in their members. For each such population, in the order of the fields, it has a word for each 64 places with a tick before which
  none of their scripts goes on, and then a bit for each place that `add` has given since a tick last looked for scripts there. No
  migration copies it. It begins as 0, at which the next tick looks at all of them and says it anew.
- Direct upgrades must agree with every intermediate edit. Reject
  these changes with `LAY08`.
  - A variant loses its payload without changing key or without a bare alias.
  - An earlier alias’s new `bare` flag differs from the logical OR of its
    old flag and the new flag for the old key.
  - A variant gains a payload or replaces a discarded one without a
    default or authored migration.
- Between an integer and a flag set, copy or widen the number. Between
  flag sets, also preserve each flag by key or alias, or retire it.
  Lost lineage gives `LAY07`. Retired numbers stay reserved because live
  state can hold them. Changing a live number or making another change
  that cannot be derived requires an authored migration (`LAY08`).

## 8. Restore

At genesis, restore and migration, check every lane against its bounds
(`LAY10`), including commands and samples on replay (`INP14`).
Seats must accept all zeros.

- A `bool` is 0 or 1. `fixed64` and `fixed32` exclude `MIN`, `unit64`
  admits all bits and `snorm16` excludes −32768.
- A flag set admits every underlying integer. An enum requires a live or retired number.
  Validate its payload and treat the remaining space as padding.
- Enforce §7’s zeros, including padding inside live slots. Occupied slots
  require nonzero generation.

## 9. The state hash

After tick `t` (and at genesis, `t = 0`), with `n = arena size / 4096`, rounded up, and `block_hash[i]` the XXH3-128 of arena bytes
`[4096 i, 4096(i + 1))`, as far as the arena goes (seed 0, default secret, canonical 16-byte big-endian high-then-low form;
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
50 55 43 4b 4c 41 59 02 01 00 00 00 20 00 00 00
08 00 00 00 03 00 00 00 02 00 00 00 00 00 00 00
0a 00 00 00 10 00 00 00 00 00 00 00 02 00 00 00
12 00 00 00 02 00 00 00 03 00 70 6f 73 03 00 70
6f 73 01 00 00 00 00 00 00 00 00 00 03 00 76 65
6c 03 00 76 65 6c 01 00 00 00 10 00 00 00 00 00
00 00
```

Their SHA-256 is `450630a02313ec9f68578a683173725b787c1b28b2ce1f0167c3ed36ee231669`.
