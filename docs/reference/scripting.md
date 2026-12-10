# Deterministic WASM scripting and addon ABI

**Deterministic WASM addon host.** Puck.Scripting loads sandboxed WebAssembly modules and drives
each one once per sim tick, on the sim thread. An addon holds **no ambient authority**: it cannot
enumerate the world, it cannot name a subject it was not told about, and it acts only through
**handles the host mints for it**. Everything it hears and everything it says crosses as fixed-size
32-byte cells in two rings inside its own linear memory—a host→guest **input ring** and a
guest→host **output ring**. Bulk reads write their result records into a guest-provided memory
range and return one completion cell. A module is fully self-contained: it declares zero imports, so it runs
and can be tested in any wasm runtime, not just this host.

Everything is built for **bit-identical replay**: the Wasmtime engine is pinned and configured with
every determinism knob explicit (fuel on, threads/SIMD off, NaN canonicalization on, Cranelift at a
fixed optimization level), no floating point ever crosses the boundary, and a runaway module halts
at a fuel-deterministic point rather than a wall-clock one.

The engine also turns Wasmtime's signal-based traps off, so Wasmtime installs no signal handlers in
the host process. Addons share the World process with its managed code. With Wasmtime's handlers
installed, a hardware fault in that code on a thread that never ran a guest, such as an integer
division fault, runs .NET's exception dispatch on the thread's small alternate signal stack, and
the process aborts with "Stack overflow." With signal-based traps off, Wasmtime checks memory
bounds, division and stack depth explicitly in the code it generates. Traps keep their kinds, and
guest memory accesses each pay an explicit bounds check. The binding has no setter for the option,
so `WasmtimeSignals` sets it on the native config, and `AddonGuestLawTests` holds it with a child
test host that runs a guest and then raises a division fault on other threads.

```text
namespace Puck.Scripting
target     net11.0
deps       Puck.Assets, Puck.Maths + Wasmtime (exact pin in Puck.Scripting.csproj)
```

Deliberately **no** `Puck.Commands` or `Puck.Input` reference—this is the neutral core of
[capability channels](../game/design.md)' assembly split. The ABI owns its own
verdict, subject-kind, channel-kind, cell-kind, and channel-value-shape sets, and its own
capability-mask bits, all defined independently of any consumer enum. A channel act carries no
phase: it is per-tick and declarative, and the two low verb bits are required-zero. The World-lane vocabulary seam (`WorldAddonChannelResolver`'s world-document channel
table) lives in `Puck.World.Addons`, over `Puck.World.Schema`'s `WorldChannelTable`; authority
decisions live in `Puck.World.Server`. `Puck.World.Addons`' `AddonSimulationPump` owns the
vocabulary layer between the core's structural decode and the World's authority checks.

