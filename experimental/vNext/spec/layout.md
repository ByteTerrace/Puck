# Layout

Machine-independent byte layouts, `PUCKLAY` descriptors, field and enum lineage, pools and handles, restore checks, the
XXH3-128 state hash and triple-buffered present slots (`bootstrap/Formats/Layout.cs`, `StateHash.cs`).

## 1. Blocks and rules

Each block's layout is described by a `PUCKLAY` product (§4) whose SHA-256 is its layout hash, under one of two rules:
- **`state` (1):** CPU state, `_world`, seat commands, export records and present blocks; allows every type except
  `f16` and `f32` (`LAY04`).
- **`gpu` (2):** push and uniform blocks (`spec/frame.md` §3, std430); allows `i32`, `u32`, `f32`, `f16` and their
  vectors, arrays and structs (`LAY04`).

## 2. Sizes and alignment

All multi-byte values are little-endian. Scalars have natural size equal to alignment: 1 (`bool` `0` or `1`, `u8`, `i8`),
2 (`u16`, `i16`, `snorm16`, `f16`), 4 (`u32`, `i32`, `fixed32`, `f32`), 8 (`u64`, `i64`, `fixed`), and 16 (`u128`,
`i128`, low word first). With element size `s`, alignment `a`, and `round(x, a)` rounding up to a multiple of `a`:

