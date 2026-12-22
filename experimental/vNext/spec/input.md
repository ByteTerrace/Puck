# Input

## 1. Identities

```
identity = federation[32] ‖ maker[32] ‖ family[64] ‖ nonce[16]           (144 bytes, src/std/identities.puck)
WorldId  = SHA-256(tag("puck.world.v2") ‖ identity)
NodeId   = SHA-256(97-byte SEC1 P-384 public key)
```

`federation` names the [root key](release.md#0-signatures-and-names).
`maker` is the `WorldId` of the world whose question [started this one](#a-question-that-starts-a-world), or zero
for a world that runs by itself. Pad `family` (1 to 64
UTF-8 bytes without spaces) with zeros. Draw the random 16-byte `nonce`
once at genesis. That of a started world follows from its question. For local play, `puckc run` pads eight random hex digits
or the 1 to 32 digits of `--dice` on the right with zeros. Install and
boot records, recordings and checkpoints store the identity alone.

## 2. `TickInput`

Ticks start at 1 with one record each. Truncation gives `INP01`, trailing bytes `INP10`
and duplicate or unsorted entries `INP03`.

```
u64  tick
u8   flags                   bit 0: a switch follows; bit 1: the tick failed, only in the last record of a recording;
                             every other bit zero (INP02)
D    switch plan             only with bit 0: full hash of the plan that the world took since its last tick (spec/plan.md §2)
u16  n, routes[n]            {u16 port, D world}: the world that a port is bound to from this tick on, or zero for none (INP06);
                             sorted by port, unique. Ports that ask count on after the plan's sampled ports
u16  n, commands[n]          {u16 seat, u16 length, bytes}: sorted by seat, unique; length = seat layout size (INP04);
                             all-zero commands are omitted (INP05)
u16  n, samples[n]           {u16 port, u64 sender tick, u32 length, bytes}: sorted by port, unique; length = record size (INP07)
u16  n, askers[n]            {u16 function, u32 asker, D world, u32 place}: the row that a place of another world has from this
                             tick on, sorted by function and asker, unique
u16  n, questions[n]         {u16 function, u32 asker, u64 number, u32 length, bytes}: in the order of their decision,
                             one for each function and asker; bytes = the optional question (INP07)
u16  n, answers[n]           {u16 ask, u32 place, u64 number, u32 length, bytes}: sorted by ask and place, unique;
                             bytes = the optional answer (INP07)
```

Seat and port indices start at zero in the plan that the tick runs. The reader checks
indices and kinds (`INP06`) and [payloads](layout.md#8-restore) (`INP14`)
before copying.

A **recording** captures all that reached a world from tick 1 without gaps (`INP11`), except switches (`INP21`):

```
recording = tag("puck.recording.v2") ‖ identity[144] ‖ TickInput_1 ‖ TickInput_2 ‖ …
```

`puck run --record` captures device commands and what [ports](#5-ports) took from genesis through
the last tick fitting in 16 MiB. A recording of a world that [stopped](plan.md#a-tick-that-fails)
ends with the tick that failed, and says so in bit 1 of its flags. The chain has no link for that tick. On successful allocation the
node stores the recording at exit and logs its length and content digest.
[Playback](release.md#installed-worlds-and-replays) uses record `t` for
tick `t` and stops after the last. A tick that failed fails there too: a loop at its iteration limit and a failed
division follow from state and input alone. A memory access can depend on the machine, so a world also stops
at such a record if the tick completes in the replay, and the node logs that. It needs no other world, for the recording
holds their samples, questions and answers. With one authority at epoch 0, the same genesis plan
and separately sealed switches, every chain and state hash repeats. A reader checks each record against
the plan that plays it.

## 3. The chain

```
chain_0 = SHA-256(tag("puck.chain.genesis.v1") ‖ world[32] ‖ genesis plan[32])
chain_t = SHA-256(tag("puck.chain.v1") ‖ chain_{t-1} ‖ world[32] ‖ u32 epoch ‖ u64 t ‖ plan_t[32] ‖ u32 n ‖ TickInput_t[n])
```

`TickInput_t` begins with the expected nonzero successor tick t (`INP11`).
`plan_t` is the [plan that ran](plan.md#4-one-tick-in-order).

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
- Worlds that [ask each other](#asking-for-a-function) must resume from one instant. Else a world could keep what
  another one gave it while that one still has it. Before the first tick the node compares each ask with the
  row that answers it. If a world has an answer that the other has not given, or has decided a question of a later tick
  than the other's save, the world that is ahead goes on from `older`, or from genesis if
  its only save is refused, and the node logs it. If neither save fits, the node logs that and both go on.
- Tick `t + 1` of a world is due `t / rate` seconds after its beginning. If the last tick of every resumed world
  comes before the next tick of every other one, their saves are of one instant: each world goes on as far apart from
  the others as it was, so two runs one after the other end as one long run does. Else the node logs that the saves are
  not of one instant, and all worlds tick at once. This is also so if a world had [stopped](plan.md#a-tick-that-fails), and once a plan has changed the rate of a world, since a
  checkpoint does not record when that was. A node that falls more than 250 ms behind delays all its worlds by the same
  time.
- Resume replay at the next record, skipping past scheduled switches. For devices, the worlds whose boot plan
  is another one [switch together](plan.md#4-one-tick-in-order).

## 5. Ports

A port connects a world to an [export](lang.md#ports) of another one: it reads
a state field, or asks for a function. The worlds share no memory. Each world's
authority copies what reached it into its own sealed input, so a world's state
depends on its input alone, wherever the other world runs.

**Instants.** At one instant, every world of the node whose tick is due seals its
input before any of them ticks. A world thus sees another one as its last tick
before that instant left it, and the order in which the worlds of an instant run
changes nothing. They run [side by side](abi.md#8-a-loop-on-several-cores) if that is worth the waking of other cores. A world that has not ticked has exported nothing.

Worlds without a save that start with the node tick for the first time at one instant. A run of a
given number of ticks (`puckc run --ticks n`) ends after the instant of the fastest
world's `n`th tick, when each slower world has had every tick that was due by then.

A tick applies its input in this order.

1. Clear [seats](layout.md#8-restore), which must admit all zeros, and the answers
   of the last tick.
2. Apply routes. An unchanged world preserves state. Another one, or none, clears a sampled
   record and its `sender_tick`. An open question stays and goes to the new world.
3. Copy commands, samples with their ticks, and answers.
4. Run `begin` where [it is due](plan.md#4-one-tick-in-order), and then the functions
   that the questions ask for, one after another in the order of the list. The
   ticks follow.

A port `name from W.x` is bound to the first world of family `W` in the node that runs by itself, in the
order of the [boot record](abi.md#entry-points), if its running plan exports `x` with
the port's layouts. If that world has [stopped](plan.md#a-tick-that-fails), a port that reads a state field is bound to none, which clears
its record, until the world ticks again. Otherwise the port keeps what it holds, and the node logs it (`NOD30`) if that
world runs. The input omits a route or a sample that `_world` holds already.

### Reading a state field

For a field of type `T` and alignment `a`, [`_world`](layout.md#6-the-world-arena) holds

```
0                 D    sender       (the world that the port is bound to, zero for none)
32                u64  sender_tick  (0 before the first sample)
round(40, a)      T?   record       (`none` before the first sample; the value begins a bytes after the tag)
```

### Asking for a function

A port that asks has one or more **places**, as many as the module's input declares, and each
place has one question at a time. An **asker** is one place of one world. The deciding world has a
row for each asker, up to the range of the function's `asker` parameter.

```
ask, in the asking world                     row, in the deciding world
0    D     world     (bound to)              0    D     world    (asking, zero while free)
32   record[places], each:                   32   u64   decided  (the last question decided)
  0    u64   asked     (its last question)   40   u32   place    (of the asking world)
  8    u64   answered  (the last answered)   ..   R?    answer   (to that question)
  16   bool  waits     (true until answered)
  ..   R?    answer    (in one tick only)
  ..   Q?    question
```

The row of a [script](lang.md#ports), which answers when it returns, has a `bool runs` at 44, before the answer.

`Q` is a struct of the function's parameters after `&State` without the `asker`, and
`R` its result. Without parameters or a result that member is absent, and its bytes in
the input are empty.

A question's number is the tick that asked it. It only grows, even if the port is removed and
declared again.

- **Ask.** `ask` returns false while `waits`. Otherwise it stores the question and sets `waits`.
  At the end of the tick the node sets `asked` of a new question.
- **Decide.** A question is new while `asked` exceeds `decided`. The deciding world
  takes all new questions at its next instant, function after function. For every tick the node
  shuffles the questions of a function anew (Fisher and Yates, drawing from the XXH3 of the
  deciding world's id, the tick and the place in the list), so nobody always comes first. An
  asker without a row takes the first free one and keeps it. Its index is the `asker`. While no
  row is free its question waits.
- **Decide later.** A script takes a question only while none of its rows has `runs`. It starts, and the row has `runs`
  until the end of the tick in which it returns. Then the row has the answer. If an edit stopped the script, there is no answer, `runs` is false and
  `decided` one less than the question, which is new again. All other questions wait. The input can hold several
  of them if the script was free when it was sealed. The first one is taken, and the others come again.
- **Answer.** At its next instant the asking world takes the answer in a row whose `decided`
  is its `asked` and that has an answer, if there is a result, copies that number to `answered` and clears `waits`.

So a question is decided once and answered once, and neither world needs a queue or an
acknowledgement: the next question tells that the last answer arrived. This is the call
of Birrell and Nelson, *Implementing Remote Procedure Calls* (1984), and the slot of
NFSv4.1 (RFC 8881 §2.10.6). At equal rates the answer to a question of tick `t` arrives
in tick `t + 2`. A question to a world that is stopped or absent waits, across saves, until that
world runs again. An answer that a world decided before it stopped still arrives, because its state keeps the decision.

### A question that starts a world

Each open question of a port with [`new`](lang.md#ports) has a world of its own, which lives as long as the question is open.
Everything else about the question is as above.

- **Name.** The world has the federation and family of the one that the port names, the asking world as `maker`, and as nonce
  the first 16 bytes of `SHA-256(tag("puck.started.v1") ‖ maker ‖ u32 length of source ‖ u32 place ‖ u64 number ‖ source)`, where
  `source` is the text `W.x` of the port and `number` that of the question. So the same question starts the same world with the same dice.
- **Start.** After the instant of the question the worker prepares the world from genesis with the plan that `W` has.
  Its first tick is due with the next tick of the world that asked. In play that can be a few instants later. A run of a given number of ticks
  waits for it. While the node has no place or memory for the world, or in play its worlds take more than three quarters of the time,
  the question waits, and the node logs it once a minute (`NOD33`).
- **The pattern.** While a port of a running world has `new W.x`, the world of family `W` that runs by itself does not
  tick. It takes every edit, and the started worlds take the same edit at the same instant. Once no port has `new` for it, it ticks.
- **Its ports.** In a started world, `W.x` names the world that asked if that is of family `W`, or else the one that started that one,
  and so on. After those come the worlds that run by themselves.
- **End.** With the answer it ticks no more. It leaves the node once the asking world has taken the answer or has no such question any
  more, and so do the worlds that it started.
- **Saves.** The first save of a started world adds it to the [install record](release.md#4-the-install-record-and-the-selector). It
  leaves the record once a save of the asking world no longer has the question. A crash between two saves leaves one of these:

| The save of the asking world | That of the started world | On resume |
|---|---|---|
| has the question | there | it goes on from its save. If it has answered, the answer arrives again |
| has the question | none | it starts again from genesis |
| has the answer, or no such question yet | there | it leaves |

- **Resume.** A started world is taken to have begun with the instant after its question. If its save does not fit that, it goes on with the next tick of
  the asking world. If that one does not run, it does not either, and keeps its saves.
- **Recordings.** The recording of a started world plays without the one that asked.

When a node has no place left, that of a saved world becomes free with the next save. So the tick at which a waiting question starts its world
then depends on the machine.

### Handing a thing over

With a question a body, card or item can move from one world to another today, as the
[meadow](../worlds/meadow/meadow.puck) does. The question carries it, the deciding world
takes it into its state or refuses it, and the asking world drops its own copy on the answer.
The rows and numbers above make that happen exactly once, and [one instant](#4-lease-and-checkpoint)
for all saves keeps it so after a crash. This is missing:

| Missing | Until then |
|---|---|
| Arrays in a question, such as what a body carries | give it members `first`, `second`, ... |
| The player: a seat stays with its world and does not follow the body | the first world keeps the seat and exports it |
| An address: a third world that reads the body does not learn where it went | give the body a number, and look for it in both worlds |
| An open side: every port names a world | end the world with a fence |
| Rows that become free: an asker keeps its row for good | give `asker` room for all places that will ever ask |
| Two machines: a crash there restores one world alone, to an earlier instant than the other | nothing; the asking world must keep the thing until the other one has saved it |

### Under an edit

Each world has its own plan, so the two sides of a port can change only together. The composer
checks the ports of all worlds that it composes against the exports they name, and
[`puckc run`](../bootstrap/Compiler/README.md#playing-worlds) hands the plans over as one edit. The
node [switches all of its worlds between two ticks, or none](plan.md#4-one-tick-in-order). Before
that every decided answer arrives, and no new question is decided meanwhile. An edit does not wait for a script that runs. A world that has stopped takes its answers when it goes on. If the
edit changed the types of its question, that answer is lost.
[Layout §7](layout.md#7-zeroing-and-what-migrations-derive) says what a port, ask and row carry over.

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
(`NOD15`). Offers at the same time are one edit: if a world refuses its plan, the others refuse theirs
(`NOD01`), and all keep their current plans. See [plan §4](plan.md#4-one-tick-in-order)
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

- [`Gamepads.Gamepad`](../src/std/gamepads.puck) takes one slot. At each tick convert
  the left axes to `fixed64` by [`snorm16`](arithmetic.md#conversions)
  and map buttons `0x130..0x13f` to bits `code − 0x130`. Omit a resting stick.
- `[Gamepads.Gamepad?; n]` takes n slots (1 to 4). The struct’s only
  member is `places`. An empty slot gives `none`. A connected pad at rest is
  present. Omit the command only when all places are empty.

## Example of the first tick

Take a federation of 32 bytes of `0x01`, no maker, family `slice` and a nonce of 16 zero bytes.
`WorldId` is `394082cb82369eadc429c5c0e1edd8c80bd83ed6f2529b503934a522d6e58b8a`.
At tick 1 seat 0, a `Gamepads.Gamepad`, pushes right. With no ports or switch, the 49 bytes of `TickInput` are

```text
01 00 00 00 00 00 00 00 00 00 00 01 00 00 00 18
00 00 00 01 00 00 00 00 00 00 00 00 00 00 00 00
00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
00
```

With epoch 0 and genesis plan `67fc35c1e2d4bdf56532467c27ac78d6318d02deb71764d1bed0744cfdfa5eb7`,
§3 gives `chain_1 = ed8484d7a28b817268b310dc7421089d0c0319335264263835fe943c7a433053`.
