# Input

One recorded input per world per tick (choice 4) carries device commands, deliveries from other worlds and plan
switches, so replay, replication, catch-up, transfer and hot update are one mechanism. This file defines `TickInput`,
the chain and its genesis, the lease, the checkpoint, the port states that sampled exports and event ports keep in the
arena with their deliveries and acknowledgements, prepare acknowledgements, `switch`, and the per-release report. The
code is `bootstrap/Formats/Input.cs`.

## 1. Identities

```
WorldId = SHA-256(tag("puck.world.v1") ‖ owner[32] ‖ str family ‖ nonce[16])    fixed at genesis; survives every update
owner   = the SHA-256 of the owner's root public key (97-byte SEC1 point, spec/release.md §2): the key that signs
          the world's epoch-0 lease
nonce   = 16 random bytes the machine that creates the world draws once, at its genesis
NodeId  = the SHA-256 of the node's 97-byte public key (ecdsa-p384-sha384), made
          when a node is installed; the public key is a product named by its NodeId, so a verifier fetches it like any object (spec/channel.md §4)
```

The WorldId belongs to the world, not to an install. The machine that creates a world keeps its nonce and WorldId in the
install record (`release.md` §4), so a restart or a switch gives the same one. A world started from a recording (§2) or a
checkpoint (§4) has the WorldId that record carries, so one recording gives the same hashes on every machine. Nothing
draws a nonce for a world that has an identity.