| Type | Size | Alignment |
|---|---|---|
| `vecN<T>` (`N = 2, 3, 4`), rule `state` | `N × s` | `a` |
| `vec2<T>` / `vec3<T>` / `vec4<T>`, rule `gpu` | `2s` / `3s` / `4s` | `2a` / `4a` / `4a` (a following scalar packs into `vec3`'s fourth slot, as in std430) |
| `[T; N]` (`N ≥ 1`) | `N × round(s, a)` | `a` |
| struct | fields in declaration order at `round(previous end, field alignment)`; size `round(end, alignment)` | largest field alignment (1 if empty) |
| `pool<T, N>` (state only) | §3 | `max(8, a)` |
| `handle<pool>` (state only) | 8 (`u32 index`, `u32 generation`) | 4 |
| enum or set (state only) | its underlying integer type (`u8`..`i64`) | its underlying integer type |
| `stream` (state only; forbidden inside arrays or pools, `LAY14`) | 16 (`u64 state`, `u64 inc`, `spec/arithmetic.md` §4) | 8 |

## 3. Pools, handles, generations

`pool<T, N>` holds up to `N` values of `T`, with `W = ceil(N / 64)` and slot stride `round(s, a)`:

| Offset | Field |
|---|---|
| `0` | `occupancy: [u64; W]`: bit `i % 64` of word `i / 64` is 1 while slot `i` is live; bits `≥ N` are zero |
| `8W` | `generation: [u32; N]` |
| `round(8W + 4N, a)` | `slot: [T; N]`; total pool size `round(slots + N × stride, max(8, a))` |

**Insert** chooses the lowest index `i` with occupancy bit `i` clear and `generation[i] ≠ 0xFFFFFFFF`, sets the bit,
increments `generation[i]` and returns `(i, generation[i])` (or none when full). **Remove** clears the bit and zeroes
slot `i`, preserving `generation[i]`; a slot removed at `0xFFFFFFFF` is permanently retired. Generations start at 0, so
`(0, 0)` is the null handle and never live. Each handle type names its pool's field path in the same block (`LAY13`) and
cannot appear in ports or exports (`LAY09`). Growing a pool zero-extends; shrinking to `M` refuses at the switch tick if
any slot `≥ M` is live and zeroes handles into that pool whose index is `≥ M`.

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
32         T type records, then R default runs {u32 offset, u32 length, bytes[length]}
```

Each type record begins with `u8 kind` and three zero bytes (`LAY01` on truncation):
- `1..14`: `bool u8 i8 u16 i16 u32 i32 u64 i64 fixed fixed32 snorm16 f16 f32` (no payload); `21`: `stream`; `22, 23`: `u128`, `i128`.
- `16` `vecN<T>`, `17` `[T; N]`, `19` `pool<T, N>`: `u32 element`, `u32 N`.
- `18` struct: `u32 F`, `F` fields `{str key, str name, u32 type, u32 offset, u16 was_count, str was[]}`, `u16 retired_count, str retired[]`.
- `20` `handle`: `str pool` (field path in this block).
- `24` enum or set: `u32 element` (`u8`..`i64`), `u32 form` (0 enum, 1 set), then live and retired lists `u32 count, {str key, u64 number, u16 was_count, str was[]}[]` (signed values sign-extended).

Default runs record sorted maximal stretches of non-zero default bytes inside the block (`LAY12`); `state` default
images must pass §8's checks with all streams zero (`LAY10`). **Canonical form** (`LAY99`) lists deduplicated types
children-first in post-order (`LAY03`), struct fields in declaration order, enum live and retired entries in ascending
numeric order, and §2 sizes and offsets (`LAY05`).

## 5. Field identity and lineage

Keys are `1..64` ASCII characters of `[A-Za-z0-9_]` (`LAY11`). A rename (`level: fixed = 0 from height`) retains prior
keys in `was`, and removing a field records its key and lineage in `retired`. Within a struct or enum, live keys, `was`
entries and retired keys are pairwise distinct (`LAY06`), and live and retired enum numbers are pairwise distinct and in
range (`LAY15`). Field paths join keys from the root with `/` (`body/vel`).

## 6. The world arena

A world's arena holds values and handles only, sized to a multiple of 4096 bytes with zeroed gaps:
1. Block 0 (`_world`) at offset 0 (`state` rule): `seat_<key>` sorted by seat key; `port_<key>` sorted by port key
   (structs of `spec/input.md` §5 with `[u8; 32]` digests and `{seq: u64, length: u32, zero: u32, bytes: [u8; max]}`
   entries, defaulting to zero except outbound `next_seq = 1`); and `prev_<i>` shadows in plan order.
2. Instance blocks in plan order, each at a 64-byte-aligned offset.

## 7. Zeroing, and what migrations derive

Padding, arena gaps, free pool slots and pool bits `≥ N` are zero at every tick boundary. Between descriptors matched by
instance and field key or `was`, migrations (`spec/plan.md` §6) derive: byte copies for unchanged, moved or renamed
fields; default values (and `seed` for streams) for added fields; drops for removed fields whose keys and lineage appear
in `retired` (`LAY07`; `_world` seats, ports and `prev` shadows drop without retirement); exact widening (`i8→…→i64`,
`u8→…→u64`, unsigned to wider signed, `fixed32→fixed`), lifted over vectors, non-shrinking arrays, pools and structs;
and enum/set or integer↔enum/set copies or widenings when every old value is kept or retired with its original number
(`LAY07`, `LAY08`). Any other change is refused (`LAY08`) unless an authored `migrate` assigns the field.

## 8. Restore

Before use, restored bytes are checked against their descriptor (`LAY10`): every `bool` is `0` or `1`, no `fixed` or
`fixed32` holds `MIN`, every `snorm16` lies in `[-32767, 32767]`, every `stream` has odd `inc` (or all 16 bytes zero),
pool bits `≥ N` and free slots are zero, and every uncovered or padding byte (including inside live pool slots) is zero.
Enum fields accept any value of their underlying integer type.

## 9. The state hash

After tick `t` (and at genesis, `t = 0`), with `n = arena size / 4096` and `block_hash[i]` the XXH3-128 of arena bytes
`[4096 i, 4096(i + 1))` (seed 0, default secret, canonical 16-byte big-endian high-then-low form;
`bootstrap/Formats/Xxh3.cs`, `../src/std/README.md`):

```
state_t = XXH3-128(tag("puck.state.v2") ‖ world[32] ‖ u64 t ‖ sim_plan[32] ‖ u32 n ‖ block_hash[0] ‖ … ‖ block_hash[n-1])
```

`state_t` is a `Fingerprint` for comparing whether two runs computed identical state (the two levels permit hashing only
dirty blocks), never a product digest; authority metadata stays out of it.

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

**Publish:** choose a slot `s` other than `latest`'s, `seq_cst` store `publication = 0` and read `pins` (trying the
other free slot if pinned, or skipping publication if both are pinned), write `tick`, `schema`, `flags` (bit 0 clear
across a schema change) and both halves, then release-store `publication = n + 1` and `latest = ((n + 1) << 2) | s`.
**Read:** acquire-load `latest` (drawing nothing when `n = 0`), `seq_cst` increment `pins[s]` and recheck
`publication[s] == n` (retrying up to three times), read the halves if `schema` matches (`FRM09`), and
release-decrement `pins[s]` (reading publication `n - 1` when showing before `tick - 1`, `spec/frame.md` §6).

## Refusals

| Code | Text |
|---|---|
| `LAY02` | `magic is not PUCKLAY version 1; this is not a layout descriptor, or it is from a newer compiler` |
| `LAY06` | `key '{key}' is used twice in a struct or an enum (as a field or value, a was entry or a retired key); keys are never reused, so pick a new key` |
| `LAY11` | `key '{key}' is not 1 to 64 characters of A-Z, a-z, 0-9 and _; rename it` |
| `LAY12` | `default run at {offset} is not canonical (runs are maximal stretches of non-zero bytes, sorted, inside the block); rewrite it with the descriptor writer` |
| `LAY13` | `a handle names '{pool}', which is not a pool in this block; name the field path of the pool it indexes` |
| `LAY14` | `a stream inside {where} would share one seed with its neighbours; give each stream its own field` |
| `LAY15` | `number {number} of '{key}' is another value's (or a retired one's), or is outside {type}; give each value a number of its own` |

Other layout refusal codes (`Layout.cs`, `StateHash.cs`): `LAY01`, `LAY03`, `LAY04`, `LAY05`, `LAY07`, `LAY08`, `LAY09`,
`LAY10`, `LAY99`.

## Vectors

[`layout/`](vectors/README.md#layout), [`state/`](vectors/README.md#state), [`restore/`](vectors/README.md#restore),
[`present/`](vectors/README.md#present) and [`xxh3-128/`](vectors/README.md#xxh3-128).
