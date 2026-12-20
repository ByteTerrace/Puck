# Input

Each world advances from one canonical `TickInput` per tick (`bootstrap/Formats/Input.cs`).

## 1. Identities

```
identity = federation[32] ‖ maker[32] ‖ family[64] ‖ nonce[16]           (144 bytes, src/std/identities.puck)
WorldId  = SHA-256(tag("puck.world.v2") ‖ identity)
NodeId   = SHA-256(97-byte SEC1 P-384 public key)
```

`federation` names the [root key](release.md#0-signatures-and-names).
`maker` identifies the author (zero if unassigned). `family` is 1 to 64
UTF-8 bytes without spaces, padded with zeros. Draw the 16-byte random
`nonce` once at genesis. Install records, boot records, recordings and
checkpoints store the identity alone. Each world counts ticks from 1.

## 2. `TickInput`

Little-endian, packed and canonical (`INP01` on truncation, `INP10` on trailing bytes, `INP03` on unsorted or duplicate
entries):

```
u64  tick
u8   flags                   bit 0: a switch follows; every other bit zero (INP02)
D    switch plan             only with bit 0: full hash of the proposed plan (spec/plan.md §2)
u16  n, routes[n]            {u16 port, D world}: event ports only (INP06), sorted by port, unique
u16  n, commands[n]          {u16 seat, u16 length, bytes}: sorted by seat, unique; length = seat layout size (INP04);
                             all-zero commands are omitted (INP05)
u16  n, samples[n]           {u16 port, D sender world, u64 sender tick, u32 length, bytes}: sampled inbound ports
                             (INP06), sorted by port, unique; length = port record size (INP07)
u16  n, events[n]            {u16 port, D sender world, u64 seq, u32 length, bytes}: event inbound ports (INP06),
                             sorted by port then seq; consecutive from floor + 1, at most capacity, length ≤ max (INP08)
u16  n, acks[n]              {u16 port, u64 floor}: event outbound ports (INP06, INP09), sorted by port, unique
```

Seat and port numbers are zero-based indices into the proposed plan on a switch (even on refusal) and the running
plan otherwise. A missing index or wrong kind gives `INP06`. Check commands, samples and event payloads against their record layouts before copying (`layout.md` §8, `INP14`).
Supply pre-route `EventState(peer, floor or acked, next_seq)` to `TickInput.Check` for delivery. Without it the
checker cannot test pending events, sender identity, sequence continuity or acknowledgements against live state.

A **recording** captures seat commands from tick 1 without gaps (`INP11`, `INP21`):

```
recording = tag("puck.recording.v2") ‖ identity[144] ‖ TickInput_1 ‖ TickInput_2 ‖ …
```

With `puck run --record`, a device world starting at genesis records commands only, through the last whole tick
that fits in 16 MiB. If allocation succeeds the node stores the recording at exit and logs `recorded <n> ticks as <hash>`.
Playback substitutes record `t` for device commands and stops after the last record. For one authority at epoch 0
without ports, the same genesis plan and separately sealed switches reproduce each tick's chain and state hash.

## 3. The chain

```
chain_0 = SHA-256(tag("puck.chain.genesis.v1") ‖ world[32] ‖ genesis plan[32])
chain_t = SHA-256(tag("puck.chain.v1") ‖ chain_{t-1} ‖ world[32] ‖ u32 epoch ‖ u64 t ‖ plan_t[32] ‖ u32 n ‖ TickInput_t[n])
```

`TickInput_t` must begin with the expected nonzero successor tick `t` (`INP11`). `plan_t` is the plan that actually
computed tick `t`: the proposed plan when a switch succeeded, or the old plan when migration refused (§6).

## 4. Lease and checkpoint

```
lease body  = tag("puck.lease.v1") ‖ world[32] ‖ u32 epoch ‖ holder[32] ‖ u64 from tick ‖ checkpoint[32] ‖ previous lease[32]
lease       = lease body ‖ signer[32] ‖ str scheme ‖ u32 n ‖ sig[n]        (ecdsa-p384-sha384, n = 96; INP17–INP20)
checkpoint  = "puck.checkpoint.v3" zero-padded to 20 ‖ u32 epoch ‖ u64 tick ‖ identity[144] ‖ chain[32] ‖ plan[32] ‖ state[16] ‖ snapshot[32]        (288 bytes)
```

Sign the body alone and hash the entire signed record. Follow `release.md` §0. Wrong scheme or length gives
`INP17`, wrong signer or failed verification `INP18`, high S `INP19` and out-of-range scalars `INP20`.
The owner signs epoch 0 from tick 1 with zero checkpoint and previous lease. The checkpoint names the plan,
chain, state fingerprint and SHA-256 of the raw arena after its tick. Another version is refused (`INP01`, `NOD16`).
Only the previous holder signs epoch `e + 1`, naming its last checkpoint, previous lease and next tick.

A checkpoint made as the world plays has the snapshot `tag("puck.save.v1") ‖ world[32] ‖ u64 tick ‖ arena`, so that no other world, tick or quit
has its name and it can be removed. Its length, 53 bytes over the arena's, tells the two apart. `state` covers the arena alone.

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

Port states occupy `_world` (`layout.md` §6). Let `align` be the sampled record alignment, `c` the event capacity,
`m` the maximum payload and `e = round(16 + m, 8)` the entry stride. Padding and unused payload bytes are zero.

```
Sampled inbound (kind 1), size round(round(40, align) + record size, max(8, align))
0                 D    sender world (zero before first sample)
32                u64  sender tick  (0 before first sample)
round(40, align)  ...  record bytes (offset 40 unless the record is 16-aligned)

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

`TickInput.Check` validates records in the order below. The node refuses ports and exports (`NOD01`).
1. Clear seat commands and inbound event counts and entries. Keep the last sample until replaced. Seat commands and sampled records must admit all zeros for an absent command or the time before the first sample.
2. Apply routes. An unchanged peer does nothing. Changing source resets the floor. Changing destination requires
   `acked = next_seq − 1` (`INP15`), then resets `next_seq` to 1 and `acked` to 0.
3. Copy commands, then samples including sender and tick.
4. Fill inbound entries from index zero in sequence, advancing count and floor. Require the bound nonzero
   source (`INP16`) and consecutive numbers from `floor + 1` (`INP08`).
5. Require `acked < floor < next_seq` for each ack (`INP09`). Zero entries `acked + 1 … floor` and set `acked = floor`.

Event order is schedule order then call order. Refuse full queues, retry pending events
and acknowledge only committed ticks. Distinguish route generations before reusing sequence numbers.

## 6. Prepare, switch and report

```
prepare body = tag("puck.prepare.v1") ‖ world[32] ‖ u32 epoch ‖ node[32] ‖ predecessor[32] ‖ candidate[32] ‖
               u32 status (1 ready with '' reason, 2 refused with non-empty reason; INP13) ‖ str reason
prepare      = prepare body ‖ str scheme ‖ u32 n ‖ sig[n]
```

The worker maps B beside A, reserves memory and a retirement place, then stores a ready acknowledgement
(`budget.md` §5). The swapchain worker separately prepares pipelines when the frame requests that scene.
A live offer names the earliest switch tick. A scheduled switch must be ready at its exact tick (`NOD15`).
Prepare failure leaves A running without a switch. Migration refusal keeps the switch in the chain (`plan.md` §4).
A new release naming the current plan gets its original activation tick. Roll back by offering a later release.
Sign the first seven ASCII lines including each LF. Use lowercase hex and decimal without leading zeros.
A refusal needs a nonempty printable ASCII reason (`0x20..0x7e`). Check bytes before decoding (`INP12`).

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

The local node uses unsigned prepare and report bodies with node ID zero.

## 7. Device events

The platform produces events and the tick thread consumes them at tick boundaries. The 64-aligned ring holds
`u32 capacity` (1024, a power of two), four zero bytes, `u64 written`, `u64 read` and 40 zero bytes.
At `64 + 16 × (n mod capacity)` store event `n` as `{u16 kind, u16 code, u32 device, i32 value, u32 milliseconds}`.
Write the event before releasing `written`. Acquire that count before reading and release `read` after consumption
(`pir.md` §3.4). Write nothing at zero capacity. A full ring drops ordinary events. Time since open wraps at
2^32 ms and serves only for latency. Device IDs stay constant while connected. A pad that comes is told before
what it does, and one that leaves once. Another event of an unknown device counts as its coming.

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
Linux sends window events, and of up to four evdev pads four axes and buttons `0x130..0x13f`. Where Steam Input's
`28de:11ff` are there, only those count. inotify on `/dev/input` tells which come and go.

The node numbers up to four pads. One that comes takes the first free number and keeps it until it leaves. Seats take
the pads in the plan's order. A [`Pads.Stick`](../src/std/pads.puck) takes one, its left axes and buttons
`0x130..0x13f` (bit `code − 0x130`), and its command is left out at rest. A seat `[Pads.Stick?; n]` with 1 to 4 places
takes n, and a place is `none` while its pad is not there. Its command is left out while all are. The plan names that
seat's layout as a struct of one field `places`. The node refuses a plan with another record (`NOD03`), but for a world
that plays a recording. Other events have no seat mapping.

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
