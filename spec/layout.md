# Layout

A **layout** specifies where each value belongs in a block of bytes.
The compiler uses it to generate loads and stores. The node uses the same
description to initialize state, check a save and migrate a world to a new
[plan](plan.md). The bytes must mean the same thing on every machine.
Blocks contain no pointers, code addresses or operating system handles.

Use §2 and §3 to locate a value, §4 to read the descriptor and §§5–8 to
determine which values survive an edit. [State hashes](#9-the-state-hash)
cover the simulation arena. The [present region](#10-present-blocks-and-snapshot-tags)
holds a separate copy of the fields needed for drawing.

## 1. Blocks and rules

The layout hash is the [content digest](README.md#conventions) of a block's
`PUCKLAY` descriptor (§4). A change to a field's range or default can change
this hash even if the field stays at the same byte offset.

| Rule | Used for | Permitted types (`LAY04`) |
|---|---|---|
| `state` (1) | CPU state, `_world`, seat commands, export records and present blocks | All layout types except `float16` and `float32` |
| `gpu` (2) | Push and uniform blocks, using std430 layout | `i32`, `u32`, `float32`, `float16` and their vectors, arrays and structs |

## 2. Sizes and alignment

Size is the number of bytes occupied by a value. Alignment restricts its
starting offset. For example, a value with alignment 4 can start at byte
0, 4 or 8, but not byte 2. All sizes and alignments below are in bytes.

| Scalar | Size | Alignment |
|---|---:|---:|
| `bool` (0 or 1), `u8`, `i8` | 1 | 1 |
| `u16`, `i16`, `snorm16`, `float16` | 2 | 2 |
| `u32`, `i32`, `fixed32`, `float32` | 4 | 4 |
| `u64`, `i64`, `fixed64`, `unit64` | 8 | 8 |
| `u128`, `i128` | 16 | 16 |
| `u256`, `i256` | 32 | 8 |

Store multiword integers with the least significant 64-bit word first.
For a component of type `T`, let `s` be its size and `a` its alignment.
`round(x, a)` rounds `x` up to a multiple of `a`.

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

For example, a struct with fields of types `u8`, `u32` and `u8` places
them at offsets 0, 4 and 8. Its alignment is 4. Three bytes of padding
follow the first field and another three follow the last, for a total
size of 12. Consecutive elements in an array of these structs start
12 bytes apart.

For an enum with payloads or an optional value, the **tag** at offset 0
identifies the variant. It occupies one byte. To compute the layout,

1. Find the largest alignment `a` and largest size `s` among all payloads.
   They can come from different variants.
2. Reserve `s` bytes at `round(1, a)`. Let `end` be the first offset past
   this storage.
3. If `end ≤ 8`, both size and alignment are the smallest power of two
   at least as large as `end`. Otherwise the alignment is `max(8, a)` and
   the size is `round(end, max(8, a))`.

Zero all unused bytes. For example, `u32?` needs one tag byte, three
padding bytes and four bytes for the payload. Its alignment is 8.

## 3. Pools, handles, generations

A [population](lang.md#populations) uses a fixed-capacity pool. A slot
can be reused after removal. A **generation** distinguishes successive
occupants of the same slot, so a handle to a removed member cannot
silently refer to its replacement.

For `pool<T, N>`, let `W = ceil(N / 64)`, `stride = round(s, a)` and
`base = round(8W + 4N, 8)`. The [layout calculation](../src/std/contracts/measures.puck)
reserves `M = 8` extra bytes if members contain pools, or `M = 0` otherwise.

| Offset | Field |
|---|---|
| `0` | `occupancy: [u64; W]`. Bit `i % 64` of word `i / 64` is 1 while slot `i` is live. Unused bits at indices `≥ N` are zero. |
| `8W` | `generation: [u32; N]` |
| `base` | `number: u64` identifies the pool within the world. |
| `base + 8` | `made: u64` counts child pools created for members. Omit this field if `M = 0`. |
| `slots = round(base + 8 + M, a)` | `slot: [T; N]`. The entire pool occupies `round(slots + N × stride, max(8, a))` bytes. |

**Allocation and removal.** Allocate the lowest free slot with a generation
below `0xFFFFFFFF`. If none is available, return `none`. Set the occupancy
bit and increment the generation, which starts at zero. Removing a member
clears its bit and data but retains the generation. Removing a member
at the maximum generation retires that slot permanently.

A live handle matches the occupied slot, its nonzero generation and the
pool number. An all-zero handle is null.

**Pool identity.** The low 32 bits of a new pool's number start at zero.
Copy the first four bytes of the following digest into the upper word.

`SHA-256(tag("puck.population.v1") ‖ str instance ‖ way ‖ u64 tick)`

Use the instance's oldest key and the tick that introduced the pool
(0 at genesis). Construct `way` by appending `str key` for each member
and `u32 index` for each array element along the path to the pool.
Migration preserves the number.

For a nested pool, increment the parent's `made` count and add it to
the parent's number. After 2³² − 1 children, `add` fails permanently.
Restore checks the child numbers against the parent. Local pools use
number zero and cannot contain other pools.

**Resizing.** Growth initializes the additional storage to zero.
[Migration](plan.md#6-migration-programs) refuses to discard live slots
(`shrink`). It clears handles into the removed range (`nullh`) so that
later growth cannot revive them.

## 4. The layout descriptor

The descriptor is a recipe for constructing and checking a block. Its
32-byte header gives the block's size and alignment, followed by a table
of types and the nonzero parts of the default value. Offsets in this
header are relative to the start of the descriptor.

```
off  size  field
0    8     magic 50 55 43 4B 4C 41 59 02 ("PUCKLAY", version 2; LAY02)
8    4     rule: 1 state, 2 gpu
12   4     size of the block
16   4     alignment of the block
20   4     T, the number of type records
24   4     root: index of the root struct type, always T - 1
28   4     R, the number of default runs
32         T type records, then R default runs
```

### Type records

Each type record starts with `u8 kind` and three zero bytes except for
kind 26. Truncation gives `LAY01`. Type references are indices into this
table.

| Kind | Type | Bytes after the header |
|---|---|---|
| 1–14 | `bool`, `u8`, `i8`, `u16`, `i16`, `u32`, `i32`, `u64`, `i64`, `fixed64`, `fixed32`, `snorm16`, `float16`, `float32`, respectively | None |
| 22, 23, 25, 28, 29 | `u128`, `i128`, `unit64`, `u256`, `i256`, respectively | None |
| 16 | Vector `TxN`, up to 128 bits per lane | `u32 element, u32 N` |
| 17 | Array `[T; N]` | `u32 element, u32 N` |
| 18 | Struct | Member and retired-key lists below |
| 19 | `pool<T, N>` | `u32 element, u32 N, u32 length, bytes[length]` |
| 20 | Handle | `str pool, u32 N`, the pool field and its capacity. An index must be below `N`, including in a save (`LAY10`). |
| 24 | Enum, flag set or optional | Underlying type, form and variant lists below |
| 26 | Bounded scalar | Inclusive lower and upper bounds in the scalar's integer or fixed-point representation |
| 27 | Struct with facts | Same as kind 18, followed by a list of facts |

**Bounds.** Kind 26 uses the header `u8 26, u8 kind, u16 0`. A declared
range applies to each lane. It affects layout and interface hashes while
leaving size and alignment unchanged.

**Pool defaults.** The bytes in kind 19 initialize a new member. A zero
length represents all zeros. Block default runs do not initialize individual
members. Migration uses these member defaults when adding a field to
existing live members.

**Structs.** Kind 18 encodes `u32 F`, then `F` member records
`{str key, str name, u32 type, u32 offset, u16 was_count, str was[was_count]}`,
then `u16 retired_count, str retired[retired_count]`.

With facts, use kind 27. Append `u16 count`, then for each fact write
`i128 plus, u16 terms` and the following record for each term, in
offset order.

`{u32 at, u8 size, u8 signed, u8 kind, u8 0, i64 times}`

Each fact requires `plus + Σ(value(at) × times) ≤ 0` (`LAY10`).
Use raw steps for fixed-point values. Use kind 18 when there are no facts.

**Variants.** Kind 24 starts with `u32 element`, the type index of an
integer from `u8` through `i64`, then `u32 form`. Form 0 is an enum, 1 a
flag set, 2 an enum with payloads and 3 an optional `T?`. Implicit numbers
use `u8` and count from zero in declaration order.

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
Form 3 has exactly `none` (no payload) and `some` (T).

### Default runs and canonical order

Start with a zero block. Each default run supplies a maximal stretch of
nonzero bytes. Sort runs by offset (`LAY12`).

| Bit 31 of the encoded length | Record |
|---|---|
| Clear | `u32 offset, u32 length, bytes[length]` |
| Set | `u32 offset, u32 length, u32 count, u32 stride, bytes[length]` |

Use the low 31 bits for the byte count. In the second form, copy the
bytes `count` times, starting at `offset` and advancing by `stride` each
time.

Flatten nested arrays. For an array of at least two identical nonzero
elements, end any preceding run at the array boundary and encode the
first element's runs with count and stride. Encode arrays inside an
element literally. State defaults must satisfy [restore checks](#8-restore).

For canonical bytes (`LAY99`), visit members in declaration order.
Emit each structurally distinct type once, after visiting its dependencies
for the first time (post-order traversal). Every type index points
backward (`LAY03`). Sort each enum list by number. Use the sizes,
alignments and offsets in §2 (`LAY05`).

## 5. Field identity and lineage

A field's **key** connects the value in a save to its destination after
an edit. Renaming a field can preserve that connection. Reusing the key
for unrelated data can restore a value with the wrong meaning.

- Use 1 to 64 ASCII characters from `[A-Za-z0-9_]` (`LAY11`).
- On a rename, retain every previous key in `was`. On removal, record
  the key and its lineage in `retired`.
- Within a struct, enum or flag set, live, earlier and retired keys must be
  distinct (`LAY06`). Live and retired numbers must also be distinct and
  in range (`LAY15`).
- Join keys with `/` from the root. All elements share their array's
  path.

For example, if `distance` was renamed to `travelled` and later to
`metres`, keep both earlier keys so a save from either version can be
read. A reused key restores a saved value if present and takes its default
otherwise. Choose a fresh key for an unrelated value. To change the units,
see [authored migration](lang.md#2-migration).

## 6. The world arena

The **arena** is the contiguous memory that holds a world's simulation
state. Each block starts on a 64-byte boundary. Round the end of the last
block up to a multiple of 64 bytes and zero all gaps.

Block zero, `_world`, holds seats, [ports, asks and answer rows](input.md#5-ports)
in that order, sorted within each group by key. Prefix keys with `seat_`,
`port_`, `ask_` or `answer_`. Keep display names unchanged.

- `ask_<n>_<world>_<export>` includes the world's name length `n` and survives
  port renames. Asks follow [export renames](lang.md#ports).
- A seat contains `record` (the command visible to modules) and `players`
  (a [mark](input.md#where-a-player-is) per place).
- `prev_<i>` shadows follow in plan order with their source field's path
  as name and its type. All `_world` defaults are zero.

Module instances follow in plan order at 64-byte boundaries. A world
with [data inputs](lang.md#data) also keeps their 32-byte digests in
`_world`. The actual data remains outside the arena. See
[plan offsets](plan.md#the-sim-section-in-order).

## 7. Zero initialization and derived migrations

At tick boundaries, padding, gaps, free slots and unused occupancy bits
must be zero. The [migration program](plan.md#6-migration-programs)
matches module instances, state fields and members by key or alias
(`was`). A derived migration is a conversion the compiler can generate
from the two layouts. An [authored migration](lang.md#2-migration)
supplies the conversion in a `migrate` block.

### Fields, numbers and collections

- Copy unchanged values even if their offsets move. A missing field takes
  its default from the first plan that introduces it to that save.
- Report dropped blocks and field paths once. Retire removed keys unless
  they're reused or belong to `_world` (`LAY07`).
- If a function export disappears and another appears in the same edit,
  require `from` (`LAY07`). Otherwise a rename could lose the answer rows.
- Carry values into a containing range. Narrowing a range or shortening
  an array requires an authored migration (`LAY08`). For local play,
  [`puckc run`](plan.md#6-migration-programs) can clamp values and keep
  the array prefix.
- Widen integers through 256 bits, keeping signedness or going unsigned
  to wider signed. Sign-extend `fixed32` to `fixed64`. Recurse through
  structs, equal-width vectors, nonshrinking arrays and pools (§3).
- Migrate only live members, starting from the new defaults. A new part
  that excludes zero needs a default. Handles follow pool renames.
- A pool inside the member of another keeps its members only as they are.
  A change to them requires an authored migration (`LAY08`).

### Seats and pending questions

- Reset changed seats and ports but preserve player marks for places that
  still exist.
- Keep the destination and surviving ask slots. If the signature changes,
  set `asked` to `answered` and clear `waits`. Added slots start empty.
  Removing a slot withdraws its question. See [edit order](input.md#pending-questions-during-a-plan-change).
- Retain the world, place, `decided` and `runs` in answer rows. Discard
  answers whose type changed. Reducing the number of rows fails (`LAY08`)
  except during local play, which reports the discarded rows.

### Optionals, enums and flag sets

- When converting `T` to `T?`, initialize `some` and migrate into its
  payload. The reverse requires an authored migration (`LAY08`).
- Match live and retired variants by key or alias, ignoring their
  numbers. Several variants may map to one. A missing variant gives
  `LAY07`. Initialize the new payload, then migrate the old one
  recursively unless its key is in `bare`. Converting between an enum
  and an integer requires an authored migration (`LAY08`).
- Direct upgrades must agree with every intermediate edit. Reject the
  following changes with `LAY08`.
  - A variant loses its payload without changing key or without a bare alias.
  - An earlier alias's new `bare` flag differs from the logical OR of its
    old flag and the new flag for the old key.
  - A variant gains a payload or replaces a discarded one without a
    default or authored migration.
- Between an integer and a flag set, copy or widen the number. Between
  flag sets, also preserve each flag by key or alias, or retire it.
  Lost lineage gives `LAY07`. Retired numbers stay reserved because live
  state can hold them. Changing a live number or making another change
  that cannot be derived requires an authored migration (`LAY08`).

### Suspended scripts

- A [script](lang.md#scripts) stores `due: u64`, an `at` enum (`none`, `start`,
  one `<text>_<nth>_of_<count>` per wait) and, for result scripts, an optional
  `answer`. Resume only with a matching key and compatible saved locals.
  Otherwise local play reports `gone` with `kept = 0`. Player plans require
  an explicit stop (`LAY07`).
- `_clock` exists when passes show `ticks_left`. The trailing `_due: [u64; n]`
  groups populations with scripts in field order. Each has one earliest tick
  per 64 slots, then one bit per slot allocated since the last scan.
  Reset on migration so the next tick scans every slot.

## 8. Restore

Validate every lane at genesis, on restore and after migration (`LAY10`).
Validate commands and samples during replay too (`INP14`). Every seat
must accept the all-zero command because a missing command supplies zeros.

| Value | Required check |
|---|---|
| `bool` | 0 or 1 |
| `fixed64`, `fixed32` | Exclude the most negative stored integer (`MIN`). |
| `unit64` | All bit patterns are valid. |
| `snorm16` | Exclude −32768. |
| Bounded value | Check each lane against its declared range. |
| Flag set | Accept every value of the underlying integer type. |
| Enum | Require a live or retired number, validate its payload and treat remaining storage as padding. |
| Struct with facts | Check each inequality encoded in its descriptor (§4). |
| Pool | Occupied slots require nonzero generations. Check padding even inside live slots. |

Enforce all zeroing rules in §7. Two states with identical field values
but different padding bytes would have different state hashes.

## 9. The state hash

Use the state hash to compare simulation results for the same world,
tick and simulation plan. A [checkpoint](input.md#4-lease-and-checkpoint)
keeps this fingerprint separately from the SHA-256 name of the snapshot.

At genesis (`t = 0`) and after each tick, split the arena into `n` pages
of 4,096 bytes. Hash only the bytes present in the last page. Compute
`block_hash[i]` as [XXH3-128](vectors/README.md) of page `i` with seed
0 and the default secret. Encode each digest in big-endian order, high
word first. The integer fields `t` and `n` use the usual
[little-endian encoding](README.md#conventions).

```
state_t = XXH3-128(tag("puck.state.v2") ‖ world[32] ‖ u64 t ‖ sim_plan[32] ‖ u32 n ‖ block_hash[0] ‖ … ‖ block_hash[n-1])
```

Verify a fetched snapshot by its SHA-256 name before checking this fingerprint.

## 10. Present blocks and snapshot tags

A snapshot for drawing holds the fields from immediately before and after
a tick. The frame thread can interpolate between the two values. Three
slots let the simulation publish a new pair while readers still use
older pairs.

Let `P` be the [present block size](plan.md#the-present-and-budget-sections).
The region and every slot start on 64-byte boundaries.

- `stride = round(64 + round(P, 8) + P, 64)`
- Region size is `64 + 3 × stride` bytes.
- At offset 0, `u64 latest = (publication << 2) | slot`. A value of zero
  means that no snapshot has been published yet.
- Slot `k` starts at `64 + k × stride` for `k = 0, 1, 2`. The following
  offsets are relative to that slot.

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

Zero the region initially. A **pin** is a reader's claim on a slot.
The writer can close a pinned slot to new readers. It may reuse the
slot only after the pin count reaches zero. The simulation skips busy
slots so it never waits for a reader.

**Tick thread**

1. Set `n = latest >> 2`. Try the two slots after `latest & 3` in cyclic
   order. For each candidate, atomically exchange `publication` with zero
   before checking `pins`. Skip pinned slots. If both are pinned, skip
   publication for this tick.
2. In the selected slot `s`, write both halves from the arena before
   and after the tick, the tick number, schema and flags. Clear flag
   bit 0 if the schema changed.
3. Release-store `publication = n + 1`, then `latest = ((n + 1) << 2) | s`.
   This order makes the completed slot visible before announcing it.

**Frame thread**

1. Acquire-load `latest`. Extract `n = latest >> 2` and `s = latest & 3`.
   Stop if `n = 0`.
2. Atomically increment the pin count for `s`. Check again that
   `publication == n`. If the check fails, release the pin and retry,
   making at most three attempts in total.
3. Copy both halves only if the schema matches (`FRM09`). Release the
   pin on every path. For an earlier [frame time](frame.md#6-present-timing-and-pacing),
   try publication `n − 1` under the same protocol.

The writer's exchange and the reader's pin increment are sequentially
consistent. They have one order that both threads observe. Either the
writer sees the pin and skips the slot, or the reader sees that the
publication has closed and skips the copy.
