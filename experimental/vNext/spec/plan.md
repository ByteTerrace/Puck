# Plan

Nodes switch immutable [world and node plans](../bootstrap/Formats/Plan.cs) at tick boundaries.

## 1. Products and their keys

```
source_hash = SHA-256(tag("puck.source.v1") ‖ str module name ‖ u64 length ‖ UTF-8 text)
compiler_id = SHA-256(tag("puck.compiler.v1") ‖ u32 n ‖ (str library ‖ u64 length ‖ code)*n)
build_key   = SHA-256(tag("puck.build.v1") ‖ source_hash ‖ compiler_id ‖ str target ‖ str options ‖
                      u32 n ‖ (str name ‖ hash)*n)
target      = "x86-64-v3+spirv-1.6"
options     = ""   (v1)
```

- **Module text:** From `module` through last item, join tokens with LF at line starts and space elsewhere, ending with LF (CRLF → LF). Omit comments and `example`/`property`/`workload` blocks (keep one LF if either neighbor had a line break).
- **Compiler identity:** Hash `puckc` and all transitively referenced `Puck.*` assemblies (sorted by ordinal name without `.dll`) with COFF timestamp, 16-byte module ID, debug directory, and pointed-to ranges zeroed.
- **Build dependencies** (name + digest pairs in order):
  1. `implements [platform] <Interface>` with declared interface hash.
  2. `old` with predecessor layout hash for `migrate`, or `migrated` with zero digest when completed/no predecessor.
  3. Distinct [checker queries](../bootstrap/Compiler/Front/Doors.cs) in first-use order (excluding `example`/`property`/`workload`): `Module.name` (includes float overload), `Module.` (module only), `Module.*` (full interface), `Module.?` (SHA-256 of `?` if present, else zero).
  4. `Module.name()` for each called imported Puck function in import order, then by first use for modules that only `x.f(...)` leads to: function hash (copied body), `SHA-256("<binding hash> <function hash>")` (bound body), or binding hash (declared interface).
