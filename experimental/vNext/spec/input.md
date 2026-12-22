# Input

## 1. Identities

```
identity = federation[32] ‖ maker[32] ‖ family[64] ‖ nonce[16]           (144 bytes, src/std/identities.puck)
WorldId  = SHA-256(tag("puck.world.v2") ‖ identity)
NodeId   = SHA-256(97-byte SEC1 P-384 public key)
```

`federation` names the [root key](release.md#0-signatures-and-names). Pad the family
(1 to 64 UTF-8 bytes without spaces) with zeros. A standalone world has a zero maker
and draws its nonce once. For local play `puckc run` pads eight random hex digits or
the 1 to 32 digits of `--seed` on the right with zeros. A [started world](#a-question-that-starts-a-world)
derives both maker and nonce from the question.

## 2. `TickInput`

Each tick has one record. Tick numbers start at 1. Reject truncation, trailing bytes,
duplicates and entries out of order.

```
u64  tick
u8   flags                   bit 0: a switch follows; bit 1: the tick failed, only in the last record of a recording;
                             every other bit zero (INP02)
D    switch plan             only with bit 0: full hash of the plan that the world took since its last tick (spec/plan.md §2)
u16  n, routes[n]            {u16 port, D world}: the world that a port is bound to from this tick on, or zero for none (INP06);
                             sorted by port, unique. Ports that ask count on after the plan's sampled ports
u16  n, players[n]           {u16 seat, u32 place, u64 mark}: who has the place from this tick on, or zero for nobody (§7);
                             sorted by seat and place, unique
u16  n, commands[n]          {u16 seat, u16 length, bytes}: sorted by seat, unique; length = seat layout size (INP04);
                             all-zero commands are omitted (INP05)
u16  n, samples[n]           {u16 port, u64 sender tick, u32 length, bytes}: sorted by port, unique; length = record size (INP07)
u16  n, askers[n]            {u16 function, u32 asker, D world, u32 place}: the row that a place of another world has from this
                             tick on, sorted by function and asker, unique
u16  n, questions[n]         {u16 function, u32 asker, u64 number, u64 mark, u32 length, bytes}: in the order of their decision,
                             one for each function and asker; the mark is that of the player who comes along (§7) or zero;
                             bytes = the optional question (INP07)
u16  n, answers[n]           {u16 ask, u32 place, u64 number, u32 length, bytes}: sorted by ask and place, unique;
                             bytes = the optional answer (INP07)
```

Indices start at zero. Check indices, kinds and [payloads](layout.md#8-restore)
against the plan for this tick before copying.

A **recording** begins at tick 1, has no gaps and excludes switches.

```
recording = tag("puck.recording.v2") ‖ identity[144] ‖ TickInput_1 ‖ TickInput_2 ‖ …
```

`puck run --record` keeps whole ticks up to 16 MiB. [Playback](release.md#installed-worlds-and-replays)
needs no peers. The recording supplies their samples, questions and answers.
Replay with the same genesis plan, epoch and separately sealed switches to reproduce the chain.

Only the final record may mark failure. That tick adds no chain link.
Stop there even if the tick succeeds on replay. A memory fault can depend on the machine.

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
checkpoint  = "puck.checkpoint.v5" zero-padded to 20 ‖ u32 epoch ‖ u64 tick ‖ u64 moment ‖ u64 quiet ‖ identity[144] ‖ chain[32] ‖ plan[32] ‖ state[16] ‖ snapshot[32]        (304 bytes)
```

Sign only the body. Hash the entire signed lease. Apply the
[signature rules](release.md#0-signatures-and-names).
The owner signs epoch 0 from tick 1 with zero checkpoint and previous lease.
Only the previous holder signs epoch `e + 1`, naming its last checkpoint, previous lease and next tick.

A checkpoint describes state after its tick. Reject other versions
(`INP01`, `NOD16`). The snapshot name is the content digest of
`tag("puck.save.v1") ‖ world[32] ‖ u64 tick ‖ arena`. With the 53-byte prefix no two checkpoints share a
snapshot, so that [each can be deleted alone](release.md#installed-worlds-and-replays). `state` covers only the arena.

**Resume.** Load the [boot checkpoint](abi.md#entry-points), its plan and snapshot.
Adopt its chain and epoch. Continue at `tick + 1`.

- On damage, absence, a wrong world, an invalid arena, a state hash mismatch or a refused plan,
  try `older`. Stop if no save restores. Never silently restart a played world.
- On a held file, network failure or shortage of pages or pool space, retry for up to 15 s.
  Then stop with both saves intact. Falling back on a transient error could fork the world.
- A save [holds all worlds or none](release.md#installed-worlds-and-replays), so they resume at one
  instant. If one falls back to `older`, roll back every world whose last tick came after that
  instant, one save, to genesis if it has only its first save. Where that is not enough, log the
  mismatch and continue.
- The game has one clock, in nanoseconds of play. The tick with `moment` `m` comes `(m - 1) / rate`
  seconds after the game began, so a world that has ticked since then has `m = t`.
  The game goes on after the last saved instant. A world whose next tick would come before
  that goes on at the first instant of its rate after it. So does one that a question started,
  one that had stopped, and one with a new rate. Beyond 250 ms of lag, delay every world equally.
- Resume replay at the next record, skipping past scheduled switches. Device worlds
  with changed boot plans [switch together](plan.md#4-one-tick-in-order).

## 5. Ports

A port samples an [export](lang.md#ports) or asks for a function. Each authority
copies what arrives into sealed input. Worlds share no mutable state.

**Instants.** Seal all due worlds before ticking any. Each sees the last completed tick
of its peers. A world exports nothing until its first tick. Fresh worlds start together.
A fixed run ends after the entire instant in which the first world reaches the requested count.

Bind `W.x` to the first standalone `W` in [boot order](abi.md#entry-points).
Use its export only if the name and layouts match. Omit unchanged routes and already sampled ticks.
A [stopped](plan.md#a-tick-that-fails) sender clears a sampled port. An ask stays bound.

Apply input in [tick order](plan.md#4-one-tick-in-order).

1. Clear seats and last tick's answers.
2. Apply routes. A changed binding clears the sampled record and `sender_tick`.
   An open question follows its new route.
3. Seat [players](#7-devices-and-players). Copy commands, samples with their ticks, and answers.
4. Run `begin` where due, decide questions in list order, then run tick functions.

### Reading a state field

For a field of type `T` and alignment `a`, [`_world`](layout.md#6-the-world-arena) holds

```
0                 D    sender       (the world that the port is bound to, zero for none)
32                u64  sender_tick  (0 before the first sample)
round(40, a)      T?   record       (`none` before the first sample; the value begins a bytes after the tag)
```

### Asking for a function

A port that asks has one or more **places**, as many as the module's input declares, and each
place has one question at a time. An **asker** is one place of one world. The deciding world has as
many rows as the range of the function's `asker` parameter, and an asker has one while it needs it.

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

The question number is the tick that asked it. It grows even across removal and
redeclaration of a port.

1. `ask` returns false while `waits`. Otherwise store the question, set `waits`
   and fill in `asked` at the end of the tick.
2. At its next instant the deciding world takes questions with `asked > decided`,
   grouped by function. Shuffle each group each tick so no asker always comes first.
   Use Fisher–Yates with the low 64 bits of XXH3-128 over the deciding world's ID,
   tick and list index (both `u64`). A new asker gets a row, whose index is `asker`. With no row, wait.
3. A script takes only the first question while idle. Other questions wait even
   if sealed together. Keep `runs` until the tick in which the script returns.
   If an edit stops it, clear `runs` and set `decided` to the question number
   minus one so the question comes again.
4. At its next instant the asker accepts a matching decision (`decided == asked`)
   with a result if required. Copy the number to `answered` and clear `waits`.

A row has to stay from the decision until its asker has the answer, and as long as a player has
the place that goes with it. A new asker gets a free row first, then one of a world that is gone,
then any other that need not stay. If the player from a place is still there when that place asks again,
the question gets another row, and the first one belongs to no asker any more.
The input names the row, and a row that is given away keeps nothing of its last asker.

The next question acknowledges the last answer. At equal rates a question from tick `t`
normally gets its answer at `t + 2`. A question waits across saves if the peer stops
or is absent. A decision made before a stop still arrives.

### A question that starts a world

Each open [`new W.x`](lang.md#ports) question owns one world. It inherits the
federation, family and initial plan of `W`. Its maker is the asking world's ID.
Take the first 16 bytes of this digest for the nonce. `source` is the text `W.x`.

```
SHA-256(tag("puck.started.v1") ‖ maker ‖ u32 length of source ‖ u32 place ‖ u64 number ‖ source)
```

- The standalone `W` serves as a pattern. It takes edits with its instances
  and resumes ticking when no port starts worlds from it.
- The first tick comes with the [next instant](#4-lease-and-checkpoint) of its own rate. Fixed runs wait for preparation.
  Live play may defer the start for lack of space or when worlds use over 75% of the time.
- Resolve ports and asks through the maker and its ancestors first, then standalone worlds.
- Stop ticking on the answer. Remove the world and its descendants when the question closes,
  and with them the questions that they have open.

The first save adds the world to the [index](release.md#4-the-install-record-and-the-selector).
The save in which the maker no longer has the question takes it out.

| Maker's save | Started world's save | On resume |
|---|---|---|
| Question open | Present | Continue and redeliver any answer |
| Question open | Absent | Start again from genesis |
| No such open question | Present | Remove the world |

If the maker cannot run, keep the saves and wait. A recording still plays alone.

### A world for each key

A question to a world [with a key](lang.md#ports) goes to the world whose nonce is the
first 16 bytes of this digest. The key is the parameter's bytes in the question. The
maker is the standalone world of the family, which serves as a pattern as above.

```
SHA-256(tag("puck.keyed.v1") ‖ key)
```

The first question with a key starts its world as `new` does. This world stays after
the answer. The asker keeps no route to it: the question names it.

Once no question to it has been open and no player [has been there](#where-a-player-is) for as long as its family says (`for 300 seconds` behind
the key, 60 s without it; `quiet` of its checkpoint counts the ticks) and it waits for no answer itself, the world rests: it ticks no more. The next
save marks it as asleep in the [index](release.md#4-the-install-record-and-the-selector),
and then the node gives back its memory and its place in the table. A launch does not run
a world that is asleep, however many there are.

The next question with its key wakes it. It goes on from its last tick, with the first
instant after the question, whether it was still in memory or not, so its own ticks tell
it nothing of how long it slept. Its place as an asker of others can have gone to another
world meanwhile. If it slept through edits, it [takes them all](plan.md#6-migration-programs)
before it ticks, and today's plan answers the question that woke it. As long as it cannot, it
stays as it was saved and its questions wait, but the edits of the others do not wait for it.
If the others fell back to the save before (§4) and it was saved after that, it does too.
If its own newest save is damaged, it goes on from the one before. The others cannot go back
with it as they do at a launch, so they keep the answers that it gave after that. If both are
damaged, it does not start, its questions wait, and its entry stays for the day the files are back.

### Handing a thing over

Use a question for a transfer. A sample can skip the tick of the handover.
In the [meadow](../worlds/meadow/meadow.puck), the receiving world accepts a sheep
or refuses it. The sender drops its copy only on acceptance. Give the sheep a stable
identity if a third world follows it. A [player goes along](#players-who-go-over) with their
device where the receiving world says so. Otherwise they stay with the sender.

The row and question number suppress repeats, and both worlds [resume](#4-lease-and-checkpoint)
at one instant. Independent rollback on two machines can still lose the sheep
if the receiver has acknowledged it without saving.

### Under an edit

The composer checks both ends of a port. [Local play](../bootstrap/Compiler/README.md#playing-worlds)
offers the plans as [one edit](plan.md#4-one-tick-in-order). Drain decided answers
without deciding new questions. A running script does not delay the edit.
Stopped worlds take answers on recovery. A changed question type can lose that answer.
See [what migrates](layout.md#7-zeroing-and-what-migrations-derive).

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

## 7. Devices and players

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

Assign each pad the first free slot of four until disconnect. Each slot is one **player** of this
machine, with a device or without one. Only recordings admit seats of other records (`NOD03`).

- [`Gamepads.Gamepad`](../src/std/gamepads.puck) has one place. At each tick convert
  the left axes to `fixed64` by [`snorm16`](arithmetic.md#conversions)
  and map buttons `0x130..0x13f` to bits `code − 0x130`. Omit a resting stick.
- `[Gamepads.Gamepad?; n]` has n places. One without a player, or whose player has no device,
  gives `none`. A connected pad at rest is present. Omit the command only when all are empty.

### Where a player is

A player has one place of one seat in one world at a time, and keeps it without a device. A pad that
is plugged in goes to the first slot without one, so to where that player is. The first time, the
player gets the first free place, in plan order, of the world that is first in the
[boot order](abi.md#entry-points) of those that run by themselves. Without a free place there, the player
waits for one. Nobody else gets anything from the devices, so a second world that runs by itself has no
player until one goes over. The window shows the world where the player of slot 0 is, and before there is one,
the first world that runs by itself. A world that plays a recording has the players of the recording, and none of
this machine. It is only shown if no other world runs by itself.

`_world` keeps a `u64` for each place of a [seat](layout.md#6-the-world-arena), its **mark**:

```
mark = 256 × moves + 1 + slot, or zero for a place without a player
```

`moves` grows by one with each place that the player gets. The marks in the states of all worlds
that run say where the players are. If two name one player, the greater is right, and the next input of
the other world takes its mark away. That is so in the ticks after a move, and when a world goes
back to an earlier save. If none names the player, because the only world with the mark is gone or went back to a time
before the move, the player gets a place as at first, with more `moves` than before. So a player is
never in two places and never in none, whichever worlds were lost.

### Players who go over

`seat pads from enter` in the head of a world lets players in through its exported function `enter`.
The seat has a place for each asker: the player who comes with a question of asker `who` gets `pads[who]`.

1. A question at place `i` of a port takes the player at place `i` of the asking world's own seat along. This seat
   gives the same record and has as many places as the port. A world without such a seat brings nobody, and
   neither does a place without a player. Of two open questions at one place the earlier one takes the
   player.
2. From the tick after the question up to the one with the answer the player stays with the asker, and the
   device is at rest: the place holds a record of zeros, and `none` only without a device.
3. If the function answers `true`, or a value for a result `T?`, the deciding world sets the mark in the
   same tick, with one more in `moves`. It reads the device from its next tick on, and the asker from
   the tick with the answer on no more. With `false` or `none` the player stays with the asker.

The place stays taken until the player leaves in the same way. While all places are taken, the node itself
answers each question to the function with `false` or `none`, and the world does not hear of it. A world with a [key](#a-world-for-each-key)
does not rest while it has a player.
