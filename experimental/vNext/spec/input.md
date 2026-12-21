# Input

## 1. Identities

```
identity = federation[32] ‖ maker[32] ‖ family[64] ‖ nonce[16]           (144 bytes, src/std/identities.puck)
WorldId  = SHA-256(tag("puck.world.v2") ‖ identity)
NodeId   = SHA-256(97-byte SEC1 P-384 public key)
```

`federation` names the [root key](release.md#0-signatures-and-names).
`maker` identifies the author (zero if unassigned). Pad `family` (1 to 64
UTF-8 bytes without spaces) with zeros. Draw the random 16-byte `nonce`
once at genesis. For local play, `puckc run` pads eight random hex digits
or the 1 to 32 digits of `--dice` on the right with zeros. Install and
boot records, recordings and checkpoints store the identity alone.

## 2. `TickInput`

Ticks start at 1 with one record each. The node expects zero counts for
events and acknowledgements. Truncation gives `INP01`, trailing bytes `INP10`
and duplicate or unsorted entries `INP03`.

```
u64  tick
u8   flags                   bit 0: a switch follows; every other bit zero (INP02)
D    switch plan             only with bit 0: full hash of the proposed plan (spec/plan.md §2)
u16  n, routes[n]            {u16 port, D world}: the world that a port is bound to from this tick on, or zero for none (INP06);
                             sorted by port, unique
u16  n, commands[n]          {u16 seat, u16 length, bytes}: sorted by seat, unique; length = seat layout size (INP04);
                             all-zero commands are omitted (INP05)
u16  n, samples[n]           {u16 port, u64 sender tick, u32 length, bytes}: sampled inbound ports
                             (INP06), sorted by port, unique; length = port record size (INP07)
u16  n, events[n]            {u16 port, u64 seq, u32 length, bytes}: event inbound ports (INP06),
                             sorted by port then seq; consecutive from floor + 1, at most capacity, length ≤ max (INP08)
u16  n, acks[n]              {u16 port, u64 floor}: event outbound ports (INP06, INP09), sorted by port, unique
```

Seat and port indices start at zero in the proposed plan on a switch
(even on refusal) or the running plan otherwise. The reader checks
indices and kinds (`INP06`) and [payloads](layout.md#8-restore) (`INP14`)
before copying.

A **recording** captures all that reached a world from tick 1 without gaps (`INP11`), except switches (`INP21`):

```
recording = tag("puck.recording.v2") ‖ identity[144] ‖ TickInput_1 ‖ TickInput_2 ‖ …
```

`puck run --record` captures device commands and what [ports](#5-ports) took from genesis through
the last complete tick fitting in 16 MiB. On successful allocation the
node stores the recording at exit and logs its length and content digest.
[Playback](release.md#installed-worlds-and-replays) uses record `t` for
tick `t` and stops after the last. It needs no other world, for the recording
holds their samples. With one authority at epoch 0, the same genesis plan
and separately sealed switches, every chain and state hash repeats.

## 3. The chain

```
chain_0 = SHA-256(tag("puck.chain.genesis.v1") ‖ world[32] ‖ genesis plan[32])
chain_t = SHA-256(tag("puck.chain.v1") ‖ chain_{t-1} ‖ world[32] ‖ u32 epoch ‖ u64 t ‖ plan_t[32] ‖ u32 n ‖ TickInput_t[n])
```

`TickInput_t` begins with the expected nonzero successor tick t (`INP11`).
Use the [plan that ran](plan.md#4-one-tick-in-order), including on refusal.

## 4. Lease and checkpoint

The channel tool signs leases. Local resume uses only the checkpoint.

```
lease body  = tag("puck.lease.v1") ‖ world[32] ‖ u32 epoch ‖ holder[32] ‖ u64 from tick ‖ checkpoint[32] ‖ previous lease[32]
lease       = lease body ‖ signer[32] ‖ str scheme ‖ u32 n ‖ sig[n]        (ecdsa-p384-sha384, n = 96)
checkpoint  = "puck.checkpoint.v3" zero-padded to 20 ‖ u32 epoch ‖ u64 tick ‖ identity[144] ‖ chain[32] ‖ plan[32] ‖ state[16] ‖ snapshot[32]        (288 bytes)
```

Only the lease body is signed. The digest covers the whole signed
record. [Verification](release.md#0-signatures-and-names) rejects a
wrong scheme or length (`INP17`), wrong signer or bad signature (`INP18`),
high S (`INP19`) or out-of-range scalar (`INP20`).
The owner signs epoch 0 from tick 1 with zero checkpoint and previous lease.
Only the previous holder signs epoch `e + 1`, naming its last checkpoint, previous lease and next tick.

A checkpoint describes state after its tick. Reject other versions
(`INP01`, `NOD16`). The snapshot name is the content digest of the raw
arena, or for [automatic saves](release.md#installed-worlds-and-replays)
of `tag("puck.save.v1") ‖ world[32] ‖ u64 tick ‖ arena`. The 53-byte prefix
lets deletion distinguish automatic saves. `state` covers only the arena.

**Resume.** Given a [boot checkpoint](abi.md#entry-points), map its plan,
restore its snapshot, adopt its chain and epoch and continue at `tick + 1`.
Never fall back to genesis.

- If the newer checkpoint or snapshot is missing, damaged, for another world (`NOD16`), fails `LAY10` or `state` match
  (`NOD17`), or its plan is refused, the node logs the failure and resumes from `older` (refusing to start the world if
  `older` also fails).
- A held file (`NOD20`), network failure (`NOD06`) or shortage of pages or pool space says nothing about the save.
  Retry for up to 15 s, then leave the world stopped with both saves intact. Reverting could fork the world.
- Resume replay at the next record, skipping past scheduled switches. For devices, offer a different boot plan
  from the next tick.

## 5. Ports

A port reads what another world [exports](lang.md#ports). The worlds share
no memory: the reader's authority copies the exported record into its own
sealed input, so a world's state depends on its input alone, wherever the
other world runs. The node refuses plans with event ports (`NOD01`). The
compiler composes sampled ports.
The [format library](../bootstrap/Formats/Input.cs) also checks events.

In [`_world`](layout.md#6-the-world-arena), let `T` be the exported type of
size `s` and alignment `a`, `c` the event capacity, `m` the maximum payload
and `e = round(16 + m, 8)` the entry stride. Padding and unused payload bytes are zero.

```
Sampled inbound (kind 1)
0                 D    sender       (the world that the port is bound to, zero for none)
32                u64  sender_tick  (0 before first sample)
round(40, a)      T?   record       (`none` before the first sample; the value begins a bytes after the tag)

Event outbound (kind 3), size 48 + c × e
0   u64  next seq (starts at 1; never wraps: at 2^64 - 1 emission is refused until re-routed)
8   u64  acked    (starts at 0)
16  D    destination (zero when unbound)
48  entries[c]    {u64 seq, u32 length, u32 0, bytes[m]} at index seq mod c (full when next_seq - acked - 1 = c)

Event inbound (kind 2), size 48 + c × e
0   D    source world (zero when unbound)
32  u64  floor        (highest seq delivered from source)
40  u32  count        (deliveries this tick)      44  u32  0
48  entries[c]        {u64 seq, u32 length, u32 0, bytes[m]}
```

A tick applies its input in this order. The node runs steps 1 to 3.
`TickInput.Check` takes the state of each port before the tick for the
checks that depend on it.

1. Clear seats and inbound event counts and entries. Keep the last sample.
   [Seats](layout.md#8-restore) must admit all zeros.
2. Apply routes. An unchanged world preserves state. Another one clears the
   record and `sender_tick`, or resets the floor. A new destination requires
   `acked = next_seq − 1` (`INP15`), then resets `next_seq` to 1 and `acked` to 0.
3. Copy commands, then samples with their ticks.
4. Fill inbound entries from index zero, advancing count and floor.
   Events must come in sequence from `floor + 1` (`INP08`).
5. Each ack needs `acked < floor < next_seq` (`INP09`). Zero entries
   `acked + 1 … floor` and set `acked = floor`.

Samples and events need a port that is bound to a world (`INP16`).

**What a sample holds.** At one instant, every world of the node whose tick is
due seals its input before any of them ticks. A sample is thus the record
as the other world's last tick before that instant left it. The order in which
the worlds of an instant run cannot change it. A world that has not ticked
has exported nothing.

A port `name from W.x` reads the first world of family `W` in the node, in the
order of the [boot record](abi.md#entry-points), if its running plan exports `x` with
the port's layout. Otherwise the port keeps what it holds. The input omits a route
that `_world` holds already, and a sample of a tick that it holds already. On a
[switch](plan.md#4-one-tick-in-order) it has them all, because the proposed plan has
no state yet.

Event order follows schedule order then call order. Full queues refuse
emission. Retry pending events. Only committed ticks may be acknowledged.
Reused sequence numbers require distinct route generations.

## 6. Prepare, switch and report

The local node stores unsigned prepare and report bodies with node ID zero.

```
prepare body = tag("puck.prepare.v1") ‖ world[32] ‖ u32 epoch ‖ node[32] ‖ predecessor[32] ‖ candidate[32] ‖
               u32 status (1 ready with '' reason, 2 refused with non-empty reason; INP13) ‖ str reason
prepare      = prepare body ‖ str scheme ‖ u32 n ‖ sig[n]
```

After [admission](budget.md#5-node-pools-and-admission) the worker stores a ready
acknowledgement independently of [pipeline preparation](frame.md#5-the-frame-thread).
A live offer names the earliest switch tick. A scheduled switch requires that exact tick
(`NOD15`). Prepare failure leaves the current plan running. See [plan §4](plan.md#4-one-tick-in-order)
for migration refusal. A release naming the current plan gets its original activation tick.
Rollback requires a later release.

The report signature covers the first seven ASCII lines including each LF.
Hex is lowercase and decimal has no leading zeros. A refusal needs a nonempty
printable ASCII reason (`0x20..0x7e`). Check bytes before decoding (`INP12`).

```
puck-report 1
world <64 hex>
node <64 hex>
epoch <decimal>
release <64 hex>
plan <64 hex>
outcome accepted <tick>          or: outcome refused <tick, or 'prepare'> <reason>
signature ecdsa-p384-sha384 <192 hex>
```

## 7. Device events

The platform produces events and the tick thread consumes them at tick boundaries. The 64-aligned ring holds
`u32 capacity` (1024, a power of two), four zero bytes, `u64 written`, `u64 read` and 40 zero bytes.
Event `n` at `64 + 16 × (n mod capacity)` is `{u16 kind, u16 code, u32 device, i32 value, u32 milliseconds}`.
Write the event before releasing `written`. Acquire that count before reading and release `read` after consumption
([memory order](pir.md#34-words-that-threads-share)). Write nothing at zero capacity. A full ring drops ordinary events. Time since open wraps at
2^32 ms and serves only for latency. Device IDs stay constant while connected. Report each pad before its first action
and once on departure. An axis or button from an unknown pad also signals arrival.

| Kind | Code | Value |
|---|---|---|
| 1 pad axis / trigger | `0, 1` left x/y, `3, 4` right x/y; `2, 5` triggers | axes `-32767..32767` (+y down); triggers `0..32767` |
| 2 pad button | Linux evdev `0x130`–`0x13f`, D-pad `0x220`–`0x223` | `1` down, `0` up |
| 3 key | platform key code (Win32 virtual key on Windows) | `1` down (once per press), `0` up |
| 4 text | UTF-8 byte count `1..4` | one scalar in memory order, unused bytes zero |
| 5 pointer / wheel | `0` client position; `1` vertical, `2` horizontal wheel | signed `x` low 16 and `y` high 16; signed wheel delta |
| 6 pointer button | `1` left, `2` right, `3` middle, `4` X1, `5` X2 | `1` down, `0` up |
| 7 window | `1` size; `2` close | `width × 2^16 + height`; `0` |
| 8 pad | `0` | `1` it is there, `0` it has left |

See [Windows event handling](../src/os/win/README.md#events).
Linux reports window events and up to four evdev pads (four axes and buttons
`0x130..0x13f`). If Steam Input pads `28de:11ff` exist, use only those.

Assign each pad the first free slot of four until disconnect. Seats consume
slots in plan order. Only recordings admit other records (`NOD03`).

- [`Pads.Stick`](../src/std/pads.puck) takes one slot. At each tick convert
  the left axes to `fixed64` by [`snorm16`](arithmetic.md#conversions)
  and map buttons `0x130..0x13f` to bits `code − 0x130`. Omit a resting stick.
- `[Pads.Stick?; n]` takes n slots (1 to 4). The struct’s only
  member is `places`. An empty slot gives `none`. A connected pad at rest is
  present. Omit the command only when all places are empty.

## Example of the first tick

Take a federation of 32 bytes of `0x01`, no maker, family `slice` and a nonce of 16 zero bytes.
`WorldId` is `394082cb82369eadc429c5c0e1edd8c80bd83ed6f2529b503934a522d6e58b8a`.
At tick 1 seat 0, a `Pads.Stick`, pushes right. With no ports or switch, the 47 bytes of `TickInput` are

```text
01 00 00 00 00 00 00 00 00 00 00 01 00 00 00 18
00 00 00 01 00 00 00 00 00 00 00 00 00 00 00 00
00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
```

With epoch 0 and genesis plan `67fc35c1e2d4bdf56532467c27ac78d6318d02deb71764d1bed0744cfdfa5eb7`,
§3 gives `chain_1 = 35f63900d773c9d486e4b4fe9c0bfeb168fcaba12f6bfce1c4921768326ce1aa`.
