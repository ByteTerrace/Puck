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
u8   flags                   bit 0: a switch follows; bit 1: the tick failed, only in the last record of a replay;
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
                             the functions sorted, one for each function and asker (INP03);
                             the mark is that of the player who comes along (§7) or zero;
                             bytes = the optional question (INP07)
u16  n, answers[n]           {u16 ask, u32 place, u64 number, u32 length, bytes}: sorted by ask and place, unique;
                             bytes = the optional answer (INP07)
```

[Data](lang.md#data) has a route in the first tick if it is given, and later in a tick where it changed. Zero says that
nothing is given, and a world [plays on with that](#data-of-a-replay).

The world of an asker is `puck.console.v1` with zeros behind it for a question from the [console](console.md#3-questions-in-the-input-of-a-tick).

Indices start at zero. Check indices, kinds and [payloads](layout.md#8-restore)
against the plan for this tick before copying.

A [replay](#10-replays) in bytes has the records of one world from tick 1 on. It has no gaps and excludes switches.
Whoever reads one goes over [all of its ticks](../src/std/contracts/identities.puck) before the first runs, also over
those before a checkpoint and behind a scheduled switch: each has the number that comes next (`INP11`) and no flag beside
those above (`INP02`).
`rules` names the [rules](plan.md#the-rules) by which the world played.

```
replay = tag("puck.replay.v1") ‖ identity[144] ‖ rules[32] ‖ TickInput_1 ‖ TickInput_2 ‖ …
```

The node refuses a replay that holds a switch in itself (`INP21`): name each with `--switch`.
`--record` keeps whole ticks up to 16 MiB, or 256 KiB of a world that a question began. [Such a replay](release.md#installed-worlds-and-replays)
needs no peers, for it has their samples, questions and answers.
The same [rules](plan.md#the-rules), epoch and separately sealed switches reproduce the chain.

Only the final record may mark failure. That tick adds no chain link.
Stop there even if the tick succeeds on replay. A memory fault can depend on the machine.

## 3. The chain

```
chain_0 = SHA-256(tag("puck.chain.genesis.v2") ‖ world[32] ‖ rules_0[32])
chain_t = SHA-256(tag("puck.chain.v2") ‖ chain_{t-1} ‖ world[32] ‖ u32 epoch ‖ u64 t ‖ rules_t[32] ‖ u32 n ‖ TickInput_t[n])
```

`TickInput_t` begins with the expected nonzero successor tick t (`INP11`).
`rules_t` are the [rules](plan.md#the-rules) of the [plan that ran](plan.md#5-one-tick-in-order), and `rules_0` those of
the plan that the world began with. No code is named here, so the chain is the same on every machine.

## 4. Lease and checkpoint

The channel tool signs leases. Local resume uses only the checkpoint. Nothing here verifies a lease: whoever receives
one checks its signer, epoch, tick and checkpoint, and each previous lease back to that of the owner.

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
- On a held file, network failure or shortage of pages or pool space, retry for up to 15 s,
  and say in the title of the window what the game waits for. Then stop with both saves intact, and
  say there that it waited in vain. Falling back on a transient error could fork the world.
  The window stays until the player closes it. `puckc run` ends with 4 then, and at once without a window.
- A save [holds all worlds or none](release.md#installed-worlds-and-replays), so they resume at one
  instant. If one falls back to `older`, roll back every world whose last tick came after that
  instant, one save, to genesis if it has only its first save. Where that is not enough, log the
  mismatch and continue.
- Hold the first tick of all worlds while one that retries has fallen back, has an `older` to fall
  back to, or must go back with one that fell. The limit is 15 s for each save that it tries, so at
  most 30 s. If the time passes, start without that world and log that the saves may be of different
  instants. Any other world that retries joins later.
- The game clock counts nanoseconds of play. Moment `m` falls at
  `(m − 1) / rate` seconds. Resume after the last saved instant. A new,
  restarted or rate-changed world, or one behind that instant, takes the
  first subsequent tick at its rate. Beyond 250 ms of lag delay all worlds equally.
- Resume replay at the next record, skipping past scheduled switches. Each resumed device world with a changed boot plan migrates independently; a refusal leaves only that world stopped on its saved plan ([plan §6](plan.md#7-migration-programs)).

## 5. Ports

A port samples an [export](lang.md#ports) or asks for a function. Each authority
copies what arrives into sealed input. Worlds share no mutable state.

**Instants.** Seal all due worlds before ticking any. Each sees the last completed tick
of its peers. A world exports nothing until its first tick. Fresh worlds start together.
A fixed run ends after the entire instant in which the first world reaches the requested count of ticks since its start
or resume. A world that a question started counts only if it plays a replay in bytes.

Bind `W.x` to the first standalone `W` in [boot order](abi.md#entry-points).
Use its export only if the name and layouts match, else the port gets nothing (`NOD30`). Omit unchanged routes and already sampled ticks.
A [stopped](plan.md#a-tick-that-fails) sender clears a sampled port. An ask stays bound.

Apply input in [tick order](plan.md#5-one-tick-in-order).

1. Clear seats and last tick's answers.
2. Apply routes. A changed binding clears the sampled record and `sender_tick`.
   An open question follows its new route.
3. Seat [players](#7-devices-and-players). Copy commands, samples with their ticks, askers, and answers.

### Reading a state field

For a field of type `T` and alignment `a`, [`_world`](layout.md#6-the-world-arena) holds

```
0                 D    sender       (the world that the port is bound to, zero for none)
32                u64  sender_tick  (0 before the first sample)
round(40, a)      T?   record       (`none` before the first sample)
```

The record has the [folded form or a tag](layout.md#2-sizes-and-alignment), as the layout of the world says. A sample
carries the bytes of a `T`, and the node writes them as that form has them: as the one number, or behind the tag, a
bytes further on. Where the record is one number, its `none` is a pattern that is not always zeros, and the node writes
it where it clears a record. A sample that is that pattern, or no value of `T`, is refused.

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

The row of a [script](lang.md#ports), which answers when it returns, has a `bool runs` at 44, before the answer. The node
writes `none` as the answer when the script starts.

`Q` is a struct of the function's parameters after `&State` without the `asker`, and
`R` its result. Without parameters or a result that member is absent, and its bytes in
the input are empty. `R?` of a `bool`, of an enum or of a number with a range can be
[one number](layout.md#2-sizes-and-alignment), whose `none` is zero or a fixed pattern. With a tag, zeros are `none`.
The node writes `none` where it clears an answer. A question or an answer in the input is there, so where it has bytes,
they are not `none`.

The question number is the tick that asked it. It grows even across removal and
redeclaration of a port.

1. `ask` returns false while `waits`. Otherwise store the question, set `waits`
   and fill in `asked` at the end of the tick.
2. At its next instant the deciding world takes questions with `asked > decided`,
   grouped by function. Shuffle each group each tick so no asker always comes first.
   Use Fisher–Yates with the first 8 bytes of the canonical big-endian XXH3-128 digest (read as little-endian `u64`, i.e., byte-swapped high 64 bits) over the deciding
   world's ID (32 bytes), the tick (`u64`), the index within the group (`u32`, from 0) and the number of the function in the
   plan (`u32`), and swap that index with the draw modulo one more than it. So what is asked of one function cannot
   change who comes first at another one, and looking changes nothing. A new asker gets a row, whose index is `asker`. With no row, wait.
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

The first save adds the world to the [index](release.md#4-the-install-record-and-the-launcher).
The save in which the maker no longer has the question takes it out.

| Maker's save | Started world's save | On resume |
|---|---|---|
| Question open | Present | Continue and redeliver any answer |
| Question open | Absent | Start again from genesis |
| No such open question | Present | Remove the world |

If the maker cannot run, keep the saves and wait. A replay in bytes still plays alone.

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
it has no children and is not recorded. After saving, the
node can release its memory and table entry. Launch skips sleeping worlds.

The next question resumes the world at its next instant without counting
time asleep. It may have lost its asker rows. Apply [missed edits](plan.md#7-migration-programs)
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
(`NOD01`), and all keep their current plans. See [plan §4](plan.md#5-one-tick-in-order)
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
into a ring ([`Devices`](../src/std/input/devices.puck)), and the tick thread takes them out. Up to there everything is
presentation: clocks, drivers and layouts may differ. What goes into the input of a tick is numbers, and is recorded.

The 64-aligned ring holds `u32 capacity` (4096, a power of two), four zero bytes, `u64 written`, `u64 read`, `bool leaves`
(code 3 of a window came, and the reader sets it back), `u64 opened` at 32 (the host clock when it was opened) and 24 zero
bytes. Event `n` at `64 + 16 × (n mod capacity)` is `{u16 kind, u16 code, u32 device, i32 value, u32 microseconds}`.
Write the event before releasing `written`. Acquire that count before reading and release `read` after consumption
([memory order](pir.md#34-words-that-threads-share)). A full ring drops ordinary events, and a driver tells what it could
not tell of the sticks, triggers, buttons, touches and power of a gamepad with the next report. The events of one
report can come in two ticks. Send a gamepad contact with non-default pressure only when both events fit. The time counts from `opened` on and wraps after 71 minutes. It is when the device saw the
thing, as well as anybody knows: by the clock of the device, or by that of the kernel. The number of a device is the same
whenever it comes, as far as the system knows it again: by what it says of itself, else by where it is plugged in, or by
its place in XInput or in the browser. The keyboard, the mouse and the screen are 0.

| Kind | Code | Value |
|---|---|---|
| 1 axis | `0, 1` left x/y, `3, 4` right x/y; `2, 5` triggers | axes `-32767..32767` (+y down); triggers `0..32767` |
| 2 button | the bit of [`Gamepads.Buttons`](../src/std/input/gamepads.puck) | `1` down, `0` up |
| 3 key | the place of the key as evdev numbers it (`KEY_*`, below 256) on every system | `1` down (once per press), `0` up |
| 4 text | UTF-8 byte count `1..4` | one scalar in memory order, unused bytes zero |
| 5 pointer / wheel | `0` client position; `1` vertical, `2` horizontal wheel; `3` motion, while the world has the mouse for itself (§8); `4` it has left the window | signed `x` low 16 and `y` high 16; signed wheel delta, 120 for a step; `0` |
| 6 pointer button | `1` left, `2` right, `3` middle, `4` X1, `5` X2, up to 16 | `1` down, `0` up |
| 7 window | `1` size; `2` close; `3` it may not come back, so save now; `4` it has lost the keyboard, so let everything go; `5` how fine the display is; `6` what the player has chosen for all programs | `width × 2^16 + height`; `0`; `1`; `0`; low 16: how many pixels of the size are 96 CSS pixels, high 16: how many of the display are; the bits of [`Viewports.Media`](../src/std/input/viewports.puck) |
| 8 gamepad | its family ([`GamepadModels`](../src/std/input/gamepadmodels.puck)) | `1` it is there, `0` it has left |
| 9 contact | number `0..5`, sort `6..9` (1 mouse, 2 finger, 3 pen, 4 right touchpad, 5 left one), phase `10..11` (begins, moves, ends, is taken away) | x low 16 and y high 16, in client pixels, or in 1/65,535 of a touchpad from its upper left corner on |
| 10 force | that of the contact which comes next | up to 65,535, default 65,535 including the first contact |
| 11 motion | `0..4` | ten numbers of 16 bits in pairs: the turn since the last one around x, y and z in 1/2^18 of a turn, the pull along each in 1/4,096 g, and the pose as a quaternion in 1/32,767. X goes to the right, y up, z to the player. |
| 12 power | 0 unknown, 1 battery, 2 charging, 3 charged, 4 plugged in and not charging | percent |
| 13 composing | `0` begins anew; else as text | the byte of the caret; a scalar of what an input method has not decided |
| 14 letter | the place of a key | the scalar that it writes on the layout of now |

### What each system gives

| | Windows | Linux | A page |
|---|---|---|---|
| DualSense and Edge, Switch Pro, Steam Controller, that of 2026 | HID | `hidraw` | what the browser maps |
| Steam Deck | through Steam as an Xbox gamepad | `hidraw`; under Steam its gamepad and the motion of the raw reports | what the browser maps |
| Xbox | XInput, and GameInput for the motors of the triggers | evdev | Gamepad interface |
| other gamepads | those that speak XInput | those with `BTN_SOUTH` | those that are `standard` |
| motion, touchpads, lights, trigger effects, battery | yes, with HID | yes, with `hidraw`; the battery also with evdev | none; the battery and the motion of a gamepad are not told |
| rumble | yes | yes | `vibrationActuator`, with triggers in Chrome and Edge |
| time of a press | the clock of the device, or 4 ms | the same, and the clock of the kernel for evdev | the time of the event, or 4 ms |
| text | `WM_CHAR` | libxkbcommon with dead keys and the compose key | a field that nobody sees |
| input methods | IMM32: what is not decided, and where the choices show | none (XIM and IBus are not spoken) | `composition*` |
| letters of the layout | `MapVirtualKey` | libxkbcommon | Chrome and Edge |
| fingers and pens | `WM_POINTER`, with force | fingers by XInput 2.2, without force | pointer events, with force |
| scale of the display | `GetDpiForWindow` | `Xft.dpi` of the X resources, else 96 for each 1,080 lines of the display | `devicePixelRatio` |
| light or dark, less motion | the theme for apps; animations in windows | `color-scheme` and `reduced-motion` of the settings portal, by D-Bus; none without a desktop | `prefers-color-scheme`, `prefers-reduced-motion`, `pointer: coarse` |

The [drivers](../src/std/input/drivers.puck) touch no system: bytes go in, events and bytes come out. A system layer opens
devices and moves bytes. On Linux [one rule](../src/std/input/steaminputs.puck) says which of the ways to a controller is
taken, so that each is there once, and what may be written to one that Steam has.

A [replay](#10-replays) can play all devices. Nothing that somebody does at the machine is heard then.

What starts a program tells it which gamepads its window takes, and nothing in the environment does.
`--devices none|<name>` of `puckc run` and of the [launcher](release.md#4-the-install-record-and-the-launcher) goes to
the host under the same name
([host](../src/host/hostprogram.puck)), the host puts it into the [boot record](abi.md#1-the-puck-abi) as
[`GamepadSources.Source`](../src/std/input/gamepadsources.puck), and the node hands that to the window.

| `--devices` | The gamepads of the window |
|---|---|
| not given | those of the machine |
| `none` | none |
| a name of 1 to 127 bytes | what stands for devices, and none of the machine: on Windows the one pipe of that whole name, which is opened as a HID device and whose name has the vendor and product as `vid_054c&pid_0ce6`; on Linux a folder that stands for `/` where devices are looked for, with files in the place of `/sys/class` and pipes in that of `/dev` |

A folder that is called `none` is given as `./none`. A run without a window takes no `--devices`. A page takes none
either: it has no words and no environment, and its program hears the gamepads that the browser's `getGamepads` gives.
What stands for them there takes the place of that function, as [the trial of the page's input](../tests/pagevisits/inputs.mjs) does.

### What a tick gets

A gamepad goes to the player who had it before if that place is free, else to the first free one of four. So a gamepad that
sleeps and wakes finds its player. Each place is one local player, even without a device. The keyboard, the mouse, the
screen and what is typed belong to the first one, who has a device once somebody uses them. With a window that one also has
a seat for them before.
Only a replay in bytes and a run of counted ticks admit other seat types (`NOD03`).

| Seat | What it is |
|---|---|
| [`Gamepads.Gamepad`](../src/std/input/gamepads.puck) | A gamepad, whatever the player holds. For the first player the arrows and WASD are the left stick, the space bar, Enter, E and Q the buttons south, east, north and west, both Shift keys the shoulders, Z and C the triggers, Backspace and Escape the small buttons; a finger, or the mouse, is a stick around the place where it went down, a short tap is south and a second finger east. |
| [`PlayerDevices.State`](../src/std/input/playerdevices.puck) | All devices of the player as they are: keys, mouse, gamepad, fingers and pens, motion, the first eight presses since the last tick with their time in it (`struck`, `clicked` and `pressed` have all), a new letter of the layout, and which device the player took up. A finger still is a stick of its gamepad. |
| [`Bindings.Given`](../src/std/input/bindings.puck) | What the player wants: up to 32 commands of the world by its table `commands` (§8), each with whether it is on, began or ended, and when in the tick it began. The first four can go in two directions. A replay in bytes has no key that somebody typed. |
| [`TextInput.Text`](../src/std/input/textinput.puck) | What the first player writes, as text, and what an input method has not decided yet, as long as the world is `writing` (§8). No player sits there. |
| [`Viewports.Viewport`](../src/std/input/viewports.puck) | What the world has to know of its window to lay out an interface: its size in CSS pixels, how fine the display is, where the mouse rests, and whether the player wants light or dark colors and less motion. No player sits there. |
| [`Datagrams.Batch`](../src/std/datagrams.puck) | The datagrams that came (§9). No player sits there. |

The first three can also be `[T?; n]`, with one place for each of n players. A place without a player, or whose player has
no device, gives `none`. A connected gamepad at rest is present. Omit the command of a single record that is all zeros, and
that of optional ones if all are `none`. What went down since the last tick that took it counts, also if it is up again.
A place whose device has left hears the end of what that one held, and passes nothing on: what a gamepad did in the tick
in which it left is no press of the next one there, even if it arrives in the same tick. Keep the changes of the
keyboard, mouse and screen. Forget unfinished pad gestures and end commands that depended on the old pad.
`PlayerDevices.State.pad_left` marks this turn even if the keyboard keeps the seat present.
This cancellation applies to the player’s own controls too. Unplugging cannot complete a tap to trade places.

A `Viewports.Viewport` has the size rounded up to whole CSS pixels, so that no edge stays empty. It says where the mouse is
only to the world with the focus of the first player, while that one is not on the way to another world and has not given
the mouse away. A world that the window does not show gets zeros but for the choices of the player, and so does each where
nobody has a window. It is a seat like any other, so a replay has it: a text says it with `size`, `scale`, `media` and
`point`, and there a pixel of `size` is one of CSS.

A tick takes up to 64 bytes of committed UTF-8, ending between characters. The rest waits, up to 8,192 queued
characters. `TextInput.Text.missed` counts whole characters refused for lack of room since the previous delivery,
saturating at the maximum u32. Leaving the writing field clears both queue and count. The current composition has its own 128 bytes on every writing tick, even during a long paste.
The composition caret is a byte offset between characters. Round it back to the preceding boundary if necessary.
Commit a composition once, even when a browser reports the same edit at both the end of composition and input.
Losing keyboard focus cancels an unfinished dead key on Linux even if the world keeps writing.

In a continuous raw seat, a newly down key, mouse button or pad button also has its pressed bit. The first
eight physical presses are in time order, stable on ties, even when the binding changes fill up. Each key,
click or pad press has its mask bit. Wheel steps and finger or pen starts have control numbers but no mask.
The south and east buttons made from screen contacts have no separate timed entry. A replacement pad starts
from rest. A record alone cannot distinguish a fresh press from a stale one with the same time and bits.

A pose is absent (four zeros) or a unit quaternion. Its components pass through signed steps of 1/32767.
Allow 0.00025 on the squared length after conversion to fixed64, including rounding of four products.
Push adds the cross to the left stick and clamps each axis to the interval from -1 to 1.

The mouse, screen and gamepad share twelve contact places per player, in order of arrival. A place stays taken
through the tick that tells of the end. `PlayerDevices.State.missed_touches` counts new contacts turned away
since the last tick. They need a fresh begin to take a place. Only one contact of a sort and number can remain down. A continuation needs a live contact of that identity in the previous tick. A lift and a fresh start can share a tick in either slot order. A cancelled contact ends with both `ended` and
`cancelled` set, including a screen stroke interrupted by blur. An ordinary lift sets only `ended`.
`PlayerDevices.State.blurred` tells the keyboard player of a loss of focus since the last tick, so a world
can cancel a gesture held by a key too.

Unless the table binds fingers or pen, a screen drag stands for the left stick in `Given`. When the drag returns to
its origin or ends, the actual stick takes over immediately, even if it has not moved. A tap stands for south and
a second finger for east. Going from one finger to two presses east, even if one lifts again within the tick.

A binding acts by [`How`](../src/std/input/bindings.puck): at once and as long as the control is down, as a tap, once it was
down for some time, with a second press, or as a switch. Of the rows for a control those act that ask for the most others
to be down, so Ctrl+S is no S. For sticks, trigger travel and motion, choose these rows when sampling the direction.
These times count in microseconds of the stream and not in ticks. A tap ends strictly before its deadline. A hold starts at its deadline.
A second press must precede
the double deadline measured from the first press. At the deadline a pending tap acts, even if the reader has
already heard the next press by the time the tick takes it. When a world changes its
table, all commands end, and what is still held goes on only if it says where something goes.

A program that is no world takes the same stream: it opens a window by [`Os`](../src/os/os.puck), gives its ring and its
[requests](../src/std/input/inputrequests.puck) to `pump`, and reads `Connected` as the node does
([`Devices`](../src/std/input/devices.puck)). [`Glyphs`](../src/std/input/glyphs.puck) has the word and the picture for a
control on the device that the player holds.

### Who has the focus

A window can show several *parts*: worlds of the node, views of a program that is no world, and pictures of other
programs. They are a tree. A chat in the corner of a world and a world in the corner of a chat are the same two parts after
they have traded their places. One router per node ([`Focus`](../src/std/input/focus.puck), in `Connected.focus`) decides
for all of them. It stands behind the ring and before every seat and every reader, so nothing goes around it.

- Whoever draws the window calls `arrange` with the parts in the order in which they are drawn, the one in the main place
  first: where each lies on what is around it, and which pixels its picture has. That is all it does for the router.
  Reading back from the card is never needed: [`HitTests`](../src/std/input/hittests.puck) says in fixed point which pixel
  of which part lies under a point.
- Each player has the focus on one part at a time, with keyboard, gamepad, touch and text together. Players at one
  window can have it on different ones.
- The focus goes to another part by a press of the pointer on its picture, by a control of the player, or because the part
  is not shown any more. A press beside every part gives it to the main place. No part can take it or ask for it.

When the focus goes over, the part before gets neutral input from that tick on: a device at rest, or none if nobody holds
one. The player keeps the place there. That input is what is recorded, so a replay in bytes needs to know nothing of parts. The next
part starts with nothing in it. What was held at that moment is let go for the one and does not count for the other until
it is pressed anew, and a stick or a trigger counts again once it was near to its rest. The release of a key goes to nobody
then.

A part can ask for these by its exports (§8), or a view by its [`InputRequests`](../src/std/input/inputrequests.puck), and
has them only while it has the focus: the pointer for itself, the motion of the gamepads, text with an input method, and
what the gamepads do.

These it can never get:

- the focus, or that a player does not get it back;
- the controls of the player, below;
- what is done on another part, or that there is one;
- another program that is shown, if a world asks for that. Only a part that the player opened (`by_player`) can be one.

The *controls of the player* are bound above all parts, on the keyboard, the buttons of a mouse and those of each gamepad,
by a [table of the player](../src/std/input/focus.puck): `mute`, `deafen`, `talk`, `trade`, `arrange` and `back`, and 16
more that a program can number. They work whoever has the focus. No part hears of a press or a release of them, also if the
focus goes over in between. On a screen without keys a part of the sort `control` is one: pressed, it is that command, and
the focus stays where it is. A control belongs to the player only while somebody answers its command (`answers`).
Otherwise it is an ordinary one, so a world alone in its window has the button that would trade. Commands of the player
go to the program that answers (`Focus.told_of`) and never into a tick. The node answers none, so it only has the parts
act (`Devices.heed_people`).

`back` returns the focus to the main place and the pointer from a part that has it for itself, which gets it again with the
next press on it. `trade` lets the part with the focus, or the next one if the main one has it, change places with
the main one, and gives the focus of all players to that. Both are done within the stream, so the next event goes to the
right one. By default they are Ctrl+Alt+Escape, and Ctrl+Alt+Enter or a tap on the button with the sign of the maker.

What lies under the pointer without having the focus is only for who draws it (`Devices.hover`), as is a wheel that turns
over it. It never goes into a tick. A world that shows a picture on a surface of its own asks in its tick with
`HitTests.on_surface` and a ray in fixed point.

A player can sit in up to four worlds of the window, which the table below counts as different players: `slot` is
`4 × n + the place at the machine` for the `n`th of these worlds. A place is given when the focus first comes there.
[`puckc run --split-screen`](../src/puckc/README.md#playing-worlds) makes the first four worlds that run by themselves parts. The
node shows the one in the main place, with its sound. It does not draw several at once.

### Where a player is

A player keeps one seat place across device changes. Assign new players
to free places in plan order in the first standalone world in
[boot order](abi.md#entry-points). If full, wait for a place there.
Other worlds receive players by transfer. The window follows slot 0,
defaulting to that first world. A world that plays a replay in bytes has the players of that and
appears only in the absence of a standalone world with players of this machine.

`_world` stores one `u64` [mark](../src/node/players.puck) per [seat place](layout.md#6-the-world-arena).

```
mark = 256 × moves + 1 + slot, or zero for a place without a player
```

Increment `moves` on assignment. After transfer or rollback, two worlds
can claim one player. The larger mark wins. Clear the other in its next
input. If no world claims the player, repeat initial assignment with
`moves` one above the last known count.

### Players who go over

`seat gamepads from enter` reserves one destination place `gamepads[who]` per asker.

1. An asking world without a seat of the destination record type brings
   nobody. Otherwise at least one such seat must match the port's place
   count. A question at place `i` carries the player, if any, at place `i`
   of the first matching seat.
   The earliest open question at that place takes precedence.
2. From the next tick until delivery, the asking world sees the device
   at rest. A connected device supplies zeros. An absent device gives `none`. If the first player goes along,
   the text seat is empty too. Discard queued text and unfinished composition at that boundary and while waiting,
   even on refusal. Neither world receives typing from those ticks. Layout letters wait until delivery resumes.
3. On `true` or a present `T?`, the deciding world sets the incremented mark
   immediately and reads the device from its next tick. The asker loses it
   on delivery. On `false` or `none`, the player stays with the asker. The node reads this from what the function gives
   in its [folded form or behind its tag](layout.md#2-sizes-and-alignment): `true` is 1, a `T?` that is one number is
   there where it is not its pattern, and one with a tag where the tag is not 0. Bytes that are no value of the answer
   take nobody.

The place stays occupied until another transfer. When all places are
taken, the node answers `false` or `none` without calling the world.

## 8. What a world asks of the machine

The world in the window can ask for more than its picture, by [exports](lang.md#ports) with these names. The composer
holds them to their types (`W018`), and the node reads them after each tick of that world.

| Export | Type | Meaning |
|---|---|---|
| `sound` | `[i16x2; N]` | the samples of this tick for the left and the right loudspeaker. `N` times the rate of the world is their rate, 8,000 to 192,000 in a second. `N` is at most 4,096. Others are not heard. |
| `mouse` | `bool` | whether the mouse is for the world alone: hidden, held in the window, and told by its motion. It takes a seat of [`PlayerDevices.State`](../src/std/input/playerdevices.puck) or `Bindings.Given`, and the focus. |
| `commands` | `[Bindings.Bind; N]` | which control does what for a seat of [`Bindings.Given`](../src/std/input/bindings.puck). `N` is at most 128: rows behind these do nothing. It is a part of the state, so binding anew is saved and replayed. |
| `motion` | `bool` | whether the world asks how the gamepads are held. Without it a `PlayerDevices.State` says nothing of that. |
| `haptics` | [`Haptics.Effects`](../src/std/input/haptics.puck), or `[Haptics.Effects; n]` for the places of its seat | what the devices of its players do: motors, triggers that push back, lights, pulses of a touchpad. It goes on as long as the state says so, and ends 250 ms after the last tick of that world. Each world does this for the players that it has, and none prolongs what another one said. Without it a light shows whose gamepad it is. Disconnect cancels motor renewals, even if the browser reuses the same index. |
| `writing` | [`TextInput.Writing`](../src/std/input/textinput.puck) | whether somebody writes, and where the caret is. Only then an input method takes keys, and a phone shows its keyboard. |
| `over` | `bool` | whether the game is over: the node saves and ends, as if the window was closed |
| `datagrams` | [`Datagrams.Batch`](../src/std/datagrams.puck) | the datagrams that go out after this tick, and where the world wants to be reached (§9) |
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

## 9. Datagrams between machines

A world can send and receive up to 16 IPv4 datagrams per tick, each of 0 to 120 bytes. UDP can lose, duplicate or
reorder them. Treat both sender and contents as untrusted. A datagram's address has the first octet high. Its
destination port must be nonzero.

The world's `datagrams` export sets the local port even when the batch is empty. Set `loopback` to bind to 127.0.0.1,
or leave it false to bind to all local IPv4 addresses. Changing either setting discards queued datagrams. Port 0 or
no export closes the socket. Before the next live tick the node polls the socket and puts arrivals into the seat of
type [`Datagrams.Batch`](../src/std/datagrams.puck). A poll makes at most 64 reads, counting oversized datagrams
that it discards. The input record keeps the batch. Replays use the record and neither send nor receive.

Only the node sees system errors. It logs a failed bind and retries on the first tick at least a second later.
A native window shows the reason unless a startup failure takes priority. The log reports a successful bind and
changes in send and receive failures. An empty outgoing batch cannot establish that sends work again. Unsent
datagrams are lost. The node closes its socket on exit. See [Udp](../src/os/udp.puck) and
[DatagramSockets](../src/os/datagramsockets.puck).

Only the world in the window can do this, or without a window the one that would be in it, and only if the node was
started with `--network` ([`puckc run --network`](../src/puckc/README.md#playing-worlds), the flag 4 of the [boot record](../src/std/contracts/boots.puck)).
A page has no UDP. There the server of the page [carries the datagrams](web.md#10-datagrams).

## 10. Replays

A **replay** is a play of worlds that can be played again: where it began, and what the players did in each tick. Nothing
else is needed, since the same rules, seed and tick inputs give the same state on every machine (§3). So a save is what a
replay has come to at a tick, and the chain in it names all that came before. A tick that failed is told by a replay that
ends with it. A test of a world is a replay with the state that it must come to. Whoever has the replay has the play, and
can look at any value in it with [`puckc why`](../src/puckc/README.md#asking-why).

A replay does not say who made it. One that somebody wrote and nobody played before is as good as one that was recorded.
To *record* is to make a replay by playing. Nothing else is called a recording here, a script, or a playback. (Doom called
its replays demos. They held the controls of each tick and the number of the version, and ended elsewhere with every
change of the rules.)

### Two forms

| | Text | Bytes (§2) |
|---|---|---|
| says | what the players do with their devices | what one world was given in each tick |
| of | all worlds of a run together, which give each other their samples and answers | one world alone, with what the others gave it |
| for | people, who read, write and change it | the machine, exactly as it was |
| holds while | what the players do still means something | the layouts of its seats and ports are the same |

Playing a text with `--record` gives the bytes of each world. `puckc replay` makes the text of the bytes: it writes what
the players did, plays that again with the code that hears the devices in a node, and compares each tick. A seat that got
something else, such as what the sensors of a gamepad felt, has its bytes in that tick (`seat`). So the text comes to the
same state, whatever the world had for seats. What other worlds gave is not in the text: these have to play along.

### Data of a replay

A replay names [data](lang.md#data) by its digest and does not hold it. The node looks for all of it in the store before
the first tick: what the ticks name on the plan that plays them, also behind a scheduled switch, and what a checkpoint
that it starts from has. If something is missing, damaged, or more than the 48 that a node opens for its replays, it
refuses the replay and says the name and the digest (`INP22`). It asks no network for it. Without this the world would see
no data and come to another state, and nobody would know. To play it, give the same file with `--data`.

A play that goes on from a save is another matter. If its data is no longer there, the next tick has a route of zero, the
world sees nothing, and the replay of that says so.

The text names no data, but for a remark of `puckc replay` with the names and the digests. It is played with what is given beside it, as any play is. If the store has a line for data that
it cannot read, no text is played (`INP22`).

### The text

[`ReplayFiles`](../src/std/input/replayfiles.puck) reads it for `puckc`, the host and the node alike, and says of a
mistake in which line and place it is. A file ends in `.replay`.

```
# Once around with the controls of a Steam Deck.
world stroll
seed 7

