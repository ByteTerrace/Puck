# Input

Each world advances from one canonical `TickInput` per tick (`bootstrap/Formats/Input.cs`).

## 1. Identities

```
WorldId = SHA-256(tag("puck.world.v1") ‖ owner[32] ‖ str family ‖ nonce[16])
NodeId  = SHA-256(97-byte SEC1 P-384 public key)
```

`owner` is the SHA-256 of the owner's 97-byte root public key (`spec/release.md` §0), and `nonce` is 16 random bytes
drawn once at genesis. An installed machine persists `(family, nonce, WorldId)` in its install record (`spec/release.md`
§4); worlds started from a recording (§2) or checkpoint (§4) take the `WorldId` carried there. Each world counts ticks
independently from 1.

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

Commands and samples are validated against their layout descriptors before copy (`spec/layout.md` §8, `INP14`). Seat and
port numbers index the proposed plan when `switch plan` is present (even if migration refuses at that tick) and the
running plan otherwise.

A **recording** captures seat commands from tick 1 without gaps (`INP11`, `INP21`):

```
recording = tag("puck.recording.v1") ‖ world[32] ‖ TickInput_1 ‖ TickInput_2 ‖ …
```

When booted with `record` (`puck run --record`), a node records each device world started at genesis (commands only, up
to 16 MiB, omitting switches; worlds resumed from checkpoints are not recorded) and logs `recorded <n> ticks as <hash>`
on exit. Replaying that recording under the same plans and switches reproduces every tick's chain and state hash for a
single-authority (epoch 0) world without port deliveries. Open: general replay of sealed `TickInput` streams across port
deliveries and authority epochs.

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
checkpoint  = tag("puck.checkpoint.v2") ‖ world[32] ‖ u32 epoch ‖ u64 tick ‖ chain[32] ‖ plan[32] ‖ state[16] ‖ snapshot[32]
```

Signatures follow `spec/release.md` §0. Epoch 0 is signed by `owner` (`from tick = 1`, zero checkpoint and previous
lease) and epoch `e + 1` by epoch `e`'s holder. A `checkpoint` binds the 16-byte `state` fingerprint (`spec/layout.md`
§9) and `snapshot`, the SHA-256 of the raw arena bytes. Open: multi-node lease verification and authority transfer.

**Resume:** on clean exit a node persists each ticked world's checkpoint and arena snapshot (`spec/release.md` §4).
Booted with a checkpoint (`spec/abi.md` §1), it maps `plan`, restores `snapshot` (`LAY10` and `state` match, `NOD17`),
adopts `chain` and `epoch`, and sequences `tick + 1` next, never falling back to genesis:
- If the newer checkpoint or snapshot is missing, damaged, for another world (`NOD16`), fails `LAY10` or `state` match
  (`NOD17`), or its plan is refused, the node logs the failure and resumes from `older` (refusing to start the world if
  `older` also fails).
- If a file is held open by another program (`NOD20`), a product fetch fails (`NOD06`), or OS/code-pool admission fails,
  the node retries held reads for up to 15 s and then leaves the world unstarted for this run without falling back to
  `older` or altering its install-record line.

## 5. Ports

Port states live in `_world` (`spec/layout.md` §6). With capacity `c`, max payload `m`, and entry stride
`e = round(16 + m, 8)`:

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

**Applying `TickInput_t`:** (1) clear every seat command and inbound event `count` and entries; (2) apply `routes`
(changing inbound `source` resets `floor` to 0; changing outbound `destination` requires `acked = next_seq - 1`,
`INP15`, and resets `next_seq = 1` and `acked = 0`; repeating the current route is a no-op); (3) write `commands`;
(4) write `samples`; (5) write `events` (requiring nonzero bound `source == sender`, `INP16`, and consecutive `seq` from
`floor + 1`, `INP08`, advancing `count` and `floor`); (6) apply `acks` (`acked < floor < next_seq`, `INP09`, zeroing
entries `acked + 1 .. floor` and setting `acked = floor`). Open: runtime port execution (`NOD01` today), event
retransmission transport, route generations across re-routing, and world crossing.

## 6. Prepare, switch and report

```
prepare body = tag("puck.prepare.v1") ‖ world[32] ‖ u32 epoch ‖ node[32] ‖ predecessor[32] ‖ candidate[32] ‖
               u32 status (1 ready with '' reason, 2 refused with non-empty reason; INP13) ‖ str reason
