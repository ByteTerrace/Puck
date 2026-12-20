# Layout

A layout fixes the same bytes on every machine. No block contains a pointer, code address or OS handle.
`bootstrap/Formats/Layout.cs` defines the descriptors and `StateHash.cs` checks restored bytes.

## 1. Blocks and rules

Each block's layout is described by a `PUCKLAY` product (§4) whose SHA-256 is its layout hash, under one of two rules:
- **`state` (1):** CPU state, `_world`, seat commands, export records and present blocks; allows every type except
  `float16` and `float32` (`LAY04`).
- **`gpu` (2):** push and uniform blocks (std430); allows `i32`, `u32`, `float32`, `float16` and their
  vectors, arrays and structs (`LAY04`).

## 2. Sizes and alignment

All multi-byte values are little-endian. Scalars have natural size equal to alignment: 1 (`bool` `0` or `1`, `u8`, `i8`),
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
| enum with values (state only) | below | below |
| enum or set (state only) | its underlying integer type (`u8`..`i64`) | its underlying integer type |
| `stream` (state only; forbidden inside arrays or pools, `LAY14`) | 16 (`u64 state`, `u64 inc`, `spec/arithmetic.md` §4) | 8 |

An enum with values is one byte, the number of the name, then room for the largest value a name holds, at the largest
alignment among them. Its size is 1, 2, 4 or 8 bytes, whichever first holds both, and its alignment that size, or more
where a value asks for more. Past 8 bytes it is a multiple of its alignment, which is at least 8. What the present name
does not use is zero. So code compares and copies it in whole words.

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
- `26` bounded scalar has header `u8 26, u8 kind, u16 0`, followed by the inclusive low and high in the scalar's own little-endian representation. Use a whole or fixed kind. A vector names this record as its element to bound every lane. Bounds change the descriptor and its hash, leaving value sizes and alignment alone. Unrestricted scalars keep their original encoding. The compiler interface uses type form 11, the kind and lane count as in form 1, then the same two ends. They participate in the interface hash.
- `16` `TxN`, `17` `[T; N]`, `19` `pool<T, N>`: `u32 element`, `u32 N`.
- `18` struct: `u32 F`, `F` fields `{str key, str name, u32 type, u32 offset, u16 was_count, str was[]}`, `u16 retired_count, str retired[]`.
- `20` `handle`: `str pool` (field path in this block).
- `24` enum or set: `u32 element` (type index for `u8`..`i64`), `u32 form` (0 enum, 1 set, 2 enum with values, 3 `T?`), then two lists, live first, each `u32 count, {str key, u64 number, u16 was_count, str was[]}[]` (signed values sign-extended). An enum without numbers is over `u8`, and its names count up from 0. Enums retire nothing: only older ones have a second list.
  In form 2 each live entry goes on with `u32 type` of what the name holds, or 0xFFFFFFFF. A type is followed by `u32` 1 where what it holds may be left out, `u32 length` and the bytes that it begins as, with length 0 for zeros. Then come `u16 bare_count, str bare[]`, those of `was` that are meant without what they held (`LAY06` for another). A list without types has form 2 only where an entry has a bare name. Form 3 is written as form 2, with the names `none`, which holds nothing, and `some`, which holds the T.

Start with a zero block. Default runs give the sorted maximal stretches of nonzero bytes inside it (`LAY12`).
An array of more than one element, all alike and not all zero, has its first element's runs, with a count and a stride, and a run before it ends where it begins. Arrays of arrays count as one array. An array inside such an
element is written as it lies there.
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
- Copy unchanged values even when moved. Additions keep defaults and seed streams. What a save gets for a field that it
  does not have is the default of the text that it meets first. Record each dropped block or
  field path once in `Derive.Result.Dropped`. Removed fields must retire all keys that none has again (`LAY07`) except in `_world`.
- Carry a range into any containing range. Narrowing requires an authored migration (`LAY08`).
- Widen integers through 128 bits, preserving signedness or going unsigned to wider signed. Sign-extend `fixed32`
  to `fixed64`. Recurse through structs, equal-width vectors, nonshrinking arrays and pools (§3).
- A seat whose type changed begins empty, since each tick brings its command.
- `T` becomes `T?` as a value that is there, over what a value of it begins as. The other way is authored (`LAY08`).
- Between two enums, each name that the old one has or had retired becomes the one that has its key or names it in
  `was`, whatever the numbers, and two may become one. A name that becomes none is `LAY07`. What it held goes along by
  these rules, over what a value of the new name begins as, unless the new name has it in `bare`. Refuse with `LAY08` what
  would make an old save end otherwise at once than through each edit between: a name that held something and holds
  nothing under the same key, a held value that goes without a bare name, a name of `was` that is bare in one of the two
  and not in the other though the name that had it is not bare, and a new value that does not say what it begins as. Between an enum and a
  number nothing is derived (`LAY08`).
- Between an integer and a set, copy or widen the number. Between two sets also preserve each value by key or alias,
  or retire it. Lost lineage is `LAY07`. Retired numbers stay reserved because live state can hold them. A changed
  live number or other nonderivable change needs an authored migration (`LAY08`).

## 8. Restore

Check every lane against its bounds before use at genesis, restore and migration (`LAY10`). Commands and sampled inputs must also fit, including during replay (`INP14`). A seat must accept the all-zero command. A `bool` is 0 or 1, `fixed64` and `fixed32` exclude `MIN`, `unit64` admits every bit pattern and `snorm16` excludes
−32768. An enum holds the number of a name that its record has, live or retired, and a set any number. Check what the present name holds, and take the rest of the room for padding. Unused occupancy bits, free slots and padding (including
inside live slots) must be zero. Live streams require odd `inc` and occupied slots require nonzero generation.
The state word of a live stream may be zero. Only an unseeded default has two zero words.

## 9. The state hash

After tick `t` (and at genesis, `t = 0`), with `n = arena size / 4096` and `block_hash[i]` the XXH3-128 of arena bytes
`[4096 i, 4096(i + 1))` (seed 0, default secret, canonical 16-byte big-endian high-then-low form;
[XXH3 reference answers](vectors/README.md))

```
state_t = XXH3-128(tag("puck.state.v2") ‖ world[32] ‖ u64 t ‖ sim_plan[32] ‖ u32 n ‖ block_hash[0] ‖ … ‖ block_hash[n-1])
```

The fingerprint compares computations. It excludes authority metadata. Two levels locate differences by block
and permit rehashing only dirty blocks. Verify a fetched snapshot by its SHA-256 name before checking this fingerprint.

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
