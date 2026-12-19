# Layout

How every value is laid out in bytes (choice 6): sizes and alignment, the layout descriptor that records a block's
layout, field identity and rename lineage, pools, handles and generations, zeroing, the state hash over 4 KiB blocks,
and the present blocks the frame reads. The compiler decides layouts by the rules below (not by C's rules); the
reader and writer are `bootstrap/Formats/Layout.cs` and `StateHash.cs`.

## 1. Blocks and rules

A **block** is a run of bytes with one layout: an instance's state, the world block (§6), a seat's command, an export's
record, a push block. Each block's layout is a **descriptor** (§4), and its **layout hash** is the SHA-256 of the
descriptor's bytes, which is also the descriptor's product name. A block is laid out by one of two **rules**:

| Rule | Used for | Allows |
|---|---|---|
| `state` (1) | everything the CPU keeps: state, the world block, commands, exports, present blocks | every type except `f16` and `f32` |
| `gpu` (2) | push constants and uniform blocks (`spec/frame.md`) | `i32 u32 f32 f16`, their vectors, arrays and structs |

## 2. Sizes and alignment

All multi-byte values are little-endian. Scalars have their natural size and alignment:

| Type | Size = alignment | Bytes |
|---|---|---|
| `bool` | 1 | `0` or `1` only |
| `u8 i8` | 1 | |
| `u16 i16 snorm16 f16` | 2 | `snorm16` is Vulkan's SNORM (`value = max(v / 32767, -1)`, `spec/arithmetic.md` §2) |
| `u32 i32 fixed32 f32` | 4 | `fixed32` is Q16.16 |
| `u64 i64 fixed` | 8 | `fixed` is Q48.16 |
| `u128 i128` | 16 | the low word first |

Composites, where `s` and `a` are the element's size and alignment and `round(x, a)` rounds up to a multiple of `a`:

| Type | Size | Alignment |
|---|---|---|
| `vecN<T>`, N = 2, 3, 4, rule `state` | `N × s` | `a` |
| `vec2<T>`, rule `gpu` | `2s` | `2a` |
| `vec3<T>`, rule `gpu` | `3s` | `4a` (a following scalar packs into the fourth slot, as in std430) |
| `vec4<T>`, rule `gpu` | `4s` | `4a` |
| `[T; N]`, N ≥ 1 | `N × round(s, a)` (the stride) | `a` |
| struct | fields in declaration order, each at `round(end of previous, its alignment)`; size `round(end, alignment)` | the largest field alignment (1 if empty) |
| `pool<T, N>` (state only) | §3 | `max(8, a)` |
| `handle<pool>` (state only) | 8: `u32 index`, `u32 generation` | 4 |
| an enum or a set (state only) | its whole type's: memory holds the number | its whole type's |
| `stream` (state only; never inside an array or pool, whose elements would share one seed: `LAY14`) | 16: `u64 state`, `u64 inc` (`spec/arithmetic.md` §4) | 8 |

The `gpu` rule is Vulkan's std430 rule restricted to these types, so a push block's CPU bytes and its SPIR-V `Offset`
decorations come from one descriptor (`spec/frame.md` §3). Nothing in the `state` rule depends on the machine, so a
block's bytes are the same on every OS and every instruction set by construction (no pointer, no native alignment, no
endianness but little).

## 3. Pools, handles, generations

`pool<T, N>` holds up to `N` values of `T`, with `W = ceil(N / 64)`:

| Offset | Field |
|---|---|
| 0 | `occupancy: [u64; W]`: bit `i % 64` of word `i / 64` is 1 while slot `i` is live; bits `≥ N` are zero |
| `8W` | `generation: [u32; N]` |
| `round(8W + 4N, a)` | `slot: [T; N]` |
| | size `round(slots + N × stride, max(8, a))` |

- **Insert** takes the lowest index `i` with its occupancy bit clear and `generation[i] ≠ 0xFFFFFFFF`, sets the bit,
  increments `generation[i]` and gives the handle `(i, generation[i])`. A full pool gives none, and the language makes
  the caller handle it. There is no free list, so the bytes are a function of the live set and the generations alone.