The `Wasmtime` package version **is** the native engine version, and fuel accounting is
Cranelift-codegen-dependent (basic-block granularity, upstream #4109). The pin is exact on purpose:
a silent bump can shift the fuel-exhaustion tick and break stored replays. Bumping it is a
deliberate, re-gated change—never an incidental restore. This is the repo's first
native-runtime-bearing NuGet dependency; the verified path is framework-dependent
`dotnet run -c Release`, and there is no self-contained/AOT story today.

**This reference is the single home of the addon ABI contract.** The guest-side workspace
([`wasm/README.md`](../../wasm/README.md)) covers authoring a module in Rust and links here for the
wire; it does not restate any of the tables below. A guest can also be written by hand as WebAssembly text against
these tables: the prior-art debug world's addons ([experimental/debug-world/addons.md](../../experimental/debug-world/addons.md)) are, and need no
toolchain beyond the engine.

## Key features

- *No ambient authority:* an addon cannot enumerate the world or name a subject it was not told
  about; every action crosses through a handle the host mints for it.
- *A fixed-size two-ring cell ABI:* requests and completions use 32-byte cells; bulk pose records
  use a separate bounded range in the guest's own linear memory.
- *Bit-identical replay:* every Wasmtime determinism knob is pinned explicit; no floating point
  crosses the boundary; a runaway module halts at a fuel-deterministic point, never a wall-clock one.
- *Runnable outside this host:* a module declares zero imports, so the same `.wasm` bytes compile,
  run, and can be tested in any wasm runtime.
- *Resolution failure is data, not a fault:* an unrecognized declared channel name decodes to a
  sentinel and crosses as a reported, inert entry—never a mount refusal.

## Quick start

```csharp
using Puck.Assets;
using Puck.Scripting;

using var engine = new ScriptingEngine(options: ScriptingEngineOptions.Deterministic);
var loader = new WasmModuleLoader(engine: engine, assetSource: new FileSystemAssetSource());

using var host = new AddonHost(engine: engine, loader: loader, channelResolver: channelResolver);

host.Add(descriptor: new AddonDescriptor(
    Name: "ghost",
    ModulePath: "addons/ghost.wasm",
    ModuleHash: null,      // or a pinned content hash to refuse a silent module change
    FuelPerTick: null,     // or an override; null uses the engine's DefaultFuelPerTick
    Enabled: true
));

// Each sim tick, the consumer's pump writes the input ring (Tick, then Observations, then
// Answers), calls the addon forward, and decodes the returned output-cell count. See "One tick"
// below for the exact ordering.
```

`channelResolver` is the caller's `IAddonChannelResolver`—in this repository, `Puck.World.Addons`'
`WorldAddonChannelResolver` constructed over the boot world document's compiled channel table.

---

## Core types

| Type | Kind | Role |
|------|------|------|
| `AddonAbi` | `static class` | The contract: cell layouts, export names, pinned budgets, the request/observation verb vocabularies, the input-verb packing. |
| `AddonAbiRustPort` | `static class` | Emits the generated Rust mirror of every closed set and layout constant below, read from the live types by reflection (the `puck wasm-stdlib` verb). |
| `ScriptingEngineOptions` | `readonly record struct` | The pinned deterministic config values (`Deterministic` preset). |
| `ScriptingEngine` | `sealed class` | Owns the one configured `Wasmtime.Engine`; asserts the pinned version. |
| `WasmModuleLoader` | `sealed class` | Path → bytes (`IAssetSource`) → `\0asm`/WAT (converted to binary) → hash → declarations read from the binary → LRU of compiled `Module` beside its memory declarations. |
| `ScriptingModuleInfo` | `sealed record` | The immutable load result: path, content hash, byte length, compiled module, and every linear memory the binary declares. |
| `AddonModuleValidator` | `static class` | Static export-shape and zero-import check against the ABI before instantiation. |
| `AddonDescriptor` | `readonly record struct` | A neutral mount request (keeps the consumer's document model out of the deps). |
| `AddonChannelKind` | `enum : byte` | The channel kind wire values: `Input`/`Request`/`Response`. |
| `AddonChannelDescriptor` / `AddonChannelTableReader` | `readonly record struct` / `static` | One decoded 16-byte descriptor; the structural table decoder. |
| `AddonOutCellKind` / `AddonOutCell` / `AddonOutCellReader` | `enum : byte` / `readonly record struct` / `static` | The guest→host cell: `Act` or `Ask`, decoded structurally, whole-batch-or-nothing. |
| `AddonInCellKind` / `AddonInCell` / `AddonInCellWriter` | `enum : byte` / `readonly record struct` / `static` | The host→guest cell: `Tick`, `Answer`, or `Observation`, and its single serializer. |
| `AddonVerdict` / `AddonVerdicts` | `enum : byte` / `static` | The authorization outcome carried on an `Answer`, and the pinned allowed/denied predicate. |
| `AddonSubjectKind` | `enum : byte` | What an `Ask` may name. `Body` and `Section` are admitted today. |
| `AddonCapabilityMask` | `static class` | The capability bits an `Ask` requests, defined independently of `WorldCapability` ordinals. |
| `IAddonChannelResolver` | `interface` | The injected channel-name resolution seam: `TryResolve` for (ordinal, shape). Resolution failure is never a mount fault. |
| `AddonChannelBinding` / `AddonChannelValueShape` | `readonly record struct` / `enum` | One resolved declared-channel entry (or an unresolved sentinel); the three scalar shapes (`Bipolar`/`Binary`/`Unipolar`). |
| `AddonChannelNameTableReader` | `static class` | The desync-proof, VARIABLE-stride reader for the packed length-prefixed channel-name table. |
| `AddonInstance` | `sealed class` | One `Store`+`Instance` per addon; sticky fault; single-threaded; owns the decode buffers. |
| `AddonHost` | `sealed class` | Composes engine+loader; owns the instance set keyed by name; the object consumers pump. |
| `AddonTickResult` / `AddonTickStatus` / `AddonFault` / `AddonFaultKind` / `AddonState` | records/enums | The per-tick outcome and lifecycle/fault vocabulary. |

---

## The addon ABI

A module agrees on a **byte contract**, not a function-call ABI. Every multi-byte value is
little-endian; every fixed-point value is `FixedQ4816` raw `i64` bits (`One = 0x1_0000`). No
`f32`/`f64` appears anywhere, in either direction.

`AddonAbi.AbiVersion` is the ABI's version. There is one addon ABI; this host speaks exactly that
version, and a guest reporting any other value faults `AbiMismatch` loudly at mount and never ticks,
naming both. A breaking change to the cell/export shape raises the version and rebuilds the
source-backed guests. Adding request verbs is prefix growth: existing guests retain their declared
verb counts and mount unchanged. `puck wasm-stdlib` regenerates the Rust constants after either kind
of change; `puck wasm build` rebuilds guests when their source or ABI shape changes.

### Guest exports

Memory plus nine functions—eight required, `puck_init` optional. Region pointers and capacities
are nullary getters called once at mount and cached. **Batch lengths are call values, never
framing in guest memory**: the host tells the guest how many cells it wrote, and the guest tells the
host how many it wrote back.

| Export | Signature | Required | Meaning |
|--------|-----------|----------|---------|
| `memory` | memory | yes | The guest linear memory the host reads and writes. |
| `puck_abi_version` | `() -> i32` | yes | Returns `AddonAbi.AbiVersion`. Exact match or `AbiMismatch`. |
| `puck_out_ptr` | `() -> i32` | yes | Byte offset of the guest→host output ring. |
| `puck_out_cap` | `() -> i32` | yes | Output ring capacity in cells, `0..=MaxOutCells`. |
| `puck_in_ptr` | `() -> i32` | yes | Byte offset of the host→guest input ring. |
| `puck_in_cap` | `() -> i32` | yes | Input ring capacity in cells, `1..=MaxInCells`. Also the host's per-batch budget. |
| `puck_channels_ptr` | `() -> i32` | yes | Byte offset of the channel descriptor table. May populate the table on call—the host always calls it before reading. |
| `puck_channels_count` | `() -> i32` | yes | Declared channel count, `1..=MaxChannels`. |
| `puck_on_tick` | `(i32) -> i32` | yes | Argument: input cells the host wrote this tick. Return: output cells the guest wrote. |
| `puck_init` | `() -> ()` | optional | Called once at the end of mount, before the first tick. |

`AddonModuleValidator` checks each signature statically, before instantiation, and refuses any
module declaring an import of any shape. That refusal is what keeps a module runnable in any wasm
runtime rather than only inside this host.

### Mount, in contract terms

Mount is ordered, and a failure at any step refuses the **whole** mount—the guest does not tick,
and it does not half-exist. What a guest may rely on, stated as the guarantees rather than the
implementation:

| Step | Guarantee a guest can rely on |
|---|---|
| 1 | The manifest row is read. |
| 2 | Module bytes are loaded and the declared content hash verified. Hash verification precedes descriptor decode, so the pin covers everything the mount consumes—including the descriptor table, which is read out of guest memory. |
| 3 | The module is validated: zero imports, every required export present with its exact signature. |
| 4 | The module is instantiated. `puck_init` is **not** called yet. |
| 5 | `puck_channels_ptr`/`puck_channels_count` are called and the **descriptor table is decoded**—before `puck_init`, so a guest may populate the table inside the getter. A kind byte outside `{1, 2, 3}` refuses the mount as an undefined channel kind. |
| 6 | The capability mask is **attenuated**: effective = requested ∧ granted. |
| 7 | **Quota is reserved in full**—both rings and the descriptor/verb tables—never allocated on demand. A mount that cannot reserve fails deterministically. |
| 8 | The disclosure report is emitted host-side: granted, withheld, and held-but-unrequested. |
| 9 | `puck_init` is called. Mask attenuated, quota reserved—both already true. |
| 10 | The addon is admitted to the tick set. |

**`puck_init` never emits.** The host zeroes the output ring before *every* tick, the first one
included, so cells written during `puck_init` are erased before anything could read them. Guest
output crosses only as a `puck_on_tick` return value. Emitting from init is a silent no-op by
design; init is for setting up guest state.

### One tick

```mermaid
sequenceDiagram
    participant H as Host (sim thread)
    participant I as Input ring
    participant G as Guest
    participant O as Output ring

    H->>O: zero every cell
    H->>I: Tick cell, then Observations, then Answers to LAST tick
    H->>G: puck_on_tick(inputCount)
    G->>I: read cells [0, inputCount)
    G->>O: write Act / Ask cells
    G-->>H: outputCount
    H->>O: decode cells [0, outputCount) — structure, then vocabulary
    Note over H,O: a malformed cell refuses the WHOLE batch and faults the instance
    H->>H: authoritative step — apply or refuse each record against the live grant table
    H->>H: stage each verdict as an Answer cell for the NEXT batch
```

Nothing is circular. Each tick the output batch is cells `[0, returned count)` and the input batch
is cells `[0, passed count)`; **cell order within a batch is a fact**, not an implementation detail.

---

## Cell layouts

### Output cell—guest → host, 32 bytes

| Offset | Width | Field |
|---|---|---|
| 0 | `u8` | `Kind`—`1 = Act`, `2 = Ask`; `0` invalid |
| 1 | `u8` | `Channel`—descriptor index into the guest's declared table |
| 2 | `u16` | `HandleIndex` |
| 4 | `u16` | `HandleGeneration` |
| 6 | `u16` | `Verb` |
| 8 | `i64` | `A` |
| 16 | `i64` | `B` |
| 24 | `i64` | `C` |

No reserved padding—every byte is load-bearing. A guest never names a capability on an `Act`: the
capability an act requires is derived host-side from its `(channel, verb)`. On an `Ask`, the handle
fields are unused and must be zero.

### Input cell—host → guest, 32 bytes

| Offset | Width | Field |
|---|---|---|
| 0 | `u8` | `Kind`—`1 = Tick`, `2 = Answer`, `3 = Observation`; `0` invalid |
| 1 | `u8` | `Channel` |
| 2 | `u16` | `Ordinal`—on an `Answer`, which output cell of the guest's previous batch it answers |
| 4 | `u16` | `HandleIndex` |
| 6 | `u16` | `HandleGeneration` |
| 8 | `u8` | `Verdict`—an `AddonVerdict` wire value; zero on kinds carrying none |
| 9 | `u8` | `Verb` |
| 10 | `u16` | reserved, must be zero |
| 12 | `u32` | reserved, must be zero |
| 16 | `i64` | `A` |
| 24 | `i64` | `B` |

### Channel descriptor—16 bytes, decoded once at mount

| Offset | Width | Field | Rule |
|---|---|---|---|
| 0 | `u8` | `Kind` | An `AddonChannelKind` wire value. `0` invalid. Duplicate kinds refuse the mount. |
| 1 | `u8` | reserved | Must be zero. |
| 2 | `u16` | `VerbCount` | Per-kind rules below. |
| 4 | `u32` | `VerbTablePtr` | Byte offset of the channel's verb table; `0` when the kind carries none. |
| 8 | `u64` | reserved | Must be zero. |

---

## Channels

| Kind | Value | Served today |
|---|---|---|
| `Input` | 1 | yes |
| `Request` | 2 | yes |
| `Response` | 3 | yes |

A descriptor naming any other byte refuses the mount as an undefined channel kind, through the
ordinary decode check.

A guest declares any subset of these kinds, at least one descriptor, with two structural
pairing rules:

- **`Request` without `Response`, or `Response` without `Request`, refuses the mount**—the pair is
  one facility.
- **Declaring an `Input` channel requires declaring the `Request`+`Response` pair.** Disclosures
  ride the response channel, so an `Input`-only addon could never learn a handle to drive through:
  it would be provably inert. The mount refuses it, naming the rule.

### Per-kind rules

| Kind | `VerbTablePtr` | `VerbCount` | Notes |
|---|---|---|---|
| `Input` | the guest's declared **channel-name table** | rows in that table, `≤ MaxChannelNames` (64) | Each row is a `u8` length (`1..=MaxChannelNameBytes`) followed by that many UTF-8 bytes, packed with NO padding—entries are variable-length, unlike every other fixed-stride region in this ABI. |
| `Request` | must be `0` | `1` to `RequestVerbs.Count` | The vocabulary is a closed numeric set owned by the ABI; decode-valid `Act` verbs are `[0, VerbCount)`. |
| `Response` | must be `0` | must be `0` | Host-written only; the guest never emits on it. |

The `Input` channel's verb table is decoded by `AddonChannelNameTableReader` against the injected
`IAddonChannelResolver`. It rejects an entry, in order, for: a length outside
`[1, MaxChannelNameBytes]`; a table truncated before the declared length; invalid UTF-8; or a name
duplicating an earlier entry. **Resolution failure—a well-formed name the host's table does not
recognize—is deliberately NOT one of those rejections.** It is report-and-inert: the entry still
decodes, carrying a sentinel (see `AddonChannelBinding`), the host names it once at mount, and any
act naming it later answers `AddonVerdict.AttenuatedToEmpty` rather than faulting the instance. This
is the opposite posture from the source-id vocabulary this table replaced, which refused the whole
mount on an unrecognized declaration.

---

## The two-ring batch protocol

### Order pins

The host writes each batch in exactly this order:

1. **Exactly one `Tick` cell, always first.** `A` carries the engine tick as a `u64` bit pattern;
   every other field except `Kind` is reserved-must-be-zero.
2. **`Observation` cells**—host-pushed disclosures, in handle-table projection order.
3. **`Answer` cells**—ascending by `(Ordinal, part)`.

A multi-part answer arrives **whole, inside one batch, its parts contiguous and ascending**, so a
guest's part-assembly state is per-batch by construction. Carrying a half-assembled answer across
ticks is a bug, not resilience.

### Budget, and starvation

The host writes at most `puck_in_cap` cells per batch. When the next answer's part count would
overflow that budget, **that answer group and every later one drop with no cell at all**, reported
host-side once per addon. The ring quota counts **cells**, not requests.

**Starvation is not denial.** A request whose ordinal never comes back in the next batch was starved
by the budget: it is retryable, and retrying is the correct response. A refusal is a cell that says
so. A guest that treats silence as a denial will stop asking for something it was never refused.

### Malformation faults; authority denials answer

These two postures are deliberately opposite, and confusing them is the mistake worth naming:

| Situation | Posture |
|---|---|
| A malformed cell—structural (bad `Kind`, out-of-range `Channel`, nonzero reserved field) **or** vocabulary (undeclared channel ordinal, out-of-domain payload, an `Ask` with a nonzero handle) | The **whole batch is refused** and the instance enters the sticky fault state. Reported host-side once per episode. No answers are produced for a malformed batch. |
| An authority denial—no grant, a stale handle, an attenuated-to-empty mask, a beaten reservation, an exhausted quota | **One `Answer` cell** carrying the verdict, zero payload, `Verb = 0`. Refusal is data the guest reads, never a fault. |

A guest's emissions must be exactly right. Refusal, by contrast, is a normal outcome—the whole
point of a verdict set richer than a boolean is that a guest can tell *why* it was refused and react
differently to "you never had this" than to "this was withdrawn".

**An allowed `Act` produces nothing.** Silence is the positive signal.

**Delivery is uniform.** Refusal answers for input-channel acts are generated at the application
point, after the drain, and arrive in the **next** tick's batch—exactly like query answers. There
is no same-tick refusal to wait for: emit, remember the ordinal, read the verdict next tick.

Handle pairs are validated at **application** against the live table, never at decode. A revoked
handle therefore fails on its very next use with `StaleHandle` rather than quietly addressing
whoever now occupies the slot.

---

## Wire value sets

Each set is pinned independently of any consumer enum, and each is mirrored into the guest-side Rust
by `AddonAbiRustPort` so the two languages cannot drift.

### Cell kinds

| Set | Values |
|---|---|
| `AddonOutCellKind` | `Act = 1`, `Ask = 2` |
| `AddonInCellKind` | `Tick = 1`, `Answer = 2`, `Observation = 3` |

**Discriminants are 1-based with `0` invalid; ordinals are 0-based.** A discriminant is an
enumerated wire-value set where a zeroed cell must read as malformed—cell `Kind`, `ChannelKind`,
`SubjectKind`. An ordinal is a dense index—verbs, answer parts, channel indices, batch ordinals.
The malformed-zero guard lives at `Kind` and only at `Kind`, because verb `0` is already legal on
the input channel: `(ordinal 0 << 2) | Started` is zero.

### `AddonVerdict : byte`

| Value | Name | Meaning |
|---|---|---|
| 0 | `None` | The kind carries no verdict (`Tick`, `Observation`). |
| 1 | `HeldConcrete` | Allowed—a grant row names the subject itself. |
| 2 | `HeldWildcard` | Allowed—the wildcard row covers it. |
| 3 | `HeldAsReserver` | Allowed—the caller is the exclusive reserver. |
| 4 | `NoHold` | Denied—no row, no wildcard. |
| 5 | `BeatenByReserver` | Denied—another principal exclusively reserves it. |
| 6 | `AttenuatedToEmpty` | Denied—requested ∧ granted is empty. |
| 7 | `NoSuchSubject` | Denied—the named subject does not exist. |
| 8 | `QuotaExhausted` | Denied—a host-enforced budget refused this record. The dimension is deliberately unspecified: one value, one guest reaction—back off. |
| 9 | `StaleHandle` | Denied—the handle's generation no longer matches. Distinct from `NoHold` on purpose: withdrawn and never-granted are different states. |
| 10 | `Applied` | A `SubmitMutation` applied: the mutation composed, revalidated and swapped into the live document. |
| 11 | `MalformedPayload` | A `SubmitMutation` payload that is out of guest memory or does not decode as its kind. |
| 12 | `PayloadTooLarge` | A `SubmitMutation` payload past `MaxMutationPayloadBytes`, refused before a byte is read. |
| 13 | `Rejected` | A `SubmitMutation` the document pipeline refused at apply (an unknown reference, a capacity ceiling). |

The allowed predicate is pinned: **`1..=3` allowed, everything else not** (`AddonVerdicts.IsAllowed`,
generated beside the values in both languages). The set grows as data—a new denial reason is not a
break—so a guest that meets an unrecognized verdict byte must skip the cell, never read it
optimistically as allowed.

### `AddonSubjectKind : byte`—an `Ask`'s `Verb`

The decode-valid set is `{1, 3}`: `Body = 1` (pairs with the `Drive`/`Observe` mask bits) and
`Section = 3` (pairs with `Mutate` alone—the addon mutation seam's own handle shape). `Screen = 2`
and `Profile = 4` are declared but not admitted. **No wildcard ordinal exists**—the wire has no spelling for asking for one.

### `AddonCapabilityMask`—an `Ask`'s `B` lane, `u64`

| Bit | Name | Guest-maskable today |
|---|---|---|
| `1` | `Drive` | yes |
| `2` | `Observe` | yes |
| `4` | `Control` | no |
| `8` | `Mutate` | with a `Section` subject only |
| `16` | `Edit` | no |
| `0x1F` | `All` | host-side attenuation arithmetic only—never valid **on** an `Ask` |

Defined independently of `WorldCapability` ordinals. **An `Ask`'s mask must have exactly one bit
set**—one capability, one handle, one answer.

---

## Verb vocabularies

### `Input` channel—`Act` cells

An input-channel act's verb packs the declared channel ordinal with two REQUIRED-ZERO low bits; an
act carries no phase:

```text
Verb = (declaredOrdinal << AddonAbi.InputVerbReservedBits)
```

A nonzero low bit is a protocol fault, not a discriminant to decode: contribution semantics are
per-tick declarative, so there is nothing left for those bits to carry. Decode checks the declared
ordinal against the guest's own declared table count.

`HandleIndex`/`HandleGeneration` carry the **Drive handle** the act drives through. There is no
ambient slot routing: the handle *is* the lane.

Payload domain, enforced by the sealed writer against the HOST table's shape (never anything the
guest declared)—`B` and `C` are always required-zero on every channel act:

| Shape | `A` | `B` | `C` |
|---|---|---|---|
| `Bipolar` | `\|A\| ≤ One` | `0` | `0` |
| `Binary` | exactly `0` or `One`—a **fixed-point literal**, never the integer `1` | `0` | `0` |
| `Unipolar` | `0 ≤ A ≤ One` | `0` | `0` |

**Unresolvable declared names are report-and-inert, never a mount fault.** A guest may declare any
name; the host resolves it once at handshake against the boot world document's compiled channel
table (`WorldAddonChannelResolver`, constructed over `WorldChannelTable`) and caches the outcome. A
name the host table lacks decodes to a sentinel: the mount still succeeds, one host console line at
mount names every such declaration, and an act naming that ordinal answers
`AddonVerdict.AttenuatedToEmpty`—the same verdict an unrequested subject gets—rather than
faulting the instance.

A resolved name lands on its row's document-order ordinal in the world's `channels` section,
counting from `0`. A row that claims a `ChannelRole` also resolves that role to its ordinal, which
is how the motion model finds the channel it reads (`RoleChannelOrdinals`); a row that claims no
role is a composition channel, and a kit's own `Actions` binding decides what it does. The
standard's inputs (`worlds/standard/inputs.puck`), which every world seating the standard player
imports, declare these channels among others, each at its own row's ordinal:

| Channel | Shape | What the host does with `A` |
|---|---|---|
| `forward` | `Bipolar` | Drives the `MoveAdvance` role, in the body's heading frame. |
| `strafe` | `Bipolar` | Drives the `MoveStrafe` role, in the body's heading frame. |
| `turn` | `Bipolar` | Drives the `Turn` role, with no host-side sign flip: the channel's convention is the wire convention. |
| `faceX` | `Bipolar` | Drives the `FaceX` role. |
| `faceZ` | `Bipolar` | Drives the `FaceZ` role. |
| `faceY` | `Bipolar` | Drives the `FaceY` role. |
| `jump` | `Binary` | A composition channel the seat's kit binds; pressed when `A == One` this tick. |
| `rise` | `Bipolar` | Drives the `MoveUp` role. |

A different world document declares a different table—same resolver class, a different
`WorldChannelTable` constructor argument.

**Every channel is per-tick and declarative, uniformly—analog and digital alike.** The host holds
NO lane state between ticks on any channel: an addon that stops emitting an act on a channel simply
stops contributing on it, the same tick, exactly like a seat's own analog-clear behavior. There is
no sticky press/release pair: a "held" digital control is re-emitted every tick it should read held.

**Two acts naming the same DECLARED ordinal in one batch is a protocol fault, not a "later wins"
overwrite.** Under the per-tick declarative model a second act would leave ambiguous which one
declares the channel this tick, so `AddonSimulationPump` refuses the whole batch—the same posture
as any other malformed record—the moment a declared ordinal repeats.

### `Request` channel—query `Act`s through a handle

| Verb | Name | Args | Answer |
|---|---|---|---|
| 0 | `BodyPose` | none (`A = B = C = 0`) | **4 parts**: `(posX, posY)`, `(posZ, 0)`, `(quatX, quatY)`, `(quatZ, quatW)`—all `FixedQ4816` raw bits |
| 1 | `SubmitMutation` | through a **Mutate** handle over a document SECTION (never Observe/Body): `A` = the declared `WorldMutation` kind ordinal (`0..127`, `MutationKindAttribute.Ordinal`), `B` = an UNSIGNED guest-memory pointer, `C` = an UNSIGNED byte length (both cross the ABI as signed `i64` lanes reinterpreted) | **1 cell**: `AddonVerdict.Applied` or a refusal (`AttenuatedToEmpty`/`QuotaExhausted`/`StaleHandle`/`NoHold`/`BeatenByReserver`/`MalformedPayload`/`PayloadTooLarge`/`Rejected`) |
| 2 | `Designate` | through a **Drive** handle over the source BODY: `A` = target body index, `B` = authored target-register index, `C = 0`; the target must also be requested and held through **Observe** | **1 cell**: `AddonVerdict.Applied` or a refusal |
| 3 | `BodyKinematics` | through an **Observe/Body** handle; `A = B = C = 0` | **2 parts**: `(height, vertical world velocity)` in Q48.16 raw bits; `(body facts, contact flags)` where contact bit 0 is grounded and bit 1 is an obstruction witness |
| 4 | `ReadStateCell` | through an **Observe/State** handle; `A/B` = unsigned UTF-8 key pointer/length (128 bytes maximum), `C = 0` | **1 cell**: numeric raw value in `A`, `CellKind` ordinal in `B`; missing, text and vector cells answer `NoSuchSubject` |
| 5 | `Log` | zero handle fields; `A/B` = unsigned UTF-8 pointer/length (2048 bytes maximum), `C = 0` | **1 cell**: `Applied` or a refusal; at most eight lines per guest per tick, attributed as `[addon.log] <name>: <text>` in `host.log` |
| 6 | `ReadStateText` | Observe/State; A/B name a UTF-8 key, C is a byte offset (0–4096) | One cell: two packed little-endian lanes holding 16 UTF-8 bytes, zero padded after the text |
| 7 | `MachineRead` | Observe/Screen; A is a bus address, B is 1–8 bytes, C=0 | One cell: packed little-endian bytes in A, native frame index in B (-1 if unsupported) |
| 8 | `MachineHash` | Observe/Screen; A is a bus address, B is 1–262144 bytes, C=0 | One cell: the 64-bit `ProbeHash` of the bytes in A, native frame index in B |
| 9 | `MachineSnapshot` | Control/Screen; A=0 capture, 1 restore, 2 release; B=C=0 | One cell: Applied or refusal, checkpoint byte length in A |
| 10 | `Engage` | Drive/Body; A is a screen index or -1 to dissolve; B=C=0 | One cell: Applied or refusal; the manifest must request Control on every affected screen (a narrowing, not authority); the authority is the Drive grant over the body, the engage policy, and the engage check over each target |
| 11 | `MachineOperation` | Control/Screen; A/B name a UTF-8 JSON envelope up to 2048 bytes, C=0 | One cell: provider status in A; Applied or refusal; the manifest must request Control on the named machine (a narrowing, not authority); the authority is the granted Control on the screen and on the machine instance, which the server checks when it applies the operation |
| 12 | `MachineStatus` | Observe/Screen; A=B=C=0 | One cell: runtime status in A, completed steps in B |
| 13 | `BodyPoses` | zero handle fields; A points to packed Observe handles (`u16 index, u16 generation`), B is their count (1–4096), C points to B writable 64-byte records | One cell: `Applied`, record count in A, settled tick in B; each bulk record carries its own authority verdict |
| 14 | `BindStateCell` | zero handle fields; A points to a cell declaration table, B is its count (1–4096), C=0 | One cell: `Applied` and the table generation in `HandleGeneration` |
| 15 | `WriteStateCell` | cell table ordinal and generation in the handle fields; A is the raw operand, B=0 Set or 1 Add, C=0 | One cell: `Applied` or refusal |
| 16 | `WriteStateText` | cell table ordinal and generation in the handle fields; A/B name strict UTF-8 text, C=0 | One cell: `Applied` or refusal |

A cell declaration occupies 16 little-endian bytes: row-name pointer `u32` at 0, key-name pointer `u32` at 4,
row-name byte length `u16` at 8, key-name byte length `u16` at 10, and four reserved zero bytes.
Names are copied once, bounded to 244 and 128 bytes. A successful table replacement advances its generation;
old handles refuse. The first table has generation 1. A guest can bind and write in that batch's order.

Writes run before rules, directly in the arena under a journal scope. They require the manifest's
`Edit/state:<name>` request, the live grant, its `writes:Set|Add` mask and an explicit edit dispatch budget.
Each write costs 64 host fuel; text also pays the ordinary UTF-8 charge and the arena's text limit.
Binding costs 128 host fuel per declaration plus the UTF-8 reads. Names resolve on first use and after an arena
replacement; every write still checks the live grant. Handles name existing cells. Adding rows or changing their
shape uses `SubmitMutation`.

Plain cell values travel to local mirrors in snapshots, without replacing the authored document each tick.
Rules read the arena immediately. Console reads, exports, checkpoints and document edits materialize immutable
rows when needed. A row consumed by a document value keeps its validation and full publication path.
An absent mask admits Set and Add. Missing cells, generated or host-owned rows and rule-owned verdict rows refuse.
Names resolve again after an arena replacement. The published state, exports and checkpoints include these values;
receipt-pinned replay derives the writes again. They submit no document mutation or narration.
The JSON mutation door remains for declaration changes and other document edits.

`BodyPoses` reads an observed set in the caller's order, including every observed body when the
guest supplies all its Observe handles. The host copies the entire handle array before writing
results, so input and output ranges may overlap. Each little-endian 64-byte record contains:

| Offset | Value |
|---|---|
| 0 | `i32` body index, or -1 on refusal |
| 4 | `u8 AddonVerdict`; bytes 5–7 are zero |
| 8, 16, 24 | position X, Y, Z as Q48.16 raw `i64` |
| 32, 40, 48, 56 | quaternion X, Y, Z, W as Q48.16 raw `i64` |

Each handle passes live resolution, manifest, grant and per-body Observe budget checks before a
pose is read. Denied records contain no pose data (all seven lanes are zero). Duplicate handles
spend the same per-body budget as `BodyPose` and `BodyKinematics`; batching never increases that
budget. A malformed count, nonzero outer handle or invalid memory range answers `MalformedPayload`
and writes no result. Host fuel is charged before work: 128 per request plus 132 per record
(handle copy, result write and authority/pose read). Exhaustion faults the mount without publishing
a partial result. Invalid destination ranges can still spend read budgets.

The host writes the records at the ordinary post-population read point; the completion arrives in
the next tick's input batch. Guests consume records only after the matching completion, reserve
the destination until then, and keep it separate from their rings and other pending results.
Only the completion uses the input ring budget, so 45 poses take one cell rather than 180.
Completion starvation follows the ordinary retryable ring policy; it does not make unwitnessed
bytes a successful response. Replay recomputes the same bounded copies, checks and records under
the guest's pinned receipt; it needs no new recorded ingress or host import.

Orientation is the body's canonical `FixedQuaternion`, never a yaw scalar; any derived heading
projection is the guest's own work. Every `BodyPose` part cell carries the response channel in
`Channel`, the **same** allowed verdict repeated on all four parts, and `HandleIndex =
HandleGeneration = 0`—a pose grants no handle. Multi-cell *requests* do not exist beyond
the answer parts named above; verbs grow later as data behind the declared range—prefix growth only, so
a module declaring fewer verbs (built against an older ABI) mounts unchanged.

`SubmitMutation` is decoded and dispatch-gated at DECODE time (the same `TickAddons` call the pump
just validated the batch in—never at the drain point `BodyPose`/`Ask` use), through the
six-stage addon mutation dispatch door (`Addons.WorldAddonRuntime.ResolveMutations`): manifest,
grant ∧ the deciding row's verb mask (`Puck.World.Protocol.WorldGrant.KindMask`), the per-`(addon,
section)` dispatch budget (spent BEFORE decode—a malformed payload still costs it), the reserved
answer cell (bookkeeping only—the handshake's `outCap <= inCap-1` relation proves it cannot
fail), pointer safety (an immediate host-side copy, bounded by `AddonAbi.MaxMutationPayloadBytes`/
`MaxMutationBytesPerTickPerAddon`/`MaxMutationBytesPerTickAllAddons`), then a per-kind hand-walked
`JsonDocument` decode, except a placement face, which reads through the document's own contract
with repeated keys refused, so an addon face carries the same members a document face does. A cleared act enqueues the mutation; it applies the
SAME Step, before intents, through the identical path a console-submitted mutation runs. The
verdict is staged into the guest's NEXT batch regardless of when it was decided.

### `Ask`—rides the `Request` channel

`Verb` = the subject kind (`Body` pairs with the `Drive`/`Observe` mask bits;
`State` with `Observe`; `Screen` with `Observe`/`Control`; `Section` with `Mutate` alone), `B` = the capability mask, handle
fields zero. `A`/`C` are shaped PER SUBJECT KIND, never uniformly:

| Subject | `A` | `C` |
|---|---|---|
| `Body` | the body's 0-based entity index | `0` (required) |
| `Screen` (wire kind 2, Observe or Control) | the screen index | `0` (required) |
| `State` (wire kind 5, Observe only) | unsigned UTF-8 pointer to the exact authored state row name | unsigned name byte length, bounded by `AddonAbi.MaxSectionNameBytes` |
| `Section` | an UNSIGNED guest-memory pointer to the section's declared NAME's UTF-8 bytes (reinterpreted from the signed `i64` lane, the same convention `SubmitMutation`'s `B` lane uses for a payload) | the name's UNSIGNED UTF-8 byte length (reinterpreted; bounded by `AddonAbi.MaxSectionNameBytes`) |

**`Section` is NAME-KEYED, never ordinal-keyed.** A guest names its section by TEXT (a
`Puck.World.Protocol.WorldSection` member, matched case-insensitively—`Outputs::ask_section` in
`puck-stdlib`, never a sibling ordinal-taking method), and the host resolves the name against the
live `WorldSection` vocabulary at `Addons.WorldAddonRuntime.ResolveAsks`—the pointer/length copy
mirrors `SubmitMutation`'s own pointer-safety stage (a length ceiling before any byte is read, then
an immediate `AddonInstance.TryCopyMemory` copy). This closes a drift class a prior generation of
addons hit: a guest that baked `WorldSection`'s declaration-order ORDINAL as a literal constant kept
compiling and mounting after a host-side renumbering moved that ordinal onto a DIFFERENT, still
-defined member—the guest silently asked over the wrong section with no fault, no refusal. Naming
the section by text leaves no ordinal for a future renumbering to strand, and an unresolvable name
refuses `AddonVerdict.NoSuchSubject` BY NAME (quoted in the host's console line) rather than minting
authority over an unintended member. Unlike `Body`'s liveness check below, an unresolvable `Section`
name refuses BEFORE the manifest gate—the `WorldSection` vocabulary is a fixed, public set, so
there is no body-enumeration-style oracle to protect by deferring the refusal. `Body` keeps the
plain-ordinal shape: a population index is a live table position, not a renumberable enum.

The answer is **one** cell: the verdict, and—when allowed—the minted handle in
`HandleIndex`/`HandleGeneration`, with `Verb = 0` and `A = B = 0`. The host mints by requested
subject; the guest never names a table position. A document section has no liveness state to check
(unlike a body)—only the manifest/grant gates apply.

Asks and `BodyPose` queries drain at the pinned drain point, after the authoritative step of the
tick they were written in, so a verdict reflects the grant table as of that point.
`SubmitMutation` is the one exception—see above.

Screen asks (kind 2) admit Observe or Control and use the ordinary index shape.
Text and numeric state reads share their row's Observe budget. A mount owns at most
one checkpoint of at most 4 MiB; a restore requires the identical runtime incarnation,
so a swap cannot restore a stale machine. Memory and checkpoints drain queued work.
The host charges 128 fuel per new request, one fuel per inspected byte, and 300000
for a checkpoint or provider operation before doing the work; UTF-8 decoding also
charges bytes. All host paths debit the same Wasm store's remaining tick fuel;
exhaustion faults the mount. `world.addons` includes the peak whole-tick spend.

A machine operation envelope is `{operation,payload,contentName?}`. For content.insert,
`contentName` resolves through the machine's ordinary content-folder listing/name matcher
and supplies payload.content.path. Provider schemas, admission, generations and commit
remain host-owned. An addon-derived operation (`addonDerived` on `WorldServer.ApplyMachineOperation`) is
re-derived by its deterministic guest during receipt-pinned replay, including when recording; ordinary
untaped console provider operations still refuse. `content.insert` reads its content folder when the
operation applies, so a re-driven tape diverges if the folder changed.

`State` asks use the same manifest-before-existence and live grant gates as body reads.
`ReadStateCell` spends the row's `Observe` dispatch budget before looking up the key. Reads use
`WorldRecipientView.Discloses` for the addon's live capability; hidden and absent cells both
answer `NoSuchSubject`. Cell binding, bound writes and submitted mutations use the view's
`Admits`: every key in a row the addon cannot read whole answers `NotDisclosed`, before
lookup, grants or capacity. A row's admitted owner can use a private inbox without blind writes.
These additions are prefix growth: the ABI remains 1, smaller request vocabularies still mount,
and receipts still pin each guest's content and fuel. They add no host imports; content operations use the existing host admission and receipt paths.

Host work on the new paths shares the guest's remaining tick fuel. A UTF-8 read costs 32 plus
its byte length, a state read costs another 64, a kinematics read costs 64, and a log attempt
costs another 16. UTF-8 is strict and log control characters become spaces. Cell mutation
payloads (`UpsertStateCell`/`RemoveStateCell`) cost 64 plus bytes before copy/decode, including
malformed payloads. Insufficient remaining fuel faults the mount as `OutOfFuel`; work never overruns the
tick budget. `world.addons` includes those charges in its last-tick and lifetime figures.

### `Observation`—disclosure push

| Verb | Name | Fields |
|---|---|---|
| 0 | `GrantedBody` | `HandleIndex`/`HandleGeneration` = a minted handle; `A` = the capability mask (exactly one bit); `B` = the body index |
| 1, 2 | `EventRegionEnter`, `EventRegionExit` | `A` = the body index; `B` = the region's position among the guest's unique `Observe/region:<name>` requests in manifest order, or -1 for a wildcard-only observation |
| 3, 4 | `EventSeatJoin`, `EventSeatLeave` | `A` = the seat index |
| 5, 6 | `EventCollisionBegin`, `EventCollisionEnd` | `A`, `B` = the two body indices, ascending |
| 7, 8 | `EventRouteEngaged`, `EventRouteDisengaged` | `A` = the source body; `B` = the screen index, or `-(body + 1)` for a body target |
| 9 | `EventMachineMemoryChanged` | `A` = `(screen << 32) \| address`; `B` = the new value |
| 10 | `EventGap` | `A` = the mount's lifetime count of dropped events |
| 11, 12 | `EventLinkEstablished`, `EventLinkDropped` | `A` = the adjacency's position among the guest's unique `Observe/adjacency:<name>` requests in manifest order, or -1 for a wildcard-only observation; `B` = the staleness in ticks on a drop |

Verbs 1 to 12 are world events, delivered only through an `Observe` grant that carries an event budget; they mint no
handle. `AddonAbi.ObservationVerbs` is the authoritative list.

Named event indices follow the first request for each distinct subject, including
requests that currently have no grant. Grant order and document row order do not
renumber them. A region or link observed through `Observe/all` without a named request has
no manifest name to resolve; its index is -1.

The mount report lists concrete granted reach through the same manifest and live-grant
check as event dispatch. A wildcard request is withheld only when it reaches no held
subject; a concrete hold covered by that wildcard is granted reach. Only holds outside
the manifest's reach are reported inert. Dispatch budgets and event budgets still apply
to each delivered act or event.

The host writes one `GrantedBody` cell per `(capability, body)` the addon's principal holds, in
projection order, in the first batch after mount and in the first batch after any grant change that
moved the addon's projection. A grant over `inhabitant:<placement>` projects to the body the
census seats that placement's inhabitant at now, so a census that moves it (a reconcile, a
retirement, a companion going away and coming home) also moves the projection: the guest is told
the new body, or none while the placement has no inhabitant. It is always a **full re-push**; the
newest set is authoritative.

**A batch containing any `GrantedBody` cell carries the COMPLETE authoritative set.** Replace every
previously held handle with exactly this set; a handle absent from it is gone. Sets never split
across batches, so no epoch marker exists. Folding a push into what was already held—rather than
replacing—is how a guest ends up acting through authority the host withdrew.

This is also the guest-side bootstrap. Enumeration is itself a capability, so a guest cannot know a
body index to `Ask` for; the disclosure is the host handing the guest what it was given. `Ask`
remains for re-requests by name.

---

## Budgets and ceilings

| Constant | Value | Note |
|---|---|---|
| `MaxOutCells` | 63 | A guest's declared `puck_out_cap` may not exceed this—one less than `MaxInCells`, see the handshake relation below. |
| `MaxInCells` | 64 | Bounds `Tick` + disclosures + answers per batch. |
| `MaxChannels` | 8 | Three kinds exist; headroom without sprawl. |
| `MaxChannelNames` | 64 | The `Input` channel's `VerbCount` ceiling, and the width of the host's per-channel masks—must never exceed 64. |
| `MaxChannelNameBytes` | 64 | The maximum UTF-8 byte length of one declared channel name. |
| `OutCellBytes` / `InCellBytes` | 32 / 32 | |
| `ChannelDescriptorBytes` | 16 | |
| `DefaultFuelPerTick` | 1 000 000 | |
| `MaxStackBytes` | 512 KiB | |
| `One` | `0x1_0000` | The `FixedQ4816` raw value of `1.0`. |

**Handshake relation:** `puck_in_cap - 1 >= puck_out_cap`, or the mount refuses `BadExport`,
naming the relation. Every refusable act needs a same-tick verdict slot in the guest's OWN declared
input capacity, and a 64-slot input ring leaves 63 answer slots, so `MaxOutCells` is 63 and the
ceiling itself proves the relation is satisfiable.

Simulation quota is the fixed-and-variable regions—both rings, the descriptor table, the
channel-name table—reserved (or, for the variable-length name table, bounds-checked as decoded) in
full at mount. A mount that cannot reserve fails deterministically rather than growing an arena
mid-tick.

---

## Ownership seams

Three layers validate three different things, and keeping them separate is what lets the core stay
consumer-agnostic:

| Layer | Validates | Where |
|---|---|---|
| Core | **Structure**—cell kinds, channel bounds, reserved-must-be-zero, descriptor shape, table pairing, channel-name table shape | `Puck.Scripting` (`AddonOutCellReader`, `AddonChannelTableReader`, `AddonChannelNameTableReader`) |
| Adapter | **Vocabulary**—verb ranges, payload domains, `Ask` rules—through one sealed writer | `Puck.World.Addons` (`AddonSimulationPump`) |
| World | **Authority and the channel table**—grants, wildcards, reservations, attenuation, quota, and what a channel name resolves to | `Puck.World.Server` decides; `Puck.World.Schema` declares the grant vocabulary and `WorldChannelTable` |

The wire enums live in the core. The `GrantVerdict`/`GrantSubjectKind`/`WorldCapability` mappings
(`WorldAddonWire`), and the channel-name table's resolver (`WorldAddonChannelResolver`, the ONE
`IAddonChannelResolver` implementation), live in `Puck.World.Addons`, the one project that sees both
the core's wire enums and the World types; the core cannot name them. Unlike the source vocabulary this replaced, resolution failure here is never a
refusal the adapter or core has to enforce—it is host-reported data, decided entirely by which
table `WorldAddonChannelResolver` is constructed over.

---

## Loading, ticking, faulting

`WasmModuleLoader.Load` reads through the bounded `IAssetSource.Read` contract. Source bytes are
limited to 16 MiB before WAT conversion or binary compilation. The filesystem source checks the
length on its open handle before allocating and detects growth during the read. A custom source
must enforce the same bound while reading; the loader also checks the returned length.

The document's hash pin is checked against those source bytes before conversion, compilation, or
cache lookup. Both the authored integrity pin and compiler cache use the full SHA-256 `ContentPin`,
written `sha256/` followed by 64 lowercase hexadecimal digits. Equal short hashes cannot authorize
or substitute compiled modules. Eviction
removes the cache's reference, without disposing a module still referenced by a live guest.
The authoring compiler's `hash: "auto"` requires the module file to exist: it pins those bytes and
refuses a missing module rather than hashing its pathname. A WebAssembly text module is pinned by its text, the bytes
the loader checks, and its exports and imports are checked when it mounts rather than at compile time.

A leading `\0asm` identifies binary wasm; otherwise `Module.ConvertText` converts WAT to binary.
The binary also has a 16 MiB ceiling. Before native compilation, `WasmModuleDeclarations` reads
imports, memories and tables: imports, extra memories/tables and oversized minima are refused.
The ABI uses one 32-bit memory and at most one ordinary reference table. Explicit table
initializers are not admitted by the declaration reader. The engine disables multi-memory,
memory64, GC heaps and typed function references. These are source and guest-resource limits,
not a proven CPU deadline or workspace bound for one native WAT conversion or compilation.
`AddonModuleLimits.ConcurrentCompilations` admits at most four simultaneous module loads
process-wide, including source reading and conversion; a load over that count refuses
without queueing, and completion or failure releases its slot. Each loader also serializes
its compile-cache access.

World documents additionally admit at most 64 addon rows, 10,000,000 fuel per addon,
100,000,000 fuel per document per tick, 4,096 capability requests and 4,096 memory watches
across all addon rows (`WorldAddonLimits`). Disabled rows count, and a zero fuel declaration
counts as the ABI's 1,000,000 default, so toggling a row cannot bypass admission.

`AddonInstance` never allocates per tick and never desyncs. It zeroes the output ring, writes the
input batch, sets the per-tick fuel budget, calls `puck_on_tick` once with the batch length, derives
`FuelConsumed` as `budget − remaining`, and decodes exactly the returned count of cells into a
**reusable buffer** the consumer reads back synchronously, before the next tick. `AddonTickResult`
deliberately carries no span.

### Fuel and fault contract

- **Fuel, not epochs.** The halt point is a pure function of the instruction stream. Each tick runs
  under `FuelPerTick` (default `1_000_000`); exhaustion traps `OutOfFuel` at a codegen-deterministic
  point.
- **Faults are sticky, terminal, deterministic state.** A trap or a protocol violation drives the
  addon into `Faulted` and it is **skipped every subsequent tick**—no mid-tick retry—until a
  structural row change prepares a fresh instance and store. That resets the module to its
  defined initial state; resubmitting the same row preserves the fault.
- **One `Store`/`Instance` per addon, single sim-tick thread only** (Wasmtime store thread affinity,
  issue #331). `GC.KeepAlive(store)` follows every guest invoke (wasmtime-dotnet finalizer-hazard
  discipline).
- **Store resources:** `AddonModuleLimits` admits one instance, one linear memory of at most
  256 standard pages (16 MiB), and at most one table of 65,536 elements. `Store.SetLimits`
  independently enforces resource counts and growth. Hidden resources count too, so adding
  unexported memories or tables cannot multiply the allowance. Oversized memory minima and extra
  memories are `MemoryLimit` refusals before native compilation. Table/source/binary limit
  violations and malformed declaration sections are named `BadExport` load refusals. A
  `memory.grow` or `table.grow` beyond its ceiling returns -1; the guest faults only if it traps
  on that result. Fuel separately bounds guest execution. These per-guest bounds do not establish
  a whole-process budget across worlds, active guests and retained compiled modules.

| `AddonFaultKind` | Raised by |
|---|---|
| `AbiMismatch` | `puck_abi_version` returned anything but `AddonAbi.AbiVersion`—a stale committed artifact. |
| `BadExport` | A missing or wrong-shaped export, a declared import, an out-of-range region, or a refused descriptor/source table. |
| `DecodeError` | A malformed output batch—structural or vocabulary. |
| `HashMismatch` | Module content does not match the descriptor's declared `moduleHash` pin. |
| `OutOfFuel` | The tick exhausted its fuel budget and trapped deterministically. |
| `StackOverflow` / `MemoryOutOfBounds` / `Unreachable` / `Trap` | Guest traps, classified in that order of specificity. |
| `MemoryLimit` | The guest declares additional memories or a memory minimum beyond 256 standard pages, refused before compilation. |

Every fault is loud and attributed. Detail lines are formatted for the console and keyed by the
addon's **name**, so an operator reading a run log sees which addon failed, why, and what to do:

```text
addon ghost: OutOfFuel — disabled; re-instantiate ghost to retry
```

`AddonHost.Describe()` narrates each addon with a `ContentPetname`
(`Willow-Lantern-Nine  sha256/…  fuel 1000000  ENABLED`).

**Hot reload** is a consumer-level act: re-`Prepare` the same descriptor (a changed content hash
misses the module cache; an unchanged one reuses it) and publish the fresh instance through `Adopt`
—the World server drives this as an addon-row revision change through
`WorldAddonRuntime.TryPrepare`/`Commit` (see [Puck.World.Addons](../../src/Puck.World.Addons/README.md)).
A declared `moduleHash` pin is enforced at every load: a content mismatch loads the instance
straight into a sticky `HashMismatch` fault naming the reason, at boot and re-prepare alike.

---

## Constraints and invariants

- **No floats cross the boundary, ever.** The host pre-quantizes analog values through the exact
  `FixedQ4816.FromDouble` path the sim already uses and ships raw `i64` bits; the guest returns raw
  `i64` bits. Do not hand an `f32` across and re-derive fixed-point guest-side—that reintroduces
  the one non-determinism this ABI exists to remove.
- **Puck.Scripting stays consumer-agnostic.** It stops at a structurally decoded cell. The adapter
  owns vocabulary and the World server owns authority; this project never references a `Puck.World.*` project and
  never maps a channel name to gameplay itself.
- **The channel table is host-owned, and it enters through a seam.** The core validates and resolves
  declared names through the injected `IAddonChannelResolver`, but a resolution MISS is never something the core (or the adapter) refuses; it decodes to
  a sentinel and crosses as data. `Puck.World.Addons`' one implementation, `WorldAddonChannelResolver`, is
  constructed over the boot world document's compiled `WorldChannelTable`; a different world's
  channels section produces a different table through the SAME class, never a second
  `IAddonChannelResolver`.
- **A module imports nothing, ever.** A capability a guest needs arrives through a channel—a
  disclosure, an answer, a declared channel act—never through a host import. A declared import of
  any shape is a load-time refusal, not a negotiation.
- **The readers cannot desync.** Batch lengths are call values, and every region but the channel-name
  table is fixed-stride, so a decode is an indexed loop that cannot slip; the channel-name table is
  the one variable-stride exception (`AddonChannelNameTableReader`), which reports its own consumed
  byte length back rather than assuming `count * stride`. Every reserved-must-be-zero and shape guard
  is checked in order, and any failure is a deterministic refusal naming the cell index (or entry
  index, for the name table)—a stale guest can smuggle no meaning into a reserved field.
- **Never float the Wasmtime version.** Fuel timing is codegen-locked to the exact version
  `Puck.Scripting.csproj` pins. Nothing in the build asserts the loaded assembly's major version,
  so the pin is held by review, not by a gate.
- **Single-threaded, one store per addon.** Do not share a `Store` across threads or reuse one
  across addons; hot-swap a script by `Enable()` (dispose + re-instantiate), not by mutation.

## Verification

There is no dedicated `Puck.Scripting.Tests` project: the ABI is exercised through its consumers,
`tests/Puck.World.Server.Tests` in particular (addon attach/replay/admission law tests). The guest-side
Rust workspace ([`wasm/README.md`](../../wasm/README.md)) carries its own build and test story for
authored modules.

```powershell
dotnet test tests/Puck.World.Server.Tests/Puck.World.Server.Tests.csproj
```

## Packaging

`ByteTerrace.Puck.Scripting` depends on `Puck.Assets` (module bytes through `IAssetSource`),
`Puck.Maths` (`FixedQ4816` for every quantized payload lane), and the third-party `Wasmtime`
exact pin in `Puck.Scripting.csproj` (a real, flowing runtime dependency—not a build-only
generator). It carries
no `Puck.Commands`, `Puck.Input`, or `Puck.World` dependency; `Puck.World.Addons` and `Puck.World`
depend on it for the addon host and reference the wire vocabulary this file defines.

## Documentation

- [API reference](../api/index.md)
- [Engine overview](../overview.md)
- [Contributing to Puck](../development/contributing.md)