1    gamepad 1 deck
60   stick 1 left 0 -1
120  stick 1 left 0 0
180  press 1 south
180+8000 release 1 south
600  holds stroll 4599ac53f7ea095942c386e71e1f116c
600  end
```

- `world` names each world that runs by itself, and `seed` the first digits of their nonces. A world that others start
  when asked need not be named. A world that is not named never begins by itself. `rules <world> <digest>` can
  say by which rules the world played when the replay was made.
- Each line then begins with its tick. The first tick that sees it is that one. Ticks are those of the world in which
  [players begin](#where-a-player-is). `+8000` is 8 ms into the tick, for a world that asks when somebody pressed.
- The words are the controls of a player and not the bytes of a device or the commands of a world:
  [`Controls`](../src/std/input/controls.puck) has their names. A gamepad has the number of its player.
  Times never go backwards, including across players. When writing a recording as text, put untimed lines first,
  merge timed presses in time order, keeping ties in their original order, and put `end` at the last time of that tick.
  `puckc help replay` lists all.
- `holds <world> <state>` says what a world holds once the tick is over: the [state hash](layout.md#9-the-state-hash) with
  zeros for the code, as `spec/states.txt` has it. So the same rules hold the same state, whatever machine code they are.
  Without a state it asks for one. `<world>` is one that the text names above, so it is the one of that name that runs by
  itself. A world that a question started, also one of the same name, has no name of its own here.
- Every `holds` is held to the world, or the run says why not and does not end with 0. A run that ends by itself before
  the tick, as where the players quit the world, does not hold: it names the first such line, and ends with the code of a
  replay that does not hold. Where the run was to end before the tick, by `--ticks` or because somebody ended it, the
  `holds` is not reached, as asked. That is said and is no failure.
- `end` is the last tick.

A text replay owns both ends of its event ring. Drain it before each device line within the same tick.
A short press and its release must fit together. An unplug must reach the player before the place can be used again.

A gamepad that is named with its model (`deck`, `dualsense`, `edge`, `switch`, `steam`, `triton`) makes the reports of a
real one, which [its driver](../src/std/input/drivers.puck) reads. Without a model no driver has a part in it. Both say the
same to a world that asks only for a gamepad.

### Time

No clock has a part in a replay. The node hears its devices just before the tick, and their events and reports have the
time that they would have if each tick took exactly its part of a second. So a replay comes to the same state in a window
at its own speed, without a window as fast as it computes, on each system and in a page. The players of this machine are
not heard, and neither is the window, but for closing it. The first player is there from the first tick on, where a seat
takes a keyboard.

### What a replay is held to

To the seed, and to the *rules* of its worlds: what a world is, and never the bytes of code that were made of it, or the
system, processor or browser that runs them. [Their digest](plan.md#the-rules) names them, in both forms. It is the same
after an edit that was undone and by another compiler.

**The same replay gives the same state on every machine.** That is one of the things that a replay is for. Two machines
agree if both come to the states of its `holds`. Where they do not, `holds` lines along the way narrow down the tick:
without a state, each has the machine say its own.

Other rules do not make a replay worthless, since what players do means something with them too. They bring the play
elsewhere, and the first `holds` that is not so tells it, with those before it that were. A world never refuses a text for
its rules, and refuses bytes only if they fit its seats and ports no more. Then the launch ends with another code than 0
and tells the player why, as for a wrong line of a text. So does the launch of a text of which a `holds` was not so.

- **Who watches a replay** gets it as it was. If the store leads from the rules that the replay names to a plan, and the
  [release goes back to that](release.md#which-plans-a-machine-takes), the host plays with it and not with the one of
  the release, so a new release breaks no replay whose plan is still kept. Else it says that the replay can come to
  something else. So a replay of a stranger never brings code of its own.
- **Who works on the world** (`puckc run`, which passes `--follow`) gets the world as it is now, and is told that its
  rules are others. An edit during the replay is taken as always, and its players go on with what the replay says.

### A test of a world

`puckc states` plays each `*.replay` beside a world of the checkout, as machine code and as both forms of WebAssembly, and
fails if one comes to another state than its `holds` say, or ends before one of them. `--keep` writes no state for a
`holds` that was not reached. What the players do and what comes of it stand apart in the
file: after a change of the rules that was meant, `--keep` writes only the states anew, and the play stays. If the play
means nothing any more, as where a door has moved, change its lines. A few `holds` along the way say about when a world
began to differ. From there `puckc why <path> <field> --tick <number> --replay <file> --compare-path <path>` finds the
tick and the line.

### Who plays them

| | |
|---|---|
| `puckc run <path> --fresh --replay <file>` | the worlds of an author, with a window or with `--headless`. The states stay in the store, so a run without `--replay` goes on from there, played by somebody. |
| `puck run <store> --replay <file>` | an installed world, for a player. It plays apart from the worlds of that player and leaves no save of its own in the index. |
| `launcher <file>.replay` | the same with the [launcher](release.md#selection-and-trial), also for a file that is dropped on it |
| `?play=<world>&replay=<name>` | [a page](web.md#1-what-is-served), for a replay that lies beside the world |
| `--record` | makes the bytes of each world, for an author or for a player of his own worlds |

### What a watched replay may leave

Nothing. Whoever watches a replay did not make it, and may have it from a stranger. So the host reads and checks the
file, and hands it to the node without a copy in the store. All that the replay plays is apart: its worlds, and each
world that one of these starts, whatever the seed and the maker that it names. None is saved, none finds a world that the
player saved, and no world of the player runs beside them. The [host](release.md#installed-worlds-and-replays) alone
writes to the store, and it holds to this for the whole launch. Only the log and the records tell of it.

## 11. What a run says as data

The store has two files of a run. `log.txt` is for people, whose words can change. `records.txt` beside it holds the
records. What a program learns of a run it takes from records alone. The node and the host write them there and show them
to nobody. [`RunRecords`](../src/std/contracts/runrecords.puck) writes and reads them: one line each, fields in a fixed
order with one blank between them, and ` .` at the end. A record that is cut, damaged or of another version is an error
that is told, never a line that is passed over.

No record is left out for the size of the file. Where one cannot be written, the host says so and ends with another code
than 0. A host puts a file of records that has grown large aside as `records-before.txt` when it starts, and
`puckc run` removes `records.txt` before it starts one, so that what it reads is of its own run. The log has a
[limit](release.md#what-the-player-is-told-and-the-log).

| Record | Fields behind `puck.record.v1` | Says |
|---|---|---|
| `held` | name, WorldId or `-`, tick, microseconds, line of the replay, expected state or `-`, verdict, state or `-`, SHA-256 of the replay's text | what became of one `holds` |
| `saved` | name, WorldId, tick, checkpoint | the save with which a world ended |
| `unticked` | name, WorldId | a world has no save since it never ticked |
| `replay` | name, WorldId, ticks, digest | the replay in bytes that was recorded |
| `unrecorded` | name, why | a world is not recorded |
| `accepted` | name, WorldId, plan, tick | a world took a plan |
| `refused` | name, WorldId, plan, plan the refusal is of where that is another or `-`, `prepare` or the tick of the switch, why | a world did not come to take a plan |
| `stopped` | name, WorldId, last whole tick, why | a world stopped by a fault |
| `left` | name, WorldId, last tick, state hash, state | a world left the run before its end, as one that has answered its question |

The why of `refused` and `stopped` goes to the end of the record. A refusal that has a code says that alone, as `NOD05`,
and one without says it in words. A [report](#6-prepare-switch-and-report) of the same refusal is made from the same
values.

The verdicts are `same`, `differs`, `unsaid` (the text names no state), `stateless`, `absent` (no world of the name runs
by itself), `unreached` and `unasked` (the run ended before the tick: by itself, or as asked). A run of a text has one
`held` record for each `holds` when it ends. `puckc states --keep` writes a state behind a `holds` only if the record
names the SHA-256 of the file as it is, and the world, the tick, the time within it and the expected state of that line.
Else it says why and writes nothing into the file.

`puckc` hands records on to whoever asked for a run, without what begins them: `held` as it is, `recorded` with a name
and a file, and at the end for each name `ended` (worlds, tick, state, held) or, where none of the name has a save and
none needs one, `waits`.

### What the worlds of a name hold

`puckc states` and a run without a window hold every world of a name that has a save or that left during the run, by
its WorldId: those that run by themselves, and those that questions started, awake, asleep or gone. A world that has
left holds what it held at its last tick, which its `left` record says. Where a world has several states, that of the
latest tick counts. A name of which the run has neither an entry nor a record is a failure. Of one world `spec/states.txt` has `<name> tick <n> holds <state>`.
Where several worlds have one name, one line says them all, `<name> tick <n> holds <digest> over <k> worlds`: `<n>` is
the tick of the one that came furthest and `<digest>` is the XXH3-128 of their states in the order of their WorldIds. So
a change in any of them, and one more or less, changes the line.

