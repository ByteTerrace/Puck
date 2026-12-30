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
| [`id`](lang.md#ids) (state only) | 1, 2 or 4: the number from 1 | the same |
| optional value `T?` of one number with a bit pattern to spare (state only) | that of `T` | that of `T` |
| enum with payloads or any other optional value `T?` (state only) | below | below |
| payload-free enum or flag set (state only) | its underlying integer type (`u8`..`i64`) | its underlying integer type |

`T?` is one number of the kind and width of `T`, and a value is stored as itself, where `T` is one number with a bit
pattern to spare. `none` is 0 where 0 is no value of `T`, and else a pattern that the width alone fixes:

| `T` | `none` is 0 | else `none` is | `T?` keeps a tag |
|---|---|---|---|
| whole number with a range, without a sign | the range leaves out 0 | all bits set | the range holds 0 and reaches the greatest number of the width |
| whole number with a range, with a sign | the range leaves out 0 | the least number of the width | the range holds 0 and reaches that number |
| payload-free enum | no variant, live or retired, has the number 0 | all bits set if it is numbered by an unsigned type, the least number if by a signed one | a variant has or had 0 and one has or had that number |
| `bool` | never | all bits set (`false` 0, `true` 1) | never |
| [`id`](lang.md#ids) | always | | never |

A reader of a descriptor works `none` out from the kind, the width and the bounds or the numbers of the variants alone.
The pattern does not depend on the ends of a range, so widening a range copies each stored byte, a range whose end is
known only when the code runs has the pattern too, and an enum can get variants. An enum without payloads is numbered
by its underlying type. [Measures](../src/std/contracts/measures.puck) says these from the bits of the ends. A stored
number is the pattern or a value of `T` (`LAY10`).

**Spare patterns.** A whole number with a range, a `bool`, a payload-free enum and a declared id have a counted run of
patterns that are none of their values, claimed in one order: 0 if it is no value, then from the width's extreme (all
bits set without a sign, the least number with one) towards the other end, up to the first number that is a value, and
past 0 where that was claimed first. Each `?` claims the next one. So `none` of `T?` is the first pattern of the table,
and [`T??`](lang.md#failure) is that same number, whose outer `none` is the second pattern and whose `some(none)` is the
first, and so on while there is one:

| Type | `none` | `some(none)` | A value |
|---|---|---|---|
| `bool??` (1 byte) | `0xFE` | `0xFF` | 0 `false`, 1 `true` |
| `(u32 in 1..=9)??` (4 bytes) | `0xFFFFFFFF` | 0 | itself |
| `(i8 in -5..=5)??` (1 byte) | `0x81` (-127) | `0x80` (-128) | itself |

The second pattern is not always fixed by the width: a range that comes to hold 0 moves both.

Every other `T` keeps a tag, and so does a secret, since whether it is there is public and its number is not: a whole
number without a range, a fixed-point or floating-point number, a number of 256 bits, a vector, a struct, a flag set, an
enum with payloads, a `T?` that has a tag or that has no pattern left, and the numbers that the table says.

**Fresh memory holds the start value of its type.** A type *starts as zeros* if all bytes zero are what a member that
was never given a value begins with. A `T?` of one number whose `none` is not 0 does not, and neither does what holds
one: a struct, an array, an enum in its variant numbered 0. Zeros are still a value of it (`false`, 0, the variant
numbered 0), so the compiler writes `none` wherever it gives fresh memory: in the default image of a descriptor, in
pool member and variant starts, in `alloc`, `resize` and `stack`. Where nothing of the compiler can write, such a type is refused
([reference](lang.md#failure)). A type whose `none` is 0 starts as zeros, so "zeros are `none`" holds for it, and for
each `T?` with a tag.

For an enum that takes types or numbers, first fill each payload with the arguments of this instance. For example,
`enum Found { there(T) gone } where T in any` takes two bytes as `Found(u8)` and eight as `Found(u32)`.
For enums with payloads and optional values that keep a tag, store the one-byte tag at offset 0. Let `a` and
`s` be the largest alignment and largest size among the payloads.
Reserve `s` bytes at `round(1, a)`. For an end offset up to 8, size and
alignment are the smallest power of two covering it. Otherwise align
to `max(8, a)` and round the size up to that alignment. Zero unused bytes. Behind the tag of a `none` all bytes are
unused, also those of a member that is a `T?` of one number whose `none` is not 0, so one value has one form.

## 3. Pools, handles, generations

[Measures](../src/std/contracts/measures.puck) lays out a [population](lang.md#populations)
as `pool<T, N>`. Let `W = ceil(N / 64)` and `stride = round(s, a)`.

| Offset | Field |
|---|---|
| `0` | `occupancy: [u64; W]`: bit `i % 64` of word `i / 64` is 1 while slot `i` is live; bits `≥ N` are zero |
| `8W` | `generation: [u32; N]` |
| `round(8W + 4N, 8)` | `number: u64`: tells the pool from all others of its world |
| `round(8W + 4N, 8) + 8` | `made: u64`, only where the members hold pools: how many pools the pool has made for its members |
| `round(round(8W + 4N, 8) + 8 + M, a)`, `M` 8 where there is `made`, else 0 | `slot: [T; N]` at `slots`. Total pool size is `round(slots + N × stride, max(8, a))` |

Allocate the lowest free slot below generation `0xFFFFFFFF` or return `none`.
Set its bit and increment its generation from an initial zero. Removal
clears the bit and data. Keep the generation so an old ID cannot revive.
The maximum generation retires the slot on removal.

A live handle matches slot, nonzero generation and pool number. All zeros
mean null. A new pool starts with zero low bits and the first four bytes of
`SHA-256(tag("puck.population.v1") ‖ str instance ‖ way ‖ u64 tick)` in its
upper word. Use the oldest instance key and the introducing tick (0 at
genesis). Append `str key` for each member and `u32 index` for each array
element in `way`. Migration preserves the number.

Nested pools use the parent’s number plus its incremented `made` count.
After 2³² − 1 children, `add` fails permanently. Restore checks the child
numbers against the parent. Local pools use zero and cannot nest.

Growth zero-extends the pool. [Migration](plan.md#7-migration-programs)
refuses to discard live slots (`shrink`) and clears handles into the
removed range (`nullh`) so they cannot revive on regrowth.

## 4. The layout descriptor

```
off  size  field
0    8     magic 50 55 43 4B 4C 41 59 05 ("PUCKLAY", version 5; LAY02)
8    4     rule: 1 state, 2 gpu
12   4     size of the block
16   4     alignment of the block
20   4     T, the number of type records
24   4     root: index of the root struct type, always T - 1
28   4     R, the number of default runs
32         T type records, then R default runs {u32 offset, u32 length, bytes[length]}, or, with bit 31 of the length set,
             {u32 offset, u32 length, u32 count, u32 stride, bytes[length]}: the same bytes count times, each a stride after the last
```

Each type record begins with `u8 kind` and three zero bytes except for kinds 26 and 17 (`LAY01` on truncation).
- `1..14`: `bool u8 i8 u16 i16 u32 i32 u64 i64 fixed64 fixed32 snorm16 float16 float32` (no payload); `22, 23`: `u128`, `i128`; `25`: `unit64`; `28, 29`: `u256`, `i256`.
- `26` bounded scalar replaces the header with `u8 26, u8 kind, u16 0`, then inclusive low and high in the integer or fixed-point representation. Declared ranges apply per lane and change layout and interface hashes without changing size or alignment.
- `16` `TxN`, `17` `[T; N]`: `u32 element`, `u32 N`. A lane has at most 128 bits.
  The header of kind 17 is `u8 17, u8 0, u16 used`. [`bits`](lang.md#a-number-that-a-type-takes) on a member gives in `used`
  how many of the lowest bits of the last element count, from 1 to all of them. Then `T` is an unsigned whole number
  without a range (`LAY05`). An array that does not say it has 0 there.
- `19` `pool<T, N>`: `u32 element`, `u32 N`, `u32 length`, `bytes[length]`: what a member begins as, length 0 for all
  zeros. The default runs know no members, and a migration that adds a part to those that live takes its value from here.
- `18` struct: `u32 F`, `F` members `{str key, str name, u32 type, u32 offset, u16 was_count, str was[]}`, `u16 retired_count, str retired[]`.
- `27` adds facts to kind 18. Write `u16 count`, then for each fact
  `i128 plus`, `u16 terms` and that many `{u32 at, u8 size, u8 signed, u8 kind, u8 0, i64 times}`
  in offset order. Require `plus + Σ(value(at) × times) ≤ 0` (`LAY10`).
  Use raw steps for fixed point. With no facts use kind 18.
- `20` `handle`: `str pool` (its field), `u32 N` (the slots of that pool). An index is below `N`, also in a save (`LAY10`).
- `30` [id](lang.md#ids): `u32 element`, `str name`. The element is `u8`, `u16` or `u32` with a range from 1 to the
  greatest number of the id type (`LAY04`), and `name` is `Module.Name`. The id takes the size and alignment of its
  element, and no number outside that range is one (`LAY10`). `T?` of it is one number with `none` as 0.
- `24` enum, flag set or optional value has `u32 element` (type index for `u8` through `i64`), then
  `u32 form` (0 enum, 1 flag set, 2 enum with payloads, 3 `T?`). Implicit numbers
  count from zero in declaration order as `u8`.

Kind 24 has two lists, live then retired, each `u32 count` followed by
these entries.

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
Form 3 has exactly `none` (no payload) and `some` (T). Its size and alignment are those of §2 for `T?`, which follow
from the record of `T`. Where that is one number, the element is read for nothing but to be `u8`.

A descriptor of another version is refused (`LAY02`). No state is converted from one.

Start with a zero block. Default runs give the sorted maximal stretches of nonzero bytes inside it (`LAY12`).
Flatten nested arrays. If all elements are identical, nonzero and number at least two,
end any preceding run at the array boundary and encode the first element’s runs with
count and stride. Encode arrays inside an element literally.
State defaults must pass §8.
For canonical bytes (`LAY99`), visit members in declaration order and emit each structurally distinct type on its
first post-order visit. Every type index points backward (`LAY03`). Sort each enum list by number and use §2's
sizes, alignments and offsets (`LAY05`).

A layout has one name only if it has one form, so that form is the duty of the [writer](../src/compiler/layout_writer.puck).
The [release tool](../src/channel/channel.puck) holds a plan to it: it writes each layout that the plan names again and
refuses the release if other bytes come out. A node checks what a layout says before it uses it, but not that form: it
[takes no plan](release.md#which-plans-a-machine-takes) that no release goes back to.

## 5. Field identity and lineage

Keys contain 1 to 64 ASCII characters from `[A-Za-z0-9_]` (`LAY11`).
Keep every earlier key in `was` on rename. On removal record the key
and its lineage in `retired`. Within a struct, enum or flag set, live,
earlier and retired keys must be distinct (`LAY06`). Live and retired
numbers must be distinct and in range (`LAY15`).

A reused key reads the saved value if present, otherwise the default.
Choose a fresh key for unrelated data. Join keys with `/` from the root.
Elements share their array’s path.

## 6. The world arena

The arena ends with the last block, rounded up to 64 bytes. Gaps are zero.

Block zero, `_world`, holds seats, [ports, asks and answer rows](input.md#5-ports)
in that order, sorted within each group by key. Prefix keys with `seat_`,
`port_`, `ask_` or `answer_`. Keep display names unchanged.

- `ask_<n>_<world>_<export>` includes the world's name length `n` and survives
  port renames. Asks follow [export renames](lang.md#ports).
- A seat contains `record` (the command visible to modules) and `players`
  (a [mark](input.md#where-a-player-is) per place).
- All `_world` defaults are zero.

Module instances follow in plan order at 64-byte boundaries.

## 7. Zeroing, and what migrations derive

Zero padding, gaps, free slots and unused occupancy bits at tick boundaries.
Derive [migration steps](plan.md#7-migration-programs) by matching module
instances, state fields and members by key or `was`.

An edit that no derived step can carry out is refused. `LAY07` says that what a save can hold is no longer found by
its key: a field, variant or flag or its earlier key, or a script's `wait`. `LAY08` says that it is found and its
value cannot be derived. Either is told where the world seats the module, or at the export for answer rows, with the
way to the value. A field that the world's source declares is shown too.

- Copy unchanged values even when moved. Missing
  fields take defaults from the first plan that adds them to that save.
  Report dropped blocks and field paths once. Retire removed keys unless reused or in `_world` (`LAY07`). Refuse a new function export beside a removed one
  without `from` (`LAY07`), as it can be a rename that would lose the rows.
- Carry values into a containing range. Narrowing a range or shortening
  an array requires an authored migration (`LAY08`). For local play,
  [`puckc run`](plan.md#7-migration-programs) can clamp values and keep
  the array prefix.
- An array that says how many of its [bits](#4-the-layout-descriptor) are used keeps each bit under its number. As many
  or more carry over, whatever becomes of the count of elements. Fewer are a shorter array: `LAY08`, or for local play
  the bits past the new number go, and the run tells how many of these were 1. An edit that adds or drops the clause is
  one from or to all bits of the array. Other elements require an authored migration.
- Widen integers through 256 bits, keeping signedness or going unsigned
  to wider signed. Sign-extend `fixed32` to `fixed64`. Recurse through
  structs, equal-width vectors, nonshrinking arrays and pools (§3).
- An id is carried only into an id of the same name, whose range holds the old one, and whose element is the same or
  wider. Every other change of an id, to or from a number too, requires an authored migration (`LAY08`), also for local
  play: a number held into a range would name another row. `none` of an `Id?` stays `none`.
- Migrate only live members, starting from the new defaults. A new part
  that excludes zero needs a default. Handles follow pool renames.
- A pool inside the member of another keeps its members only as they are.
  A change to them requires an authored migration (`LAY08`).
- Reset changed seats and ports but retain player marks for surviving
  places. Preserve the destination and surviving ask slots. On a signature
  change set `asked` to `answered` and clear `waits`. Added slots start empty.
  Removing slots withdraws their questions. See [edit order](input.md#under-an-edit).
- Answer rows preserve world, place, `decided` and `runs`. Discard answers
  of a changed type. Shrinking the row count fails (`LAY08`) except during
  local play, which reports discarded rows.
- From T to `T?`, initialize `some` and migrate into its payload.
  The reverse requires an authored migration (`LAY08`).
- A `T?` can be [one number](#2-sizes-and-alignment) before an edit, after it or both, and its `none` can change with
  the edit, as when a range comes to hold 0 or an enum gets the variant numbered 0. `none` stays `none` and every value
  stays the number that it is: the value is copied, widened where the width grows, or the new pattern of `none` is
  written where the old one said it (`some_or` of the [program](plan.md#7-migration-programs)). The payload follows the
  rules above for `T`, so a range that does not hold the old one requires an authored migration (`LAY08`), and local
  play clamps the values and leaves `none` as it is. A new member of a `T?` begins with its `none`.
- A `T??` that is one number is copied where each `?` keeps its pattern and the number inside can hold what it held.
  Every other edit into it, out of it or of it, also from `T?` to `T??`, requires an authored migration (`LAY08`).
- Match live and retired variants by key or alias, ignoring numbers.
  Several may map to one. A missing variant gives `LAY07`. Initialize
  the new payload, then migrate the old one recursively unless its key
  is in `bare`. Enum–integer changes require an authored migration (`LAY08`).
- A [script](lang.md#scripts) stores `due: u64`, an `at` enum (`none`, `start`,
  one `<text>_<nth>_of_<count>` per wait) and, for result scripts, an optional
  `answer`. Resume only with a matching key and compatible saved locals.
  Otherwise local play reports `gone` with `kept = 0`. Player plans require
  an explicit stop (`LAY07`).
- `_clock` exists when passes show `ticks_left`. The trailing `_due: [u64; n]`
  groups populations with scripts in field order. Each has one earliest tick
  per 64 slots, then one bit per slot allocated since the last scan.
  Reset on migration so the next tick scans every slot.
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
Seats must start as zeros (§2).

- A `bool` is 0 or 1. `fixed64` and `fixed32` exclude `MIN`, `unit64`
  admits all bits and `snorm16` excludes −32768.
- A flag set admits every underlying integer. An enum requires a live or retired number.
  Validate its payload and treat the remaining space as padding.
- A `T?` of one number (§2) is the pattern of its `none`, or a value that `T` admits.
- An id is a number from 1 to the greatest of its type.
- A bit that an array does not use can be 1, since code can write it. No restore is refused for it.
- Enforce §7’s zeros, including padding inside live slots and the four bytes
  between the generations of a pool and its number where `N` is odd.
  Occupied slots require nonzero generation.

## 9. The state hash

The hash of a state is that of genesis (`t = 0`) or of a completed tick. A node
works it out for whoever asks: a checkpoint, `holds` in a [replay](input.md), the
log of a world that replays alone. To get it, split the arena into `n` pages
of 4096 bytes. Hash only the bytes present in the last page.
`block_hash[i]` is page `i`'s [XXH3-128](vectors/README.md) with seed 0
and the default secret. Encode each digest in big-endian order, high word first.

```
state_t = XXH3-128(tag("puck.state.v2") ‖ world[32] ‖ u64 t ‖ rules[32] ‖ u32 n ‖ block_hash[0] ‖ … ‖ block_hash[n-1])
```

`rules` is the [digest of what the world does](plan.md#the-rules) in the plan that ran tick `t`. So the hash is the same for
every system, processor and compiler. With zeros for the world and the rules it says only what the world holds.

Verify a fetched snapshot by its SHA-256 name before checking this fingerprint.

## 10. Present blocks and snapshot tags

A world's present region has a count `S` of 2, 3 or 4 slots and is `64 + S × stride` bytes (64-aligned,
`stride = round(64 + round(P, 8) + P, 64)`). It begins with `u64 latest = (publication << 2) | slot` at offset 0 (zero
before the first publish) and `u64 S` at offset 8, and 48 zero bytes follow. Slot `k` lies at `64 + k × stride`:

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

Whoever makes the region zeros it and then writes `S`, before another thread can see it. `S` never changes. A region
whose `S` is 0 is not made: it has no slot to write and nothing to read.

With `n = latest >> 2`, the tick thread tries the `S − 1` slots following `latest & 3` cyclically.
Exchange `publication` with zero before checking pins. Skip pinned slots and skip publication if all are pinned.
Write both halves from the arena before and after the tick, the tick number, schema and flags. Clear bit 0 on
schema change. Release-store `publication = n + 1`, then `latest = ((n + 1) << 2) | s`. Simulation never waits.
The reader acquire-loads `latest` and stops if `n = 0`. Pin slot `s` atomically before rechecking `publication == n`.
The exchange and pin are sequentially consistent so either the writer sees the pin or the reader sees the closure.
Copy both halves only on a matching schema (`FRM09`) and release the pin on every path. Try up to three times.
For an earlier frame time try publication `n − 1` under the same protocol (`frame.md` §6), from the slot before
`latest & 3` cyclically downwards. It lies in the first of these unless a pin has held the writer up. Pass over a slot
whose `publication` is not `n − 1` without pinning it. That look is a plain load, since it decides nothing: the pin and
the recheck follow.

What a reader copies is whole for any `S`. The count decides how often a tick is not published and how long publication
`n − 1` stays:

| `S` | The writer finds a slot | Publication `n − 1` |
|---|---|---|
| 2 | unless a reader has a pin on the only other slot | stays between ticks, and is gone from the start of the next one |
| 3 | beside one reader | stays while the next one is written, unless the other slot has a pin |
| 4 | beside two readers | stays while the next one is written, unless both other slots have pins |

A reader has one pin at a time. With 3 slots a tick beside one reader is not published only if that reader lags and
holds the first slot that the writer tries, mostly because that was the newest two publications ago. It then has to
release that, copy the newest and pin the second, all between the writer's looks at the two. With 4 slots two readers
can do so too.

The [node](../src/node/scheduler.puck) says how many slots its worlds have: 3, for which the [composer](budget.md)
counts the memory too.
