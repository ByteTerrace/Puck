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

A replay refuses a recording that holds a switch in itself (`INP21`): name each with `--switch`.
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
Use its export only if the name and layouts match, else the port gets nothing (`NOD30`). Omit unchanged routes and already sampled ticks.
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

- While the world cannot start, the question waits and the log says why (`NOD33`).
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
               u32 status (1 ready with '' reason, 2 refused with non-empty reason) ‖ str reason
prepare      = prepare body ‖ str scheme ‖ u32 n ‖ sig[n]
```

After [admission](budget.md#5-node-pools-and-admission) the worker stores a ready
acknowledgement independently of [pipeline preparation](frame.md#5-the-frame-thread).
A live offer names the earliest switch tick. A scheduled switch requires that exact tick
(`NOD15`). Offers at the same time are one edit: if a world refuses its plan, the others refuse theirs
(`NOD01`), and all keep their current plans. See [plan §4](plan.md#4-one-tick-in-order)
for migration refusal. A release naming the current plan gets its original activation tick.
Rollback requires a later release.

`puckc run` offers plans by the file `edit` in the store. While that is missing, cannot be read or lacks a plan for one
of the worlds, they take no edits, and the log says so once (`NOD35`).

The report signature covers the first seven ASCII lines including each LF.
Hex is lowercase and decimal has no leading zeros. A refusal needs a nonempty
printable ASCII reason (`0x20..0x7e`). Check bytes before decoding (`INP12`). The last line holds the signature (`INP17`).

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

All that players do is one stream of events, whatever the device and the system. The thread that has the window puts them
into a ring ([`Devices`](../src/std/hands/devices.puck)), and the tick thread takes them out. Up to there everything is
presentation: clocks, drivers and layouts may differ. What goes into the input of a tick is numbers, and is recorded.

The 64-aligned ring holds `u32 capacity` (4096, a power of two), four zero bytes, `u64 written`, `u64 read`, `bool leaves`
(code 3 of a window came, and the reader sets it back), `u64 opened` at 32 (the host clock when it was opened) and 24 zero
bytes. Event `n` at `64 + 16 × (n mod capacity)` is `{u16 kind, u16 code, u32 device, i32 value, u32 microseconds}`.
Write the event before releasing `written`. Acquire that count before reading and release `read` after consumption
([memory order](pir.md#34-words-that-threads-share)). A full ring drops ordinary events, and a driver tells what it could
not tell with the next report. The time counts from `opened` on and wraps after 71 minutes. It is when the device saw the
thing, as well as anybody knows: by the clock of the device, or by that of the kernel. The number of a device is the same
whenever it comes. The keyboard, the mouse and the screen are 0.

| Kind | Code | Value |
|---|---|---|
| 1 axis | `0, 1` left x/y, `3, 4` right x/y; `2, 5` triggers | axes `-32767..32767` (+y down); triggers `0..32767` |
| 2 button | the bit of [`Gamepads.Buttons`](../src/std/hands/gamepads.puck) | `1` down, `0` up |
| 3 key | the place of the key as evdev numbers it (`KEY_*`, below 256) on every system | `1` down (once per press), `0` up |
| 4 text | UTF-8 byte count `1..4` | one scalar in memory order, unused bytes zero |
| 5 pointer / wheel | `0` client position; `1` vertical, `2` horizontal wheel; `3` motion, while the world has the mouse for itself (§8) | signed `x` low 16 and `y` high 16; signed wheel delta, 120 for a step |
| 6 pointer button | `1` left, `2` right, `3` middle, `4` X1, `5` X2, up to 16 | `1` down, `0` up |
| 7 window | `1` size; `2` close; `3` it may not come back, so save now; `4` it has lost the keyboard, so let everything go | `width × 2^16 + height`; `0`; `1`; `0` |
| 8 pad | its family ([`PadFamilies`](../src/std/hands/padfamilies.puck)) | `1` it is there, `0` it has left |
| 9 contact | number `0..5`, sort `6..9` (1 mouse, 2 finger, 3 pen, 4 right touchpad, 5 left one), phase `10..11` (begins, moves, ends, is taken away) | x low 16 and y high 16, in client pixels, or in 1/65,535 of a touchpad from its upper left corner on |
| 10 force | that of the contact which comes next | up to 65,535 |
| 11 motion | `0..4` | ten numbers of 16 bits in pairs: the turn since the last one around x, y and z in 1/2^18 of a turn, the pull along each in 1/4,096 g, and the pose as a quaternion in 1/32,767. X goes to the right, y up, z to the player. |
| 12 power | 0 unknown, 1 battery, 2 charging, 3 charged, 4 plugged in and not charging | percent |
| 13 composing | `0` begins anew; else as text | the byte of the caret; a scalar of what an input method has not decided |
| 14 letter | the place of a key | the scalar that it writes on the layout of now |

### What each system gives

| | Windows | Linux | A page |
|---|---|---|---|
| DualSense and Edge, Switch Pro, Steam Controller, that of 2026 | HID | `hidraw` | what the browser maps |
| Steam Deck | through Steam as an Xbox pad | `hidraw`; under Steam its pad and the motion of the raw reports | what the browser maps |
| Xbox | XInput, and GameInput for the motors of the triggers | evdev | Gamepad interface |
| other pads | those that speak XInput | those with `BTN_SOUTH` | those that are `standard` |
| motion, touchpads, lights, trigger effects, battery | yes, with HID | yes, with `hidraw`; the battery also with evdev | none; the battery and the motion of a pad are not told |
| rumble | yes | yes | `vibrationActuator`, with triggers in Chrome and Edge |
| time of a press | the clock of the device, or 4 ms | the same, and the clock of the kernel for evdev | the time of the event, or 4 ms |
| text | `WM_CHAR` | libxkbcommon with dead keys and the compose key | a field that nobody sees |
| input methods | IMM32: what is not decided, and where the choices show | none (XIM and IBus are not spoken) | `composition*` |
| letters of the layout | `MapVirtualKey` | libxkbcommon | Chrome and Edge |
| fingers and pens | `WM_POINTER`, with force | fingers by XInput 2.2, without force | pointer events, with force |

The [drivers](../src/std/hands/drivers.puck) touch no system: bytes go in, events and bytes come out. A system layer opens
devices and moves bytes. On Linux [one rule](../src/std/hands/steaminputs.puck) says which of the ways to a controller is
taken, so that each is there once, and what may be written to one that Steam has.

For trials the variable `PUCK_HANDS` names a file that [plays all devices](../src/std/hands/rehearsals.puck) by the reports
that real ones would send, or `none` for no device at all. Nothing that somebody does at the machine is heard then. On
Linux `PUCK_DEVICES` names a folder that stands for `/` where devices are looked for, with files in the place of
`/sys/class` and pipes in that of `/dev`.

### What a tick gets

A pad goes to the player who had it before if that place is free, else to the first free one of four. So a pad that sleeps
and wakes finds its player. Each place is one local player, even without a device. The keyboard, the mouse, the screen and
what is typed belong to the first one, who has a device once somebody uses them. With a window that one also has a seat
for them before.
Only recordings admit other seat types (`NOD03`).

| Seat | What it is |
|---|---|
| [`Gamepads.Gamepad`](../src/std/hands/gamepads.puck) | A pad, whatever the player holds. For the first player the arrows and WASD are the left stick, the space bar, Enter, E and Q the buttons south, east, north and west, both Shift keys the shoulders, Z and C the triggers, Backspace and Escape the small buttons; a finger, or the mouse, is a stick around the place where it went down, a short tap is south and a second finger east. |
| [`Desks.Desk`](../src/std/hands/desks.puck) | Everything at hand as it is: keys, mouse, pad, fingers and pens, motion, the last eight presses with their time in the tick, a new letter of the layout, and which device the player took up. A finger still is a stick of its pad. |
| [`Bindings.Given`](../src/std/hands/bindings.puck) | What the player wants: up to 32 commands of the world by its table `commands` (§8), each with whether it is on, began or ended, and when in the tick it began. The first four can go in two directions. The recording has no key that somebody typed. |
| [`Typings.Words`](../src/std/hands/typings.puck) | What the first player writes, as text, and what an input method has not decided yet, as long as the world is `writing` (§8). No player sits there. |
| [`Mails.Box`](../src/std/mails.puck) | The letters that came (§9). No player sits there. |

The first three can also be `[T?; n]`, with one place for each of n players. A place without a player, or whose player has
no device, gives `none`. A connected pad at rest is present. Omit the command of a single record that is all zeros, and
that of optional ones if all are `none`. What went down since the last tick that took it counts, also if it is up again.

A binding acts by [`How`](../src/std/hands/bindings.puck): at once and as long as the control is down, as a tap, once it was
down for some time, with a second press, or as a switch. Of the rows for a control those act that ask for the most others
to be down, so Ctrl+S is no S. These times count in microseconds of the stream and not in ticks. When a world changes its
table, all commands end, and what is still held goes on only if it says where something goes.

A program that is no world takes the same stream: it opens a window by [`Os`](../src/os/os.puck), hands its ring and its
[wishes](../src/std/hands/wishes.puck) to `pump`, and reads `Connected` as the node does ([`Devices`](../src/std/hands/devices.puck)).
[`Glyphs`](../src/std/hands/glyphs.puck) has the word and the picture for a control on the device in the hands.

### Who has the hands

A window can show several *parts*: worlds of the node, views of a program that is no world, and pictures of other
programs. They are a tree. A chat in the corner of a world and a world in the corner of a chat are the same two parts after
they have traded their places. One router per node ([`Parts`](../src/std/hands/parts.puck), in `Connected.parts`) decides
for all of them. It stands behind the ring and before every seat and every reader, so nothing goes around it.

- Whoever draws the window calls `arrange` with the parts in the order in which they are drawn, the one in the main place
  first: where each lies on what is around it, and which pixels its picture has. That is all it does for the router.
  Reading back from the card is never needed: [`Mappings`](../src/std/hands/mappings.puck) says in fixed point which pixel
  of which part lies under a point.
- Each player has the hands on one part at a time, with keyboard, pad, touch and text together. Players at one window can
  have them on different ones.
- The hands go to another part by a press of the pointer on its picture, by a control of the player, or because the part
  is not shown any more. A press beside every part gives them to the main place. No part can take them or ask for them.

When the hands go over, the part before gets neutral input from that tick on: a device at rest, or none if nobody holds one.
The player keeps the place there. Its recording has that input, so a replay needs to know nothing of parts. The next part
starts with nothing in it. What was held at that moment is let go for the one and does not count for the other until it is
pressed anew, and a stick or a trigger counts again once it was near to its rest. The release of a key goes to nobody then.

A part can ask for these by its exports (§8), or a view by its [`Wishes`](../src/std/hands/wishes.puck), and has them only
while it has the hands: the pointer for itself, the motion of the pads, text with an input method, and what the pads do.

These it can never get:

- the hands, or that a player does not get them back;
- the controls of the player, below;
- what is done on another part, or that there is one;
- another program that is shown, if a world asks for that. Only a part that the player opened (`by_player`) can be one.

The *controls of the player* are bound above all parts, on the keyboard, the buttons of a mouse and those of each pad, by
a [table of the player](../src/std/hands/parts.puck): `mute`, `deafen`, `talk`, `trade`, `arrange` and `back`, and 16 more
that a program can number. They work whoever has the hands. No part hears of a press or a release of them, also if the
hands go over in between. On a screen without keys a part of the sort `control` is one: pressed, it is that command, and
the hands stay where they are. A control belongs to the player only while somebody answers its command (`answers`).
Otherwise it is an ordinary one, so a world alone in its window has the button that would trade. Commands of the player
go to the program that answers (`Devices.mine_of`) and never into a tick.

`back` returns the hands to the main place and the pointer from a part that has it for itself, which gets it again with the
next press on it. `trade` lets the part with the hands, or the next one if the main one has them, change places with
the main one, and gives all hands to that. Both are done within the stream, so the next event goes to the right one. By
default they are Ctrl+Alt+Escape, and Ctrl+Alt+Enter or a tap on the button with the sign of the maker.

What lies under the pointer without having the hands is only for who draws it (`Devices.hover`), as is a wheel that turns
over it. It never goes into a tick. A world that shows a picture on a surface of its own asks in its tick with
`Mappings.on_surface` and a ray in fixed point.

A player can sit in up to four worlds of the window, which the table below counts as different players: `slot` is
`4 × n + the place at the machine` for the `n`th of these worlds. A place is given when the hands first come there.
[`puckc run --beside`](../src/puckc/README.md#playing-worlds) makes the first four worlds that run by themselves parts. The
node shows the one in the main place, with its sound. It does not draw several at once.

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
| `mouse` | `bool` | whether the mouse is for the world alone: hidden, held in the window, and told by its motion. It takes a seat of [`Desks.Desk`](../src/std/hands/desks.puck) or `Bindings.Given`, and the focus. |
| `commands` | `[Bindings.Bind; N]` | which control does what for a seat of [`Bindings.Given`](../src/std/hands/bindings.puck). It is a part of the state, so binding anew is saved and replayed. |
| `motion` | `bool` | whether the world asks how the pads are held. Without it a desk says nothing of that. |
| `feel` | `Feels.Feel`, or `[Feels.Feel; n]` for the places of its seat | what the devices of its players do: motors, triggers that push back, lights, pulses of a touchpad. It goes on as long as the state says so, and ends 250 ms after the last tick. Each world does this for the players that it has. Without it a light shows whose pad it is. |
| `writing` | [`Typings.Writing`](../src/std/hands/typings.puck) | whether somebody writes, and where the caret is. Only then an input method takes keys, and a phone shows its keyboard. |
| `over` | `bool` | whether the game is over: the node saves and ends, as if the window was closed |
| `mail` | [`Mails.Box`](../src/std/mails.puck) | the letters that go out after this tick, and where the world wants to be reached (§9) |
| `parting` | `[u8; N]` | what the world says last, as UTF-8 up to the first zero, with colors by `ESC [ ... m` if it wants. Not the node reads it but `puckc run`, which writes it to its terminal once the node has ended. |

The tick thread puts the samples into a ring of 16,384 ([`SoundRings`](../src/std/sounds/soundrings.puck)). The sound
thread takes them as the device wants them, brings them from the rate of the world to 48,000 in a second, and hands them to
the [mix](#the-mix). Without samples there is silence. Runs of a counted number of ticks and nodes without a window play
nothing. What is heard never comes back into a tick.

Ticks go by the clock of the system and loudspeakers by their own, so it plays up to one part in 200 faster or slower. It
goes by what is left in the ring once the device has all that it has room for, however much that takes at once. That and
what the device holds are how late a tick may be before anything is heard, 13 ms at least:

| | The device holds | Left in the ring just before the next tick |
|---|---|---|
| Windows | 20 ms, filled at its own event | 7.5 to 15 ms |
| Linux | 30 ms, or 25 with a microphone; somebody looks every 3 ms | 7 to 15 ms, or 12 to 20 |
| a page | 80 ms, or 20 in a talk | 7.5 to 15 ms, or 12 to 20 |

From a tick to the card a sample takes on the average 46 to 53 ms on Windows and 57 to 65 on Linux, more for longer ticks,
and what the card adds. [Trials](../tests/soundtrials/card_trials.puck) with a made-up card measure that.

### The mix

What is heard is made in one place, [`Mixes`](../src/std/sounds/mixes.puck): the sound of a world and the
[voices](voice.md#7-sound) of friends, 48,000 frames of two floats in a second. It goes to the one device layer of the engine,
[`SoundWays`](../src/os/soundways.puck), which each system fills in: [Windows](../src/os/win/winsounds.puck),
[Linux](../src/os/linux/linuxsounds.puck) and [the web](../src/os/web/websounds.puck). A node never opens a microphone.

A node has a world and no voices. While its world is [beside a circle](presenter.md#4-sound) and somebody talks, the voice
program takes the samples of the world into its own mix, and the node plays nothing itself. Both share memory for that
([`SoundLinks`](../src/os/soundlinks.puck)): `Local\puck.sound.<process>` on Windows and `/dev/shm/puck.sound.<process>`
on Linux, with the number of the process of the node. Whoever mixes makes it, for this user alone, and says all the time that
it is there. If it does not for 100 ms, the node plays by itself again. In a page the frame of the world gives its samples
to the page around it. The numbers in there are believed by neither side.

## 9. Letters between machines

A world can send datagrams of up to 120 bytes to other machines and get theirs, 16 in a tick at most. They can get lost,
come twice or out of order, and nobody proves who sent one, so a world treats them as untrusted. The world says in its
`mail` at which UDP port it is to be reached, and whether by this machine alone. The node opens that port, and before a
tick puts what came since the last one into the seat of the type `Mails.Box`. So the letters are input like that of a
player: a recording has them, and a replay sends and needs none.

Only the world in the window can do this, or without a window the one that would be in it, and only if the node was
started with `--network` ([`puckc run --network`](../src/puckc/README.md#playing-worlds), the flag 4 of the [boot record](../src/std/contracts/boots.puck)).
A page has no UDP. There the server of the page [carries the letters](web.md#10-letters).