- **Remove** clears the bit and zeroes the slot's bytes; the generation stays.
- **Retire on wrap.** A slot whose generation reached `0xFFFFFFFF` and is then removed is never reused.
- **A handle** `(i, g)` is live when bit `i` is set and `generation[i] = g`. Generations start at 0 and the first insert
  makes 1, so `(0, 0)` is never live: it is the null handle, and zeroed bytes hold it.
- **Handles are pool-qualified**: the handle type names the pool's field path in the same block (§5), so a handle into
  one pool is not a handle into another of the same element type. Handles never cross a block or a world: ports and
  exports refuse a handle type (`LAY09`).
- **Resizing** is a migration (§7): growing keeps every byte and zero-extends; shrinking to `M` is refused at the switch
  tick if any slot `≥ M` is live, and zeroes every handle into that pool whose index is `≥ M`, so a stale handle cannot
  revive when the pool later grows.

## 4. The layout descriptor

Product bytes, magic `PUCKLAY` then `01`; strings are `str` (u16 byte length, UTF-8) as `spec/README.md` defines.

```
off  size  field
0    8     magic 50 55 43 4B 4C 41 59 01 ("PUCKLAY", version 1)
8    4     rule: 1 state, 2 gpu
12   4     size of the block
16   4     alignment of the block
20   4     T, the number of type records
24   4     root: the index of the root type (a struct), always T - 1
28   4     R, the number of default runs
32         T type records, then R default runs
```

A type record is `u8 kind`, three zero bytes, then by kind:

| Kind | Type | Payload |
|---|---|---|
| 1 to 14 | `bool u8 i8 u16 i16 u32 i32 u64 i64 fixed fixed32 snorm16 f16 f32`, in that order | none |
| 16 | `vecN<T>` | `u32 element` (a scalar's index), `u32 N` |
| 17 | `[T; N]` | `u32 element`, `u32 N` |
| 18 | struct | `u32 F`, then F fields `{str key, str name, u32 type, u32 offset, u16 was count, str was[]}`, then `u16 retired count, str retired[]` |
| 19 | `pool<T, N>` | `u32 element`, `u32 N` |
| 20 | `handle` | `str pool`: the field path of its pool in this block |
| 21 | `stream` | none |
| 22, 23 | `u128`, `i128` | none |
| 24 | an enum or a set (`lang.md` §10) | `u32 element` (its whole type's index, `u8` to `i64`), `u32 form` (0 an enum, 1 a set of bits), two lists (live, then retired), each `u32 count, {str key, u64 number, u16 was count, str was[]}[]`; a signed type's number is sign-extended |

A default run is `u32 offset, u32 length, bytes[length]`. The runs are the block's **default image**: the bytes a new
block holds before anything runs. Bytes outside every run are zero; each run is a maximal stretch of non-zero bytes, and
the runs are sorted by offset. A state default image must itself pass §8's restore checks (`LAY10`).
Streams must default to zero and are seeded (`spec/arithmetic.md` §4) when they first exist.

**Canonical form**, which the reader enforces (decode, re-encode, compare: `LAY99`): types are listed children first in
post-order from the root, fields in declaration order, an enum's values and its retired ones each in the order of their numbers, each structurally distinct type once, at its first visit; every
type index points at an earlier record; offsets, sizes and alignments equal what §2 computes (`LAY05`); `rule` allows
every type used (`LAY04`).

## 5. Field identity and lineage

**Names carry identity** (the syntax test chose form A, `design/syntax/form-a.md` at `67d9bfa523`). A field's **key**
is its name in the source: 1 to 64 characters of `[A-Za-z0-9_]`, unique among its siblings. The descriptor also keeps a
display **name**, which for source fields equals the key; the composer's own fields (the world block's `seat_pad`,
`port_link`) carry the source's name there (`pad`, `link`).

A rename is written `level: fixed = 0 from height`: the field's key is `level` and its **`was`** list holds `height`.
The lineage stays on later edits (form A: "keep that lineage on later edits"), so a migration from any predecessor
that still says `height` finds it. A struct's **`retired`** list holds keys removed in its lineage, which may never be
used again. Within one struct the keys, every `was` entry and every retired key are pairwise distinct (`LAY06`), so a
key is never reused for a different field, even across versions a migration skips.

**An enum's values** are identified the same way, each by its key with its own `was`, and its number is what memory
holds for it. A value that goes is `retired` with its number and all earlier keys. Live state may hold it, so neither the number nor any key is used again. Keys are
distinct as a struct's are, and so are numbers, the retired ones among them (`LAY15`).

A **field path** is the keys from the block's root joined by `/` (`body/vel`); array elements share their array's path.
An instance is identified the same way by its key in the plan (`spec/plan.md` §2), with its own `was`.

## 6. The world arena

A world's state is one **arena** (choice 6), laid out by the plan (`spec/plan.md` §3):

- the **world block**, key `_world`, at offset 0, whose descriptor the composer writes exactly so (it feeds the arena
  digest, `sim_plan` and every state hash): one struct, by the `state` rule, with these fields in this order:
  1. per seat, sorted by seat key: key `seat_<key>`, name `<key>`, the seat's command type (the tick's command, zero
     when absent);
  2. per port, sorted by port key: key `port_<key>`, name `<key>`, a struct of `spec/input.md` §5's fields with its
     keys (`sender`, `sender_tick`, `record`; `source`, `floor`, `count`, `zero`, `entries`; `next_seq`, `acked`,
     `destination`, `entries`), each digest an `[u8; 32]`, each entry a struct `{seq: u64, length: u32, zero: u32,
     bytes: [u8; max bytes]}`;
  3. per `prev` copy, in the plan's order: key `prev_<i>` (its index), name the field path it shadows, the source
     field's type.

  Its default image is zero except each outbound port's `next_seq`, which is 1;