prepare      = prepare body ‖ str scheme ‖ u32 n ‖ sig[n]
```

Prepare maps candidate `B`, builds pipelines (`spec/frame.md` §2) and reserves resources (`spec/budget.md` §5) off the
frame thread; at switch tick `T`, migration runs (`spec/plan.md` §4, §6). Per-release reports (`spec/channel.md` §6) are
LF-terminated ASCII with printable ASCII `reason` (`0x20..0x7e`, checked on wire bytes before text decoding, `INP12`):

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

Open: `src/node/scheduler.puck` stores unsigned local prepare and report bodies with `node` zero and posts neither.

## 7. Device events

The platform thread writes raw events into a 64-aligned SPSC ring (`u32 capacity` power of two at 0, `u32 0` at 4,
`u64 written` at 8, `u64 read` at 16, 40 zero bytes at 24, and `events[capacity]` `{u16 kind, u16 code, u32 device,
i32 value, u32 milliseconds}` at 64). The platform writes nothing while `capacity` is zero and drops events when
`written - read = capacity`; `milliseconds` counts modulo 2^32 since the `os` module opened.

| Kind | Code | Value |
|---|---|---|
| 1 pad axis / trigger | `0, 1` left x/y, `3, 4` right x/y; `2, 5` triggers | axes `-32767..32767` (+y down); triggers `0..32767` |
| 2 pad button | Linux evdev `0x130`–`0x13f`, D-pad `0x220`–`0x223` | `1` down, `0` up |
| 3 key | platform key code (Win32 virtual key on Windows) | `1` down (once per press), `0` up |
| 4 text | UTF-8 byte count `1..4` | one scalar in memory order, unused bytes zero |
| 5 pointer / wheel | `0` client position; `1` vertical, `2` horizontal wheel | signed `x` low 16 and `y` high 16; signed wheel delta |
| 6 pointer button | `1` left, `2` right, `3` middle, `4` X1, `5` X2 | `1` down, `0` up |
| 7 window | `1` size; `2` close | `width × 2^16 + height`; `0` |

Focus loss or controller disconnect releases held controls, and pads continue polling while the window is dragged or
minimized. Pads are numbered in first-seen order (`n → seat n`), with `Stick` taking left axes and buttons
`0x130..0x13f` (`bit = code - 0x130`). Open: `src/os/linux/linux.puck` emits window events (dropped when full), four
stick axes and buttons `0x130..0x13f` from one evdev pad only.

## Refusals

| Code | Text |
|---|---|
| `INP02` | `TickInput flags are {flags}; only bit 0 (switch) is defined, so clear the others` |
| `INP04` | `seat {seat} has {length} command bytes but its layout is {size}; quantize the command to the seat's type` |
| `INP05` | `seat {seat}'s command is all zero bytes, which is the absent command; omit it` |
| `INP07` | `port {port}'s sample has {length} bytes but its record is {size}; record the whole export record` |
| `INP08` | `port {port}'s event seq {seq} does not follow {floor}, or exceeds the capacity {capacity}, or has {length} bytes over {max}; record only the next events, in order` |
| `INP09` | `port {port}'s acknowledgement {floor} is not above {acked} and below {next}; record only new floors` |
| `INP10` | `TickInput has {n} bytes after its end; nothing follows the acknowledgements` |
| `INP11` | `the stream's tick {tick} does not follow {previous}; ticks are consecutive from 1` |
| `INP13` | `prepare status {status} must be 1 (ready, with no reason) or 2 (refused, with a reason); write the prepare as spec/input.md §6 does` |
| `INP14` | `{what} is not a value of its type ({reason}); quantize it to the type (an axis to [-32767, 32767]) before recording it` |
| `INP15` | `port {port} changes destination with {n} events pending; wait for their acknowledgement before re-routing` |
| `INP16` | `port {port}'s event comes from {sender}, not its source {source}; record events from the port's source only` |
| `INP21` | `the recording's tick {tick} holds {what}; a recording holds commands only, so record the seats and let the authority seal the rest` |

Other input refusal codes (`Input.cs`, `P384Signature.cs`): `INP01`, `INP03`, `INP06`, `INP12`, `INP17`, `INP18`,
`INP19`, `INP20`.

## Vectors

[`input/`](vectors/README.md#input) (`in.port-state` and `in.peer` supply pre-route `EventState` to `TickInput.Check`),
[`recording/`](vectors/README.md#recording), [`chain/`](vectors/README.md#chain), [`lease/`](vectors/README.md#lease),
[`checkpoint/`](vectors/README.md#checkpoint), [`prepare/`](vectors/README.md#prepare) and
[`report/`](vectors/README.md#report) (signed under the public test keys of `spec/release.md`, node scalar
`SHA-384(tag("puck.test.node.ecdsa"))`).