A world has one authority at a time (its lease holder, §4), and each node runs each world as authority, replica (it
applies the authority's stream and reaches the same hashes) or observer (it receives exports only). Each world counts
its own ticks from 1; nothing assumes a clock shared across worlds or machines.

## 2. `TickInput`

The authority seals `TickInput_t` before tick `t` runs anywhere. Little-endian, packed, canonical:

```
u64  tick
u8   flags                   bit 0: a switch follows; every other bit zero
D    switch plan             only with bit 0: the full hash of the plan tick t runs under (spec/plan.md §2)
u16  n, routes[n]            {u16 port, D world}: the authority re-points an event port (§5); sorted by port, unique
u16  n, commands[n]          {u16 seat, u16 length, bytes}: sorted by seat, unique; length = the seat layout's size;
                             a command of all zero bytes is omitted (an absent seat is neutral, all zero)
u16  n, samples[n]           {u16 port, D sender world, u64 sender tick, u32 length, bytes}: sorted by port, unique;
                             sampled inbound ports only; length = the port's record size
u16  n, events[n]            {u16 port, D sender world, u64 seq, u32 length, bytes}: sorted by port then seq;
                             event inbound ports only; per port, seqs consecutive from its floor + 1, at most capacity,
                             length ≤ the port's max bytes
u16  n, acks[n]              {u16 port, u64 floor}: sorted by port, unique; event outbound ports only
```

Validate each command and sample against its layout descriptor before copying it (layout.md §8, `INP14`).
Seat and port numbers index the sorted `seats` and `ports` (`spec/plan.md` §2) of the proposed plan on a switch,
even if its migration later refuses (§6), and of the running plan otherwise. A switch names the plan by its full
hash, and the chain names the plan of every tick (the attack on C 1's two readings of index 1 cannot arise).

A **recording** is what a world's seats did, from tick 1:

```
recording = tag("puck.recording.v1") ‖ world[32] ‖ TickInput_1 ‖ TickInput_2 ‖ …
```

`world` is the WorldId it was recorded in. Each record is canonical, their ticks have no gap (`INP11`), and each holds commands
only (`INP21`). It is a product, so a boot record can name one for a world (`spec/abi.md` §1). That world's authority
then takes tick `t`'s commands from record `t` where it would have read its seats' devices, seals its own `TickInput_t`
from them with any switch it commits, and stops after the last one.

**Recording a live world.** Told to (the boot record's flag `record`, `puck run --record`), a node keeps each world of devices'
commands as it seals them, from tick 1 and without the switches, and stores the recording when it ends: the log says
`recorded <n> ticks as <hash>`. A world that resumes after a checkpoint is not recorded, since a recording starts at tick 1. One
holds 16 MiB, 19 bytes a tick and 10 a command; a tick that does not fit ends it, and it is whole up to there. Played in a run of the
same plans and switches it gives the chain and state hash of every tick the world had (`node/records`, `step4/windows-live`).

## 3. The chain

```
chain_0 = SHA-256(tag("puck.chain.genesis.v1") ‖ world[32] ‖ genesis plan[32])
chain_t = SHA-256(tag("puck.chain.v1") ‖ chain_{t-1} ‖ world[32] ‖ u32 epoch ‖ u64 t ‖ plan_t[32] ‖ u32 n ‖ TickInput_t[n])
```

Use the expected successor of the previous tick as `t`. Before hashing, check that the canonical input starts
with this same nonzero tick (`INP11`, vectors `chain/first` and `chain/refuse-gap`).

`plan_t` is the plan that computed tick `t`: the switch's plan when its migration succeeded, the running plan when the
migration refused (§6). `epoch` is the lease epoch under which the authority sealed `t`. Authority metadata (epoch,
holder, replica set) is in the chain and the lease, never in the state hash (`spec/layout.md` §9), so a replay on one
machine and a stream that crossed an authority transfer give the same state hashes. Every node publishes
`(t, chain_t, state_t)` per tick; equal pairs mean equal inputs, equal computation and equal state.

## 4. Lease and checkpoint

```
lease body  = tag("puck.lease.v1") ‖ world[32] ‖ u32 epoch ‖ holder[32] ‖ u64 from tick ‖ checkpoint[32] ‖ previous lease[32]
lease       = lease body ‖ signer[32] ‖ signature
signature   = str scheme ‖ u32 n ‖ n bytes        scheme = ecdsa-p384-sha384, n = 96
checkpoint  = tag("puck.checkpoint.v2") ‖ world[32] ‖ u32 epoch ‖ u64 tick ‖ chain[32] ‖ plan[32] ‖ state[16] ‖ snapshot[32]
```

Leases, prepares and reports use the [release signature rules](release.md). Require the exact 96-byte
IEEE P1363 encoding with both scalars in range (`INP20`) and low S (`INP19`). Names include signatures.
Changing the encoding would change the previous lease's hash or a record's bytes.

- The **lease** at epoch 0 is signed by the owner, with `from tick = 1`, checkpoint and previous lease zero. Epoch
  `e + 1` is signed by the holder of epoch `e`. `signer` names the signing key as a NodeId does (the owner's: the
  SHA-256 of the root's public key, `spec/release.md` §2), and the signature covers the lease body's exact bytes. A lease's
  name is the SHA-256 of all its bytes, which the next lease's `previous lease` names.
- A **checkpoint** is a product: the chain, plan and state hash (`spec/layout.md` §9) after `tick`, and `snapshot`, the SHA-256 of
  the arena's raw bytes (a product too). Pending events, acknowledgement floors and routes are in the arena, so the
  checkpoint carries them. Version 1 held a 32-byte state; its records are refused (`INP01`, `NOD16`) and none is converted.
- A checkpoint made **as the world plays** (`spec/release.md` §4) has a snapshot of its own kind: `tag("puck.save.v1") ‖ world[32] ‖ u64 tick ‖ arena`, the
  world and the tick the checkpoint's. So its name is no other world's, no other tick's and no quit's, and it can be removed. A reader tells the two apart
  by the length, the arena's or 53 bytes more; the state hash is the arena's alone.
- **Authority transfer** (choice 3): the holder seals tick `t`, persists the checkpoint at `t` and its input log, then
  signs the lease for `epoch + 1`, `holder = B`, `from tick = t + 1`, naming the checkpoint. B checks the lease chain,
  then either finds its own `(chain_t, state_t)` equal to the checkpoint's or fetches the snapshot and the inputs since;
  only then does it sequence `t + 1`. Replicas accept a stream only from the current lease's holder.
- **Resume** (one node, across its own restart): a node that ends seals nothing after the tick in hand `t` and persists each
  world's checkpoint at `t` with its snapshot (what a failure leaves: `spec/release.md` §4). Booted with it (`spec/abi.md` §1), it maps the checkpoint's plan, restores the
  snapshot as the arena, checks it (`spec/layout.md` §8, `LAY10`) and that it gives the checkpoint's state hash, takes the
  chain and epoch, and sequences `t + 1` next: every tick from there is the one an uninterrupted run seals, for the same
  inputs. Genesis is for a world that has no checkpoint: one whose checkpoint does not restore never begins again by itself.
  - One that is missing or damaged, is not whole or is another world's (`NOD16`), whose snapshot is missing or damaged, gives another state
    (`NOD17`) or breaks its layout, or whose plan is refused, is said in the log, and the world resumes after the one it continued. The
    ticks between the two are lost, and the log says from which one the world goes on.
  - One that cannot be read now, for another program holds it or its snapshot (`NOD20`), is whole for all the node knows. The node says so, and
    asks again for up to 15 seconds. Longer than a file is held for a check: Defender's
    [cloud check](https://learn.microsoft.com/defender-endpoint/configure-cloud-block-timeout-period-microsoft-defender-antivirus) holds one 10 seconds
    unless a policy adds more. Then the world does not start in this run. It is not resumed after the older one, since the two
    would go on as two worlds and one session would be lost for a file that was busy.
  - The same holds where the machine, not the checkpoint, is at fault: the plan's products cannot be fetched now (`NOD06`), or the OS or the
    code pool has no room for them.
  - When neither restores, the world does not start, and the log names both and says what to do.

  A world that does not start keeps its line in the install record as it was, and the node's other worlds start as usual. A world without a
  checkpoint whose plan another program holds is asked for again in the same way. Laws `stub/resume-older`, `stub/resume-held`,
  `stub/resume-hundred` and `node/resume-refusals`.

## 5. Ports

Port states live in the world block at the offsets the plan gives (`spec/plan.md` §2), laid out exactly as below, so
they are hashed state. `c` is the port's capacity, `m` its max bytes, `e = round(16 + m, 8)` an entry's stride.

**Sampled inbound** (kind 1), size `round(40 + record size, 8)`:

```
0   D    sender world      of the newest recorded sample (zero before the first)
32  u64  sender tick       0 before the first
40  ...  record bytes      the newest recorded sample
```

A sample is the newest completed record of the sender's export, at least one tick old, chosen by the receiver's
authority and recorded in `TickInput`. Between samples the port keeps the last one; the tick reads the port, never the
network.

**Event outbound** (kind 3), size `48 + c × e`:

```
0   u64  next seq          the seq the next event gets; starts at 1
8   u64  acked             the highest seq the destination acknowledged; starts at 0
16  D    destination       the world it delivers to (zero: unbound; set by a route record)
48  entries[c]             {u64 seq (0 = empty), u32 length, u32 0, bytes[m]}, the entry for seq s at index s mod c
```

**Event inbound** (kind 2), size `48 + c × e`:

```
0   D    source world      the world it accepts events from (zero: unbound; set by a route record)
32  u64  floor             the highest seq delivered from that source
40  u32  count             events delivered this tick
44  u32  0
48  entries[c]             this tick's deliveries in order: {u64 seq, u32 length, u32 0, bytes[m]}
```

**Applying a `TickInput`** (`spec/plan.md` §4 step 3), in this order, to the world block of the plan the tick runs
under:

1. **Clear** every seat's command and every inbound event port's `count` and entries.
2. **Routes:** set the port's world. An inbound port whose source changes resets its `floor` to 0. An outbound port may
   change destination only with nothing pending (`acked = next seq - 1`, else `INP15`); it then resets `next seq` to 1
   and `acked` to 0, so the new pair starts at seq 1 on both sides. Repeating the current route changes nothing.
   Acknowledgements and deliveries are checked against this post-route state. An unbound source accepts no events.
   Sequence numbers never wrap to zero. With `next seq = 2^64 − 1`, refuse emission until a new route is established.
3. **Commands:** each into its seat.
4. **Samples:** `sender world`, `sender tick` and the record bytes into the port.
5. **Events:** each port's events, in seq order, into its entries; `count` and `floor` follow.
6. **Acknowledgements**, as below.

Rules, all deterministic because each acts only on hashed state and recorded input:

- **Emit** (by an instance's tick, through its `write` pointer): refused, and the tick told so, when `next seq - acked
  - 1 = c` (full); otherwise the entry `next seq mod c` is written and `next seq` grows. Within a tick, events are
  ordered by schedule position then emission order (choice 8's per-rule segments merged in schedule order give the same
  bytes).
- **Retransmit:** the sender's node sends every pending entry (`acked < seq < next seq`) to the destination's authority
  until an acknowledgement arrives; this is transport, not state.
- **Deliver** (step 3 of a tick): an inbound port's entries and count are cleared, then its recorded events copied in;
  each must come from `source world` (`INP16` otherwise) with `seq = floor + 1, floor + 2, …`; `floor` becomes the last. The receiving
  authority records only the next seqs it lacks, so a duplicate is never recorded (deduplication by
  `(source, port, seq)`, the event's token).
- **Acknowledge:** after the receiver's tick commits, its authority sends its `floor` to the sender's authority, which
  records `ack {port, floor}`; applying it zeroes the entries `acked + 1 … floor` and sets `acked = floor`. A recorded
  floor is `> acked` and `< next seq` (`INP09`).
- **Route:** a route record sets an event port's world; crossing (`std.cross`, choice 3) rebinds ports this way, and only the source aborts a crossing.

## 6. Prepare, switch and report

A hot update (choice 10) moves a world from the running plan A to a candidate B in three steps.

**Prepare**, off the frame, on every node of the world's set: fetch, verify and map B; build its pipelines; check driver
statistics (`spec/frame.md` §2); reserve everything B needs alongside A (`spec/budget.md` §5); then send the authority:

```
prepare body = tag("puck.prepare.v1") ‖ world[32] ‖ u32 epoch ‖ node[32] ‖ predecessor plan[32] ‖ candidate plan[32] ‖
               u32 status (1 ready, 2 refused) ‖ str reason ('' when ready)
prepare      = prepare body ‖ signature             ecdsa-p384-sha384 by the node's key over the body (as in §4)
```

Open: `src/node/scheduler.puck` stores unsigned prepare and report bodies locally with node zero and posts neither.

**Commit:** the authority writes `switch B` into `TickInput_T` only after every replica in the set acknowledged ready for
`(A, B)`. A replica that has not acknowledged by the authority's prepare deadline (in the authority's ticks) leaves the
set and rejoins by snapshot; a refusal from any replica, or the deadline passing with the authority itself unprepared,
aborts: no switch is written, and A continues with nothing to undo.

**At T**, every node runs the migration (`spec/plan.md` §6). A data-dependent refusal is the same on every node: tick
`T` runs under A with neutral input (its records index B's tables, so they are dropped), `plan_T = A`, the refusal's
text is reported, and A's arena was never written. Rollback is a forward
switch to a plan whose migration from the running one exists.

**Report:** each world's authority posts one report per release to the channel (`spec/channel.md` §6). The channel's
head is not the running plan: a joiner takes the plan the world's reports accepted.

```
puck-report 1
world <64 hex>
node <64 hex>
epoch <decimal>
release <64 hex>                 the manifest's hash
plan <64 hex>                    the candidate plan
outcome accepted <tick>          or: outcome refused <tick, or 'prepare'> <reason, to the end of the line>
signature ecdsa-p384-sha384 <192 hex>   the node's signature over every byte above this line
```

ASCII, LF line endings, exactly these lines in this order, decimals without leading zeros, hex lowercase.
The refusal reason is one or more printable ASCII bytes (0x20–0x7e). Use the diagnostic code and an ASCII
description when the local detail contains other characters. Check the wire alphabet before decoding text
so replacement characters cannot change the bytes being verified (`INP12`).

## 7. Device events

An os module's platform thread puts raw device events into one ring, and the node's tick thread takes them at each tick's
boundary. The node makes each world's seat commands from them, for the layout the world declares (the plan's seats); an
os module knows nothing of seats. The ring is the node's memory, 64-aligned: a header, then `capacity` events.

```
0   u32  capacity      a power of two
4   u32  0
8   u64  written       events the platform thread has written, ever
16  u64  read          events the node has read, ever
24  40 bytes, zero
64  events[capacity]   event n lies at n mod capacity: {u16 kind, u16 code, u32 device, i32 value, u32 milliseconds}
```

The node sets `capacity` before the platform's first pump. The platform writes nothing while it is zero.
`milliseconds` counts time since the os module opened, modulo 2³², for latency figures only.

The platform thread writes the event and then `written`; the node reads the event and then writes `read`. A plain aligned
store releases and a plain load acquires (`spec/pir.md` §3.4), so neither waits. With `written - read = capacity` the
platform drops the event.

| Kind | Code | Value |
|---|---|---|
| 1 pad axis | 0 left x, 1 left y, 3 right x, 4 right y | −32767 to 32767, positive y down |
| 1 pad trigger | 2 left, 5 right | 0 to 32767 |
| 2 pad button | Linux evdev key on every OS, `0x130` (south) to `0x13f`, D-pad up/down/left/right `0x220` to `0x223` | 1 down, 0 up |
| 3 key | platform key code (Windows virtual key on Win32) | 1 down, 0 up; a key held down comes once |
| 4 text | UTF-8 byte count, 1 to 4 | one scalar in memory order, unused bytes zero |
| 5 pointer | 0 position | signed client x low and y high, 16 bits each |
| 5 wheel | 1 vertical, 2 horizontal | signed wheel delta |
| 6 pointer button | left 1, right 2, middle 3, X1 4, X2 5 | 1 down, 0 up |
| 7 window | 1 size; 2 close | size: width × 2¹⁶ + height; close: 0 |

Open: `src/os/linux/linux.puck` emits window size and close (dropped on a full ring), four stick axes (`0, 1, 3, 4`)
and buttons `0x130`–`0x13f` from one evdev pad (preferring Steam Input `28de:11ff`), omitting triggers, D-pad, keyboard,
text, pointer, wheel, multiple pads, hotplug and unplug releases.

Whatever goes down comes up: a window that loses the keyboard or the pointer, and a pad that is unplugged, first let go of what
they held. Pads are read while a window is dragged or minimized.

`device` is the platform's name for the device, constant while it is connected. The node numbers pads in the order they
are first heard from, and seat `n` takes pad `n`. A `Stick` takes the left axes and maps buttons `0x130` to `0x13f`
to bit `code − 0x130` of `buttons`. Other events have no seat mapping in the slice.

## Refusals

| Code | Text |
|---|---|
| `INP01` | `TickInput ends inside {field}; the record is truncated: fetch the stream again from the authority` |
| `INP02` | `TickInput flags are {flags}; only bit 0 (switch) is defined, so clear the others` |
| `INP03` | `{list} is not sorted or has a duplicate {key}; the authority must sort and deduplicate before sealing` |
| `INP04` | `seat {seat} has {length} command bytes but its layout is {size}; quantize the command to the seat's type` |
| `INP05` | `seat {seat}'s command is all zero bytes, which is the absent command; omit it` |
| `INP06` | `{kind} names port {port}, which is not a {expected} port of the plan; record it against the right port` |
| `INP07` | `port {port}'s sample has {length} bytes but its record is {size}; record the whole export record` |
| `INP08` | `port {port}'s event seq {seq} does not follow {floor}, or exceeds the capacity {capacity}, or has {length} bytes over {max}; record only the next events, in order` |
| `INP09` | `port {port}'s acknowledgement {floor} is not above {acked} and below {next}; record only new floors` |
| `INP10` | `TickInput has {n} bytes after its end; nothing follows the acknowledgements` |
| `INP11` | `the stream's tick {tick} does not follow {previous}; ticks are consecutive from 1` |
| `INP12` | `report line {n} is '{line}' but must be '{expected}'; write the report as spec/input.md §6 does` |
| `INP13` | `prepare status {status} must be 1 (ready, with no reason) or 2 (refused, with a reason); write the prepare as spec/input.md §6 does` |
| `INP14` | `{what} is not a value of its type ({reason}); quantize it to the type (an axis to [-32767, 32767]) before recording it` |
| `INP15` | `port {port} changes destination with {n} events pending; wait for their acknowledgement before re-routing` |
| `INP16` | `port {port}'s event comes from {sender}, not its source {source}; record events from the port's source only` |
| `INP17` | `the {record}'s signature must be ecdsa-p384-sha384 with 96 bytes` |
| `INP18` | `the signature does not verify under the named key. Check the signer and fetch the record again` |
| `INP19` | `the P-384 signature has high S. Fetch the canonical signed bytes` |
| `INP20` | `the P-384 signature needs r and s in [1, n - 1]` |
| `INP21` | `the recording's tick {tick} holds {what}; a recording holds commands only, so record the seats and let the authority seal the rest` |

## Vectors

The index has [`input/`](vectors/README.md#input), [`recording/`](vectors/README.md#recording), [`chain/`](vectors/README.md#chain) with the golden trace, [`lease/`](vectors/README.md#lease),
[`checkpoint/`](vectors/README.md#checkpoint), [`prepare/`](vectors/README.md#prepare) and [`report/`](vectors/README.md#report).

In the input vectors `in.port-state` gives `port:floor-or-acked:next-seq` before routes, and `in.peer` is the initial peer on those ports. Supply these
as `EventState` to `TickInput.Check`. Omitting the callback checks only plan and value constraints. The scheduler must supply it before delivery.

The golden trace is the slice's: genesis, then 600 ticks with each `TickInput`, chain and state hash, across the constant edit's switch at tick 301. Law
`chain/plan-in-chain` shows the attack on C 1's case: one input under two plans chains differently. `checkpoint/slice` binds the chain and state at tick
300 to the raw arena in `state/slice-tick300`. The transfer example branches there, with a successor lease from tick 301; the main trace keeps epoch 0.

`lease/genesis` and `prepare/ready-signed` carry the complete records (`in.record: signed`), and law `input/signed-files` checks every signature here under the public
test keys of `spec/release.md`. The node's scalar is `SHA-384(tag("puck.test.node.ecdsa"))`.