- each instance's block, in plan order, each at a 64-byte-aligned offset;
- the arena's size rounded up to a multiple of 4096, the gap bytes zero.

The arena holds values and handles only: no pointer, no code address, no OS handle, nothing machine-dependent. Its bytes
are canonical because one image and one layout produce them (choice 6), so the state hash takes them raw.

## 7. Zeroing, and what migrations derive

Padding bytes, the arena's gaps, removed pool slots and pool bits `≥ N` are zero at every tick boundary. A tick writes
only its own block; a new arena starts as the plan's default images.

A migration (`spec/plan.md` §6) is derived from the old and new descriptors, block by block (matched by instance key or
`was`) and field by field (matched by key, or by a key in the new field's `was`):

| Change | Derived step |
|---|---|
| unchanged, moved or reordered field | byte copy |
| added field | its default (already in the new arena's default image); each stream in it is seeded (`seed`, `spec/plan.md` §6) |
| removed field | list its path once in the composer's `Derive.Result.Dropped` (the wire report carries the outcome only). Its key and all previous keys must be in `retired` (`LAY07`) |
| seat, port or `prev` copy gone from the world block (§6) | dropped and listed: the block is the composer's, so no source retires the key, and a later plan may have the seat again |
| renamed field | copy, matched through `was` |
| `i8 → i16 → i32 → i64`, `u8 → … → u64`, `u8/u16/u32 → wider signed`, `fixed32 → fixed` | exact widening (sign- or zero-extension) |
| `vecN<T> → vecN<U>`, `[T; N] → [U; M ≥ N]` with `T → U` derivable | element by element; new elements default |
| `pool<T, N> → pool<U, M>`, `T → U` derivable | occupancy, generations and slots copied; `M < N` checked at the switch tick |
| struct → struct | recursively, field by field |
| enum → enum, or set → set | the numbers, copied or widened as their whole types are, when each old value is there by its key or a `was` with the number it had, or retired with it. A value gone without a word is `LAY07`; one with another number is `LAY08`, since what live state holds would change its name |
| a whole number ↔ an enum or a set | the number, copied or widened |
| anything else (narrowing, `fixed → int`, a scalar into a struct, ...) | refused (`LAY08`) unless an authored `migrate` covers the field |

## 8. Restore

A block restored from a snapshot or a peer is checked against its descriptor before use (`LAY10`): every `bool` byte is
`0` or `1`; no `fixed` or `fixed32` holds MIN; every `snorm16` is in `[-32767, 32767]` (the recorded range, `spec/input.md` `INP14`); every `stream` `inc` is odd (or the field is
all zero). Every pool bit `≥ N` is zero, every free slot's bytes are zero, and every byte no field covers is zero,
including padding inside live slots (`restore/live-pool-padding`). An enum's bytes may hold any number of its whole type: one
without a name is a value too (`lang.md` §10), so a restore never rests on which names a build has.

## 9. The state hash

After tick `t` (and at genesis, `t = 0`), with `n = arena size / 4096` and `block_hash[i]` the XXH3-128 of arena bytes
`[4096 i, 4096 (i + 1))`, 16 bytes each:

```
state_t = XXH3-128(tag("puck.state.v2") ‖ world[32] ‖ u64 t ‖ sim_plan[32] ‖ u32 n ‖ block_hash[0] ‖ … ‖ block_hash[n-1])
```

**What it is for.** Every tick answers one question with it: did two of our machines, or one machine twice, compute the same state from
the same inputs? It finds a wrong instruction, a compiler's error or bytes a tick left behind. It keeps no one honest and need not: a
machine that would lie about its state can send the right hash of a state it does not have, whatever the function, so nothing is gained
by one that resists forgery, and a tick would pay for it over the whole arena. On a processor without SHA extensions (i5-8400) SHA-256
took 32.4 ms over a 4 MiB arena, almost two ticks at 60 Hz; this takes 0.58 ms (`src/std/README.md`). Two states that differ by accident
share a hash with odds of 2^-128. Anything that names, fetches, orders or signs takes SHA-256 or SHA-384 as before: the chain, `sim_plan`,
a snapshot's name and the checkpoint's own (`spec/input.md` §3, §4). A state that came from elsewhere is accepted by its snapshot's name,
never by this hash.

**XXH3-128** is the 128-bit form of XXH3 with seed 0 and the default secret ([specification](https://github.com/Cyan4973/xxHash/blob/v0.8.3/doc/xxhash_spec.md),
version 0.2.0), and its 16 bytes are the canonical ones, the high half first and each half big-endian, as `xxh128sum` prints them.
The C# reference is `bootstrap/Formats/Xxh3.cs`, the language's `src/std/xxh3.puck`, and both are held to the values xxHash publishes
([`xxh3-128/`](vectors/README.md#xxh3-128)). In the formats it is a `Fingerprint`, a type of its own, so it never stands where a digest should.

The two levels say which block differs, and let a node recompute only the blocks a tick can write (known from effects). The value is
always the hash of every block's current bytes; genesis and every migration hash all blocks.

`sim_plan` is the hash of the plan's simulation section (`spec/plan.md` §2), so a presentation-only edit leaves the state
hash unchanged. Authority metadata (epoch, lease holder, replica set) is not in the arena and not in the hash: it lives
in the chain and the lease (`spec/input.md`).

## 10. Present blocks and snapshot tags

The frame reads a world's state only through its **present block** (choice 9): the plan's present fields (`spec/plan.md`
§5) copied after each tick, `P` bytes. Three **slots** per world, each 64-byte aligned:

```
off   size  field
0     8     publication: the publication number this slot holds (0 = being written or never written)
8     8     tick: the tick of the current half
16    32    schema: the plan's present schema (spec/plan.md §2), the bytes' meaning
48    4     pins: frame readers holding the slot (atomic)
52    4     flags: bit 0 set when the previous half is valid; all other bits zero
56    8     zero
64    P     previous: the present fields after tick - 1
64+round(P, 8)   P   current: the present fields after tick
```

The **present region** of a world is `64 + 3 × stride` bytes, 64-aligned, with `stride = round(64 + round(P, 8) + P,
64)`: a `u64 latest = (publication << 2) | slot` at offset 0 (the rest of that first 64 bytes zero), then slots 0, 1 and 2
at `64 + k × stride`. It starts all zero: `latest = 0`, every `publication = 0`, which means nothing is published yet;
a reader that finds `latest >> 2 = 0` draws nothing. Each slot holds both halves, so interpolation never mixes two
publications, and a switch tick that changes the schema writes `flags = 0` (draw the current half alone): a frame never
interpolates across schemas.

- **Publish** (the world's tick thread, after tick `t`), with `n = latest >> 2` (0 before the first publication): take a
  slot `s` other than `latest`'s (any slot, before the first); store `publication = 0`;
  then read `pins` (both sequentially consistent); if `pins ≠ 0` try the other non-latest slot, and if both are pinned
  skip this publication. Write `tick`, `schema`, `flags` and both halves; store `publication = n + 1` with release; then
  `latest = ((n + 1) << 2) | s` with release. Simulation never waits for the frame.
- **Read** (the frame thread): load `latest` with acquire to get `s` and `n` (stop if `n = 0`); increment `pins[s]`; then load
  `publication[s]` (both sequentially consistent); if it is not `n`, decrement and retry (at most three times, then keep
  the previous frame's values). Read the halves, check `schema` against the frame program's, then decrement `pins[s]`
  with release. A frame that shows the world before `tick - 1` (`spec/frame.md` §6: a tick was published just now) then reads
  publication `n - 1` the same way from the other slot that still holds it, and else shows the newest's previous half.

## Refusals

| Code | Text |
|---|---|
| `LAY01` | `layout descriptor ends inside {field}; the bytes are truncated: rewrite them with the descriptor writer` |
| `LAY02` | `magic is not PUCKLAY version 1; this is not a layout descriptor, or it is from a newer compiler` |
| `LAY03` | `type {i} points at type {j}, which is not earlier in the table; list types children first` |
| `LAY04` | `{type} is not allowed by rule {rule}: state holds no floats, and push and uniform blocks hold only i32, u32, f32, f16 and their vectors, arrays and structs` |
| `LAY05` | `{what} is {actual} but the layout rules give {expected}; recompute offsets with spec/layout.md §2` |
| `LAY06` | `key '{key}' is used twice in a struct or an enum (as a field or value, a was entry or a retired key); keys are never reused, so pick a new key` |
| `LAY07` | `field '{path}' disappeared but its key is not retired; add '{key}' to the struct's retired keys, or keep the field` or `{field, value or instance} '{path}' lost the earlier key '{key}'; keep its rename lineage`; for an enum's value `value '{path}' disappeared and is not retired; add 'retired {key} = {number}' to the enum, or keep the value`, or `value '{path}' disappeared and '{other}' has its number {number}; write '{other} = {number} from {key}' if it is the same value renamed, or give it another number`, or `value '{path}' is no longer retired; keep 'retired {key} = {number}', since live state may hold it` |
| `LAY08` | `'{path}' changes from {old} to {new}, which cannot be derived; keep the type, or add a migrate that assigns it` or `'{path}' has the number {new}, and the state that runs holds it as {old}; keep the number, or add a migrate that says by name what each becomes` or `'{path}' retires with {new}, but its number {old} stays reserved; retire it with {old}` |
| `LAY09` | `a handle cannot leave its block: {where} holds a handle; send the value it names instead` |
| `LAY10` | `restored bytes break the layout at offset {offset}: {reason}; the snapshot is corrupt or from another layout, so fetch it again by hash` |
| `LAY11` | `key '{key}' is not 1 to 64 characters of A-Z, a-z, 0-9 and _; rename it` |
| `LAY12` | `default run at {offset} is not canonical (runs are maximal stretches of non-zero bytes, sorted, inside the block); rewrite it with the descriptor writer` |
| `LAY13` | `a handle names '{pool}', which is not a pool in this block; name the field path of the pool it indexes` |
| `LAY14` | `a stream inside {where} would share one seed with its neighbours; give each stream its own field` |
| `LAY15` | `number {number} of '{key}' is another value's (or a retired one's), or is outside {type}; give each value a number of its own` |
| `LAY99` | `layout descriptor is not in canonical form at byte {offset}; rewrite it with the descriptor writer` |

## Vectors

The index has [`layout/`](vectors/README.md#layout) for descriptors, [`state/`](vectors/README.md#state) for arenas with their state hashes, [`restore/`](vectors/README.md#restore) for §8's checks,
[`present/`](vectors/README.md#present) for slots and [`xxh3-128/`](vectors/README.md#xxh3-128) for the values xxHash publishes for XXH3.