- **[Number inputs](lang.md#8-worlds):** Substitute defaults before comparing instances; equal values share an image. Nondefault values specialize image/shaders using build formula with `source_hash = module build_key`, zero `compiler_id`, and `given` = SHA-256 of UTF-8 unsigned decimal raw lanes (comma-separated per input, space-separated in declaration order).
- **[Function hash](../bootstrap/Compiler/Products/Bodies.cs):** Hash module name, LF, [PIR text](pir.md), and `name hash\n` per referenced function/table in first-use order (callees first).
- **Bodies travel** as PIR into callers unless the defining module is raw, implements an interface, has a cell, calls foreign code, or calls one that does. [Build associations](channel.md) store image/interface/shader digests; products embed neither `source_hash` nor `compiler_id`.
- **[Interface](../bootstrap/Compiler/Products/Interface.cs):** `PUCKIFC` v13 stores module name, flags byte (`1` raw, `2` implements contract, `4` raw contract, `8` number inputs, `16` lane params, `32` `asker` params, `64` scripts), dependent types, inputs, ordered signatures/effects/facts, the views that each function may keep (a count, or 255 for all, and 4 bytes each: parameter, views on the way, and where it stays), shader restrictions, exported constants, and number inputs (with defaults) last. Export position gives ordinal. Generic functions record type param and per-version entries instead of an ordinal; flag 16 adds lane param/counts; flag 32 adds `asker` index + 1 (0 if none); flag 64 appends exported scripts. Implementations bind by interface hash (`W012`, `PKM22`).

### What a function relies on

[Each function's record](../bootstrap/Compiler/Products/Relied.cs) lists sorted `(question, answer)` pairs (`Module.name` = callee sentence with ranges/facts/effect; `Module.name()` = imported body hash).
After the dependencies above, `build_key` appends one pair per function, tick, `begin`, `migrate`, entry, and shader stage:

```
relied name = SHA-256(tag("puck.relied.v1") ‖ compiler_id ‖ u32 n ‖ (str question ‖ D answer)*n)
```

Calling a function whose sentence (or imported body) is absent fails `PIR14`. Compiler-generated functions use their source function's record. `property` sentences are never relied upon.
Note: `prove` facts in caller PIR are keyed by the function hash inside the [machine key](../bootstrap/Compiler/Products/Build.cs); imported constants/tables/types are keyed by checker queries; `property`/`example`/`workload`/comments never enter images.

### Pieces of a function

A [session](../bootstrap/Compiler/Products/Session.cs) caches five maps per function ([Pieces.cs](../bootstrap/Compiler/Products/Pieces.cs)): `bodies`, `inlined`, `emitted`, plus `prices` and `split` for loop splitting (`Adopt` copies the first three). No key stores source positions.

| Piece | Key |
|---|---|
| [checked body](../bootstrap/Compiler/Front/Checker.Kept.cs) + lowered PIR | location, text, and meaning of referenced module names (signature w/o effect, constant value, type); `begin`/`tick` add state, inputs, random sources |
| PIR after inlining | module name + function PIR; reused only if replaying inlining yields identical callee digests/counts |
| machine code (both targets) | calling convention, inlined PIR, and referenced externals/tables/cells/inbound conventions |

- Bodies with diagnostics or compile-time function calls are not cached. Effects, recursion, and example permissions run after all bodies.
- Checked bodies drop after 8 unused builds; other caches drop at 32,768 entries. See [Compiler README](../bootstrap/Compiler/README.md#what-the-next-process-finds) for `serve`/`run` rebuilds and `Standby`.
- **Both targets:** Every build compiles ISA 1 and ISA 2 ([targets](abi.md#1-the-puck-abi)). Checking, lowering, and inlining run once; later passes ask [Tier.cs](../bootstrap/Compiler/X64/Tier.cs) (e.g. `pdep`/`pext`, 3-input vector logic). Both `Tier.Low` and `Tier.Upper` currently set `Width = 32`, so vector width does not differentiate them today. Functions that never query `Tier` emit once; identical images emit only ISA 1 in the plan. Saves and recordings stay target-independent. Verified by `x86/ends`, `stub/ends`, `node/ends`, `build/one-function`, and `front/one-declaration`.

## 2. The plan's bytes

```
off    size  field
0      8     magic 50 55 43 4B 50 4C 4E 01 ("PUCKPLN", version 1; PLN02)
8      4     kind: 1 world plan, 2 node plan (PLN03)
12     4     os (platform): 0 for a world plan; 1 Windows or 2 Linux for a node plan (PLN03)
16     4     sim section size S
20     4     present section size P
24     4     budget section size B
28     4     zero
32     S     sim section
32+S   P     present section
32+S+P B     budget section; the plan ends here
```

| Hash | Over | Used by |
|---|---|---|
| plan hash | all bytes of the plan | `TickInput` switch, chain ([`input.md`](input.md)), manifest |
| `sim_plan` | `SHA-256(tag("puck.simplan.v1") ‖ u32 kind ‖ u32 os ‖ sim section)` | state hash ([`layout.md` §9](layout.md#9-the-state-hash)) |
| present schema | `SHA-256(tag("puck.present.v1") ‖ present section)` | present slots ([`layout.md` §10](layout.md#10-present-blocks-and-snapshot-tags)), frame program |

Kind, OS, entry block, and run ordinal must agree (`PLN03`). A node plan has zero seats, ports, exports, asks, and answers, and three zero `u32` words in its present section (note: `Plan.Validate()` checks section layout rather than rejecting nonzero world-only counts on `PlanKind.Node`).

### The sim section, in order

```
str     family              world family ('slice'), or 'node'
u32     rate                ticks per second, dividing 50,400 (PLN04)
u32     arena size          a multiple of 64 (spec/layout.md §6)
u32     entry block         node plans: module instance exporting 'run' and workers; world plans: 0xFFFFFFFF (PLN03)
u32     run ordinal         node plans: ordinal of 'run' in that image; world plans: 0xFFFFFFFF (PLN03)
u32 n   code table          n mapped bindings (spec/image.md §4; acyclic, PLN06):
          u32 k, {u32 isa, D image}[k]          ISA 1, then ISA 2 where its code differs; both share one interface
                                                and the slots below
          u32 m, {u32 target, u32 ordinal}[m]   per import: code index, 0xFFFFFFFF/0 cell, 0xFFFFFFFE/0 platform,
                                                or 0xFFFFFFFD/0 split (CodeSlot.Split)
u32 n   blocks              block 0 '_world' at offset 0 (no code or exports), then module instances at 64-aligned offsets:
          str key, u16 w, str was[w], D layout, u32 offset, u32 size, u32 code, u32 tick, u32 migrate,
          u32 n, u32 input[n] (TickEnv.input offsets)
u32 n   schedule            each module instance block index once, in tick order (§4, PLN07)
u32 n   prev copies         {u32 from, u32 to, u32 length}: arena copies into '_world' before each tick
u32 n   seats               {str key, D command layout, u32 offset in '_world', u32 places (0 for one record that is not
                             optional), D layout of the record of one place, u32 offset of the marks of its
                             [players](input.md#where-a-player-is), u32 answer whose askers bring players here (or 0xFFFFFFFF),
                             u32 offset in that optional answer of the byte that is 0 if the player stays (PLN16)}, sorted by key
u32 n   ports               {str key, D record layout, u32 offset, u32 size, str source}, sorted by key
u32 n   exports             {str key, D record layout, u32 offset, u32 size}, sorted by key
u32 n   asks                {str key, D question layout, D answer layout, u32 offset, u32 places, u32 stride,
                             u32 question at, u32 answer at, u16 new (1 if each question starts a world),
                             u32 key at, u32 key size (0 without a key: PLN16 if `new`), str source}, sorted by key;
                             question and answer count from the record, the key from the question
u32 n   answers             {str key, D question layout, D answer layout, u32 block, u32 ordinal, u16 askers,
                             u16 later (1 for a script, which answers when it returns), u32 offset,
                             u32 stride, u32 answer at}, sorted by key; one row of `stride` bytes for each asker (PLN16)
u32     rest                seconds of play that a world with a key runs on after the last question to it,
                             or 0 without a key ([`for`](lang.md))
D       before              the plan that this one was composed against, or zero (§6)
u32 n   migrations          {D from (predecessor arena digest), u32 n, ops[n] (§6)}, sorted by 'from'
```

Indices start at 0; `0xFFFFFFFF` marks absent code/tick/migrate. Sorted keys use strict byte order.
Block keys and `was` lists must be distinct (`PLN09`); blocks cannot overlap or leave arena (`PLN05`). First module instance starts ≥ 64 even if `_world` is empty.

### The present and budget sections

```
u32     present size        the present block's size (spec/layout.md §10)
u32 n   present fields      {u32 from, u32 to, u32 length}, strictly sorted by 'to'
u32 n   frame programs      {u32 target, D program}, sorted by target (v1: target 1, SPIR-V; empty when headless)
```

See [budget section](budget.md#2-the-plans-budget-section).

## 3. Arena, blocks and what an instance sees

```
arena digest = SHA-256(tag("puck.arena.v1") ‖ u32 arena size ‖ u32 n ‖ (str key ‖ D layout ‖ u32 offset ‖ u32 size)*n)
```

Hash blocks in plan order (equal digests allow identity copy). Input offsets land in `_world` or an earlier scheduled block (`PLN07`, `PLN08`).
Seats, [ports, asks, and answer rows](input.md#5-ports) fit `_world`; seat lengths fit `u16`; exports fit the arena.
Ports/exports use layout `T`; asks/answers use optional layouts (non-structs wrap in single-field struct `value`, or `places` for arrays). `source` is `World.export`.
Answer ordinals point to compiler-added entries after module exports: `fn(ptr, ptr, ptr, u32)` for `asker` functions (state, question, answer slot, row) and `fn(ptr, ptr, ptr, u32) -> bool` for exported scripts (starts when question non-null; writes optional answer and returns `running` when null).

## 4. One tick, in order

Use the running plan's schedule (including replay):
1. **Switch** to prepared plan `B` before sealing input: run §6 migration into a fresh arena, unless the worker has filled it for a world that stood still. On `PLN20`, keep running plan/arena, report ([`input.md` §6](input.md#6-prepare-switch-and-report)), and seal input without switching. Co-edited worlds switch atomically.
2. Save previous present half. Stage `prev` copies into a `_world` copy and validate against world layout before committing.
3. Apply sealed input to `_world` ([`input.md` §5](input.md#5-ports)).
4. In schedule order: run `begin(self, env)` named by §6 (tick 1 or switch), decide arrived questions, then run each `tick(self, env)` (followed by its due [scripts](lang.md#scripts)).
5. Save returning [script](input.md#asking-for-a-function) answers and number new questions. Hash arena and extend chain with running plan and sealed input.
6. Publish current + previous present halves ([`layout.md` §10](layout.md#10-present-blocks-and-snapshot-tags)).

### Loops on several cores

One thread runs the schedule; independent loops inside `tick` split across cores deterministically ([PIR §3.9](pir.md#39-steps-on-several-cores), [ABI §8](abi.md#8-a-loop-on-several-cores)):

- **Free** ([Apart.cs](../bootstrap/Compiler/Lower/Apart.cs)): iterations read only pre-loop state or their own writes; carried values only count or reduce integers/bools via `+ - min max and or ^` (or keep last write). Per-iteration `stack` buffers live inside the loop. Loops with `return`/`break` qualify if post-exit writes go to a `stack` buffer copied after the loop (no loop-carried counters).
- **Long enough** ([Splitting.cs](../bootstrap/Compiler/Products/Splitting.cs)): ≥ 40 µs on one Zen 2 core at max iterations, limit ≤ 2^20; grain targets ~5 µs (≥ 1/64 of iterations). Loops with `sat(to - from) / 2 <= grain` (`src/stub/team.puck:90`, up to `2 * grain + 1` iterations) or overlapping buffers stay on one core.
- Plans admit on single-core tick time.

### A tick that fails

If a [fault](abi.md#9-a-fault-in-the-code-of-a-world) occurs, or sealed input/`prev` copies fail layout checks, that world stops at its last completed tick. Other worlds finish the instant and continue (ports reading the stopped world become `none`; questions wait).

- Each tick keeps a page-digested backup (reusing [state hash](layout.md#9-the-state-hash) digests; copies only modified pages). On fault, changed pages restore from backup.
- After any fault, all world arenas are verified and restored at instant end (logging `NOD31` if cross-world corruption occurred). Unfaulted or out-of-arena writes are not detected.
- **Recovery:** Every accepted edit retries stopped worlds (changed plans migrate from last good tick; unchanged plans wait until changed worlds finish one tick). Refused first ticks on a new plan roll back to the prior plan/state. Faults in `migrate` refuse the edit for all worlds.
- On stop, the node saves all worlds and stores the failed tick's sealed input. `ends_by_itself` in [scheduler.puck](../src/node/scheduler.puck) governs process lifetime: `puckc run` waits for edits; player mode exits with `NOD32` if the windowed world stopped; servers/background stops keep running; fixed-tick runs continue while any world ticks.

## 5. Present fields

Each shown field copies `length` bytes from arena `from` to present `to`; both ranges must fit (`PLN08`).

## 6. Migration programs

Validate all writes against candidate arena and all reads against read-only predecessor before running (`PLN11`). Zero gaps and apply candidate defaults.
Each program starts with `u32 count`, then `count` ops (`u8 opcode`, 3 zero bytes, payload):

| Op | Payload | Effect |
|---|---|---|
| 1 `copy` | `u32 from, u32 to, u32 length` | copy old bytes to new arena |
| 2 `sext` / 3 `zext` | `u32 from, u32 to, u32 count, u8 from_size, u8 to_size, u16 0` | sign-/zero-extend `count` ints (`1,2,4,8,16` → wider `2,4,8,16,32`) |
| 4 `shrink` | `u32 old_pool, u32 old_capacity, u32 new_capacity, str path` | refuse switch if any slot `≥ new_capacity` is live |
| 5 `nullh` | `u32 new_block` | zero handles beyond their pool's new capacity |
| 7 `call` | `u32 new_block, u32 old_offset, u32 old_size` | call `migrate(old, new, env)`; return 1 refuses switch (`PLN20`) |
| 8 `begin` | `u32 new_block, u32 ordinal` | call `ordinal` at start of this tick (§4) |
| 9 `unless` | `u32 from, u32 size, u64 number, u32 ops` | skip next `ops` ops unless `1,2,4,8`-byte value at `from` equals `number` |
| 10 `put` | `u32 to, u32 length, bytes` | write literal bytes to new arena |
| 11 `repeat` | `u32 count, u32 from_stride, u32 to_stride, u32 ops, u32 living` | repeat next `ops` ops `count` times (if `living != 0xFFFFFFFF`, live pool slots only; no nested `repeat`, no `unless` escaping) |
| 12 `hold` | `u32 to, u32 count, u8 size, u8 flags (1 signed, 2 int), u8 kind, u8 0, bytes[size] low, bytes[size] high, str path, str range` | clamp `count` values to `low..=high` |
| 13 `gone` | `u32 from, u32 count, u32 kept, str path, u32 length, bytes` | count discarded non-default elements (`kept = 0` for stopped scripts) |
| 14 `mend` | `u32 to, str path, str says, u32 length, bytes start, u32 length, bytes facts` | reset fields named by broken `facts` to `start` |

Opcode 6 is unused. Only `puckc run` emits `hold`, `gone`, and `mend` (`puck-channel release` refuses them).
Unchanged recomposed worlds keep their existing plan.
Emit derived writes ([`layout.md` §7](layout.md#7-zeroing-and-what-migrations-derive)) and clear handles before `call` (only when layout changes with pending `migrate`).

A plan has the migration from the one that it was composed against, and names it as `before`. A world that slept through
several edits, or that a launch starts from a save of an earlier plan, first brings its state up to today and only then runs.
Each step takes the newest plan on that way with an entry for the arena that the step before left, and runs its migration.
The `begin` of a module that a plan on the way added runs at the end of that step, since the next `migrate` can read what it
wrote. Those of the last plan run in the first tick, as after any switch.

All steps are one switch before one tick. Until then the world does not tick, takes and asks no question, and its ports read
`none`. If a step fails (`NOD34`), or the way ends before today's plan (`PLN10`), or the first tick fails, nothing of it
counts: the save stays as it was, the world stands still as a stopped one, its questions wait, and the log says why. The next
edit tries again. A mended `migrate` reaches such a world only if its plan has an entry for the arena of the save, or for one
on the way that can be reached. A world that ticks when an edit is refused plays on.

A switch of a boot schedule that comes before the first tick, and each switch of a recording, may span several edits too.
They are one switch at that tick, and the world waits before it until the worker has the state.

See [arena reuse](abi.md#6-gates-and-retirement-epochs).
Blocks with `migrate` emit an empty marker entry with `from = SHA-256(tag("puck.migrated.v1") ‖ str block key ‖ UTF-8 migrate tokens)` (space-separated).
The zero-digest entry lists all `begin` ops in block order; predecessor entries list only new instances' `begin` ops.

## 7. What compose refuses

Truncated plan: `PLN01`. Noncanonical bytes: `PLN99`. Invalid code index or cycle: `PLN06`.

## Example of a build key

Module `shape`: hashing `module shape\n` yields `source_hash = 24c6b1e7df1643390664247059f494f0921b6c4baab524f5f2b4c8cb415fef42` (without LF: `f25d659084634b76967f0001ebec680081ab827bb59e51525e979719421219f8`).
With `compiler_id = SHA-256("a compiler")`, target `x86-64-v3+spirv-1.6`, empty options, and no imports: `build_key = 5938c1d554dd2bf2c4d81722c96402d1ece4cb5f8e80515ff1eb6f741f32d4c4`.
