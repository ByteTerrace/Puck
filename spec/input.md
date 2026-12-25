# Input

## 1. Identities

```
identity = federation[32] ‖ maker[32] ‖ family[64] ‖ nonce[16]           (144 bytes, src/std/contracts/identities.puck)
WorldId  = SHA-256(tag("puck.world.v2") ‖ identity)
NodeId   = SHA-256(97-byte SEC1 P-384 public key)
```

`federation` names the [root key](release.md#0-signatures-and-names). Pad the
family (1 to 64 UTF-8 bytes without spaces) with zeros. A standalone world
has a zero maker and draws its nonce once. See [questions](#a-question-that-starts-a-world)
and [keys](#a-world-for-each-key) for derived identities.

## 2. `TickInput`

Each tick has one record. Tick numbers start at 1. Reject truncation, trailing bytes,
duplicates and entries out of order.

```
u64  tick
u8   flags                   bit 0: a switch follows; bit 1: the tick failed, only in the last record of a recording;
                             every other bit zero (INP02)
D    switch plan             only with bit 0: full hash of the plan that the world took since its last tick (spec/plan.md §2)
u16  n, routes[n]            {u16 port, D world}: the world that a port is bound to from this tick on, or zero for none (INP06);
                             sorted by port, unique. Ports that ask count on after the plan's sampled ports, and data
                             after these, with its digest as the world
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

[Data](lang.md#data) has a route in the first tick if it is given, and later in a tick where it changed.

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
(`INP01`, `NOD16`). Hash `tag("puck.save.v1") ‖ world[32] ‖ u64 tick ‖ arena`
to name the snapshot. The 53-byte prefix separates identical arenas across
worlds and ticks. The [state hash](layout.md#9-the-state-hash) excludes it.
Two checkpoints of the same world at the same tick can still share a
snapshot. See [safe deletion](release.md#installed-worlds-and-replays).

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
- The game clock counts nanoseconds of play. Moment `m` falls at
  `(m − 1) / rate` seconds. Resume after the last saved instant. A new,
  restarted or rate-changed world, or one behind that instant, takes the
  first subsequent tick at its rate. Beyond 250 ms of lag delay all worlds equally.
- Resume replay at the next record, skipping past scheduled switches. Each resumed device world with a changed boot plan migrates independently; a refusal leaves only that world stopped on its saved plan ([plan §6](plan.md#6-migration-programs)).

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
3. Seat [players](#7-devices-and-players). Copy commands, samples with their ticks, askers, and answers.

### Reading a state field

For a field of type `T` and alignment `a`, [`_world`](layout.md#6-the-world-arena) holds

```
0                 D    sender       (the world that the port is bound to, zero for none)
32                u64  sender_tick  (0 before the first sample)
round(40, a)      T?   record       (`none` before the first sample; the value begins a bytes after the tag)
```

### Asking for a function

Each declared place allows one open question. The deciding world has one
row per value of the function's `asker` parameter.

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
   Use Fisher–Yates with the first 8 bytes of the canonical big-endian XXH3-128 digest (read as little-endian `u64`, i.e., byte-swapped high 64 bits) over the deciding world's ID, tick and list index (both `u64`). A new asker gets a row, whose index is `asker`. With no row, wait.
3. A script takes only the first question while idle. Other questions wait even
   if sealed together. Keep `runs` until the tick in which the script returns.
   If an edit stops it, clear `runs` and set `decided` to the question number
   minus one so the question comes again.
4. At its next instant the asker accepts a matching decision (`decided == asked`)
   with a result if required. Copy the number to `answered` and clear `waits`.

[Keep a row](../src/node/scheduler.puck) until delivery and while a player
occupies that row's seat place. If the same port place asks again while
the player remains, detach the row and assign another. Prefer a free row, then a departed
world's row, then any releasable row. Clear its contents on reassignment.
Record the choice in the input.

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
  Live play follows [admission limits](budget.md#5-node-pools-and-admission).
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

The first question starts the world. Later questions with the same key
reach it even after it answers. The asker keeps no route.

The [scheduler](../src/node/scheduler.puck) resets the quiet count on each
incoming question and every tick with a seated player. After the
[delay](lang.md#ports) the world stops ticking unless it awaits an answer.
Sleeping too soon could lose its row and repeat the question.
A save can mark it asleep only once
it has no children or recording buffer. After saving, the
node can release its memory and table entry. Launch skips sleeping worlds.

The next question resumes the world at its next instant without counting
time asleep. It may have lost its asker rows. Apply [missed edits](plan.md#6-migration-programs)
before answering. If migration fails, keep the save and pending questions.
Other worlds can still take their edits.

Follow any rollback at launch (§4). If the newest save proves damaged on
wake, use the older one. Peers keep answers they received after that save.
If neither copy works, retain the index entry and leave questions pending.

### Handing a thing over

The row and question number suppress repeats, and both worlds [resume](#4-lease-and-checkpoint)
at one instant. Independent rollback on two machines can still lose the thing
handed over if the receiver has acknowledged it without saving.

### Under an edit

Drain decided answers before switching [co-running worlds](../src/puckc/README.md#playing-worlds)
together. Decide no new questions during the drain. Running scripts do
not delay it. Stopped worlds take answers on recovery unless the
[question type changed](layout.md#7-zeroing-and-what-migrations-derive).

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
`u32 capacity` (1024, a power of two), four zero bytes, `u64 written`, `u64 read`, `bool leaves` (code 3 of a window came,
and the reader sets it back) and 39 zero bytes.
Event `n` at `64 + 16 × (n mod capacity)` is `{u16 kind, u16 code, u32 device, i32 value, u32 milliseconds}`.
Write the event before releasing `written`. Acquire that count before reading and release `read` after consumption
([memory order](pir.md#34-words-that-threads-share)). A full ring drops ordinary events. Time since open wraps at
2^32 ms and serves only for latency. Device IDs stay constant while connected. Report each pad before its first action
and once on departure. An axis or button from an unknown pad also signals arrival.

| Kind | Code | Value |
|---|---|---|
| 1 pad axis / trigger | `0, 1` left x/y, `3, 4` right x/y; `2, 5` triggers | axes `-32767..32767` (+y down); triggers `0..32767` |
| 2 pad button | Linux evdev `0x130`–`0x13f`, D-pad `0x220`–`0x223` | `1` down, `0` up |
| 3 key | the place of the key as evdev numbers it (`KEY_*`, below 256) on every system | `1` down (once per press), `0` up |
| 4 text | UTF-8 byte count `1..4` | one scalar in memory order, unused bytes zero |
| 5 pointer / wheel | `0` client position; `1` vertical, `2` horizontal wheel; `3` motion, while the world has the mouse for itself (§8) | signed `x` low 16 and `y` high 16; signed wheel delta |
| 6 pointer button | `1` left, `2` right, `3` middle, `4` X1, `5` X2 | `1` down, `0` up |
| 7 window | `1` size; `2` close; `3` it may not come back, so save now | `width × 2^16 + height`; `0`; `1` |
| 8 pad | `0` | `1` it is there, `0` it has left |

See [Windows event handling](../src/os/win/README.md#events).
Linux reports window events and up to four evdev pads (four axes and buttons
`0x130..0x13f`). If Steam Input pads `28de:11ff` exist, use only those.

Assign each pad the first free slot of four until disconnect. Each slot
represents one local player, even without a device. The keyboard and the
mouse belong to the first one, who has a device once somebody uses them,
and with a window also has a seat for them before.
Only recordings admit other seat types (`NOD03`).

- [`Gamepads.Gamepad`](../src/std/gamepads.puck) has one place. At each tick convert
  the left axes to `fixed64` by [`snorm16`](arithmetic.md#conversions)
  and map buttons `0x130..0x13f` to bits `code − 0x130`. Omit the command when axes and buttons are all zero.
- `[Gamepads.Gamepad?; n]` has n places. One without a player, or whose player has no device,
  gives `none`. A connected pad at rest is present. Omit the command only when all are empty.
- [`Mails.Box`](../src/std/mails.puck) has one place, in which no player sits: the letters that came (§9).
- [`Desks.Desk`](../src/std/desks.puck) has one place, with all that one player has at hand: keys, mouse and a pad.
  What went down and how far the mouse went counts since the last tick that took it. The cross of the pad counts as its
  left stick. Omit the command when nothing is touched.

### Where a player is

A player keeps one seat place across device changes. Assign new players
to free places in plan order in the first standalone world in
[boot order](abi.md#entry-points). If full, wait for a place there.
Other worlds receive players by transfer. The window follows slot 0,
defaulting to that first world. A replay uses recorded players only and
appears only in the absence of a standalone live world.

`_world` stores one `u64` [mark](../src/node/players.puck) per [seat place](layout.md#6-the-world-arena).

```
mark = 256 × moves + 1 + slot, or zero for a place without a player
```

Increment `moves` on assignment. After transfer or rollback, two worlds
can claim one player. The larger mark wins. Clear the other in its next
input. If no world claims the player, repeat initial assignment with
`moves` one above the last known count.

### Players who go over

`seat pads from enter` reserves one destination place `pads[who]` per asker.

1. An asking world without a seat of the destination record type brings
   nobody. Otherwise at least one such seat must match the port's place
   count. A question at place `i` carries the player, if any, at place `i`
   of the first matching seat.
   The earliest open question at that place takes precedence.
2. From the next tick until delivery, the asking world sees the device
   at rest. A connected device supplies zeros. An absent device gives `none`.
3. On `true` or a present `T?`, the deciding world sets the incremented mark
   immediately and reads the device from its next tick. The asker loses it
   on delivery. On `false` or `none`, the player stays with the asker.

The place stays occupied until another transfer. When all places are
taken, the node answers `false` or `none` without calling the world.

## 8. What a world asks of the machine

The world in the window can ask for more than its picture, by [exports](lang.md#ports) with these names. The composer
holds them to their types (`W018`), and the node reads them after each tick of that world.

| Export | Type | Meaning |
|---|---|---|
| `sound` | `[i16x2; N]` | the samples of this tick for the left and the right loudspeaker. `N` times the rate of the world is their rate, 8,000 to 192,000 in a second. |
| `mouse` | `bool` | whether the mouse is for the world alone: hidden, held in the window, and told by its motion. It takes a seat of [`Desks.Desk`](../src/std/desks.puck), and the focus. |
| `over` | `bool` | whether the game is over: the node saves and ends, as if the window was closed |
| `mail` | [`Mails.Box`](../src/std/mails.puck) | the letters that go out after this tick, and where the world wants to be reached (§9) |
| `parting` | `[u8; N]` | what the world says last, as UTF-8 up to the first zero, with colors by `ESC [ ... m` if it wants. Not the node reads it but `puckc run`, which writes it to its terminal once the node has ended. |

The tick thread puts the samples into a ring of 16,384 ([`Stages`](../src/node/stages.puck)), and the sound thread takes
them. Ticks go by the clock of the system and loudspeakers by their own, so it plays up to one part in 200 faster or
slower. It goes by what is left in the ring once the device has all that it has room for, however much that takes at
once: 8 to 16 ms are to be left just before the next tick. The device has another 25 ms ahead on Windows, 30 on Linux and
80 in a page. If a tick is late, that shrinks before anything is heard: a tick can be about 15 ms late, or 8 for a device
that takes 21 ms at once, and more in a page. From a tick to the loudspeaker a sample takes 45 to 60 ms, or 100 to 110
in a page, and what the system adds. Without samples there is silence. Runs of a counted number of ticks and nodes
without a window play nothing. What is heard never comes back into a tick.

## 9. Letters between machines

A world can send datagrams of up to 120 bytes to other machines and get theirs, 16 in a tick at most. They can get lost,
come twice or out of order, and nobody proves who sent one, so a world treats them as untrusted. The world says in its
`mail` at which UDP port it is to be reached, and whether by this machine alone. The node opens that port, and before a
tick puts what came since the last one into the seat of the type `Mails.Box`. So the letters are input like that of a
player: a recording has them, and a replay sends and needs none.

Only the world in the window can do this, or without a window the one that would be in it, and only if the node was
started with `--network` ([`puckc run --network`](../src/puckc/README.md#playing-worlds), the flag 4 of the [boot record](../src/std/contracts/boots.puck)).
A page has no UDP. There the server of the page [carries the letters](web.md#10-letters).
