# Input

A world's **authority** decides which input belongs to each simulation
tick. It collects device commands, changes to connections, messages from
other worlds and plan switches. It then **seals** the tick's input into
a single record. Once sealed, the input stays fixed while the tick runs.

The record lets a replay reproduce what the world observed, even when
its peers and devices are absent. The [chain](#3-the-chain) identifies
the history of successful ticks. A [checkpoint](#4-lease-and-checkpoint)
also identifies the saved state needed to continue that history.

The formats below use the [binary conventions](README.md#conventions).
`D` denotes a 32-byte digest. `‖` concatenates byte sequences in order.

## 1. Identities

```
identity = federation[32] ‖ maker[32] ‖ family[64] ‖ nonce[16]           (144 bytes, src/std/contracts/identities.puck)
WorldId  = SHA-256(tag("puck.world.v2") ‖ identity)
NodeId   = SHA-256(97-byte SEC1 P-384 public key)
```

The [identity](../src/std/contracts/identities.puck) distinguishes
instances of the same world family. `federation` names the
[root key](release.md#0-signatures-and-names). The family name occupies
1 to 64 UTF-8 bytes, contains no spaces and has zero padding to 64 bytes.

A standalone world has an all-zero `maker`. It draws its `nonce` once,
when it starts from **genesis** (the initial state), and retains it across
restarts. Worlds created by [questions](#a-question-that-starts-a-world)
or [keys](#a-world-for-each-key) derive their maker and nonce. Changing
any identity byte changes the input to the `WorldId` hash.

## 2. `TickInput`

Each tick has one record. Tick numbers start at 1. Reject truncation, trailing bytes,
duplicates and entries out of order.

The header gives the tick number, flags and optional switch digest.
Seven lists follow, each with a `u16` count, even when the count is zero.
For example, a tick without a switch or any list entries takes
`8 + 1 + 7 × 2 = 23` bytes. A switch adds 32 bytes.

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

Indices start at zero. Number the sampled ports first, then the asking
ports, then [data](lang.md#data). For data, the route's `world` field
holds the data digest. Include a route on the first tick if the data was
supplied, then only when it changes. Before copying any entry, check its
index, kind and [payload](layout.md#8-restore) against the plan that
applies to this tick.

### Record and replay

A **recording** starts at tick 1, has no gaps and excludes switches.

```
recording = tag("puck.recording.v2") ‖ identity[144] ‖ TickInput_1 ‖ TickInput_2 ‖ …
```

`puck run --record` keeps whole ticks up to 16 MiB.
[Playback](release.md#installed-worlds-and-replays) requires no peers.
The recorded lists supply the samples, questions and answers. A data
route records the digest of the data rather than its contents. To
reproduce the chain, supply the same genesis plan, epoch and switches.
Specify each switch separately with `--switch`. Replay rejects a
recording that contains a switch (`INP21`).

Only the final record may mark a failed tick. Replay must stop there
even if the tick succeeds on the replay machine. A memory fault, for
example, can depend on the machine. A failed tick adds no chain link.

## 3. The chain

Each successful tick extends the chain by hashing the preceding digest
together with the world ID, epoch, tick number, plan and sealed input.
The [state hash](layout.md#9-the-state-hash) answers a different question.
Two runs can reach the same state at a tick by different input histories.

```
chain_0 = SHA-256(tag("puck.chain.genesis.v1") ‖ world[32] ‖ genesis plan[32])
chain_t = SHA-256(tag("puck.chain.v1") ‖ chain_{t-1} ‖ world[32] ‖ u32 epoch ‖ u64 t ‖ plan_t[32] ‖ u32 n ‖ TickInput_t[n])
```

Here `n` is the byte length of the sealed input, including the switch
digest if present. `TickInput_t` begins with the expected nonzero
successor tick `t` (`INP11`). `plan_t` names the
[plan that ran](plan.md#4-one-tick-in-order).

## 4. Lease and checkpoint

A **lease** names the holder of a world's authority and the first tick
it controls. Each transfer advances the **epoch**, a counter included in
the chain. The channel tool signs leases. Local resume uses only the
checkpoint.

```
lease body  = tag("puck.lease.v1") ‖ world[32] ‖ u32 epoch ‖ holder[32] ‖ u64 from tick ‖ checkpoint[32] ‖ previous lease[32]
lease       = lease body ‖ signer[32] ‖ str scheme ‖ u32 n ‖ sig[n]        (ecdsa-p384-sha384, n = 96)
checkpoint  = "puck.checkpoint.v5" zero-padded to 20 ‖ u32 epoch ‖ u64 tick ‖ u64 moment ‖ u64 quiet ‖ identity[144] ‖ chain[32] ‖ plan[32] ‖ state[16] ‖ snapshot[32]        (304 bytes)
```

Sign only the body. Hash the entire signed lease. Apply the
[signature rules](release.md#0-signatures-and-names).
The owner signs epoch 0 from tick 1 with zero checkpoint and previous lease.
Only the previous holder signs epoch `e + 1`, naming its last checkpoint, previous lease and next tick.

A checkpoint describes the state after its tick. Reject other versions
(`INP01`, `NOD16`). `tick` counts the world's completed ticks. `moment`
locates the last one on the shared game clock at the world's rate.
`quiet` is the [keyed world's](#a-world-for-each-key) inactivity count
in ticks, or zero for other worlds.

A **snapshot** holds the arena and a 53-byte prefix. Its name is the
SHA-256 digest of `tag("puck.save.v1") ‖ world[32] ‖ u64 tick ‖ arena`.
The prefix distinguishes identical arenas from different worlds or ticks.
The [state hash](layout.md#9-the-state-hash) excludes this prefix.
Two checkpoints of the same world at the same tick can still share a
snapshot, which matters for [safe deletion](release.md#installed-worlds-and-replays).

### Resume a world

Load the [boot checkpoint](abi.md#entry-points), its plan and its snapshot.
Adopt its chain and epoch. Continue at `tick + 1`.

| Restore failure | Required action |
|---|---|
| Missing or damaged save, wrong world, invalid arena, state hash mismatch or refused plan | Try `older`. Stop if neither save restores. Never silently restart a played world. |
| Busy file, network failure or shortage of pages or pool space | Retry for up to 15 seconds. Then stop with both saves intact. Falling back after a transient error could create two histories for the same world. |

A [save covers all worlds or none](release.md#installed-worlds-and-replays)
so that they resume at one instant. If one world falls back to `older`,
roll back each world whose last tick falls after that instant by one save.
A world with only its first save rolls back to genesis. If a mismatch
remains, log it and continue.

The game clock counts nanoseconds of play. Moment `m` occurs at
`(m − 1) / rate` seconds. For example, at 60 Hz, moment 1 falls at
time zero and moment 61 falls at one second. Resume after the last saved
instant. A new or restarted world, a world that changed rate, or one
behind that instant takes the first subsequent tick at its own rate.
When lag exceeds 250 ms, delay all worlds equally.

Resume replay at the next record and skip scheduled switches that have
already passed. Each resumed device world with a changed boot plan
[migrates independently](plan.md#6-migration-programs). A refusal leaves
only that world stopped on its saved plan.

## 5. Ports

A port can sample a [state export](lang.md#ports) or ask a peer to run
a function. The receiving authority copies the data into sealed input.
Worlds share no mutable state.

An **instant** is a time on the game clock when one or more worlds are
due to tick. Seal input for every due world before ticking any of them.
Each sees the last completed tick of its peers. A world exports nothing
until it completes its first tick. Fresh worlds start together.
A fixed run ends after the entire instant in which the first world reaches the requested count.

Bind `W.x` to the first standalone `W` in [boot order](abi.md#entry-points).
Use its export only if the name and layouts match. Otherwise the port
gets nothing (`NOD30`). Omit unchanged routes and ticks already sampled.
A [stopped](plan.md#a-tick-that-fails) sender clears a sampled port.
An asking port stays bound.

Apply input in [tick order](plan.md#4-one-tick-in-order).

1. Clear the seats and the previous tick's answers.
2. Apply routes. A changed binding clears the sampled record and
   `sender_tick`. An outstanding question follows its new route.
3. Seat [players](#7-devices-and-players). Copy commands, samples with
   their ticks, asker assignments and answers.

### Reading a state field

For a field of type `T` and alignment `a`, [`_world`](layout.md#6-the-world-arena) holds

```
0                 D    sender       (the world that the port is bound to, zero for none)
32                u64  sender_tick  (0 before the first sample)
round(40, a)      T?   record       (`none` before the first sample; the value begins a bytes after the tag)
```

### Questions and answers

A **place** is a slot in an asking port. Each place can have one open
question. The deciding world keeps one row for each possible value of
the function's `asker` parameter. The row links an asking world and
place to the last decision, so the node can deliver the answer even if
the two worlds tick at different rates.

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

The offsets in the two columns are local to their respective records.
A [script](lang.md#ports) answers when it returns. Its row has an
additional `bool runs` at offset 44, before the answer.

`Q` is a struct containing the parameters after `&State` except `asker`.
`R` is the result type. If the function has no such parameters or no
result, omit the corresponding member and use an empty payload for it
in the input.

The tick that asked a question supplies its number. Numbers keep
increasing even if an edit removes and later redeclares the port.

1. **Ask.** While `waits` is true, `ask` returns false. Otherwise store
   the question, set `waits` and fill in `asked` at the end of the tick.
2. **Select and order questions.** At its next instant, the deciding
   world takes questions with `asked > decided`. A new asker needs a row.
   Its index becomes `asker`. If no row is available, the question waits.
   Group questions by function. Shuffle each group on every tick so no
   asker always comes first. Use Fisher–Yates with the first 8 bytes of
   the canonical big-endian XXH3-128 digest over the deciding world's ID,
   tick and list index (both numbers are `u64`). Read those 8 bytes as a
   little-endian `u64`, the byte-swapped high 64 bits of the digest.
3. **Decide.** An idle script takes only the first question. Others
   wait even if sealed together. Keep `runs` set until the tick when
   the script returns. If an edit stops it, clear `runs` and set
   `decided` to the question number minus one so the question is eligible
   again.
4. **Deliver.** At its next instant, the asker accepts a matching
   decision (`decided == asked`) with a result if required. Copy the
   number to `answered` and clear `waits`. The answer is visible for
   one tick.

The [scheduler](../src/node/scheduler.puck) keeps a row until delivery
and while a player occupies its seat place. If the same port place asks
again while the player remains, detach the row and assign another.
Prefer a free row, then a departed world's row, then any releasable row.
Clear the contents on reassignment and record the choice in the input.

For example, at equal rates the asker sends a question in tick `t`.
The peer normally decides it in `t + 1` and the answer reaches the asker
in `t + 2`. This delay follows from sealing every input before any world
ticks. The next question acknowledges the last answer. A question waits
across saves if its peer stops or is absent. A decision made before a
stop still arrives.

### A question that starts a world

Each open [`new W.x`](lang.md#ports) question owns one world. The
standalone `W` is its **pattern**, supplying the federation, family
and initial plan. The new world's maker is the asking world's ID.
For its nonce, use the first 16 bytes of the following digest.
`source` is the text `W.x`.

```
SHA-256(tag("puck.started.v1") ‖ maker ‖ u32 length of source ‖ u32 place ‖ u64 number ‖ source)
```

- If the world cannot start, keep the question open and log the reason
  (`NOD33`).
- Apply edits to the pattern and its instances together. The pattern
  resumes ticking when no port starts worlds from it.
- Schedule the first tick at the [next instant](#4-lease-and-checkpoint)
  for the new world's rate. Fixed runs wait for preparation. Live play
  follows the [admission limits](budget.md#5-node-pools-and-admission).
- Resolve ports and asks through the maker and its ancestors first,
  then through standalone worlds.
- Stop ticking the new world when it answers. When the question closes,
  remove the world, its descendants and all their open questions.

The first save adds the world to the
[index](release.md#4-the-install-record-and-the-selector). The save
in which the maker no longer has the question removes it.

| Maker's save | Started world's save | On resume |
|---|---|---|
| Question open | Present | Continue and redeliver any answer |
| Question open | Absent | Start again from genesis |
| No such open question | Present | Remove the world |

If the maker cannot run, keep the saves and wait. A recording still plays alone.

### A world for each key

For a world [with a key](lang.md#ports), questions with the same key
go to the same instance, even after it answers. The key consists of
the parameter's bytes in the question. The maker is the standalone world
of that family, which serves as the pattern. Use the first 16 bytes of
the following digest as the nonce.

```
SHA-256(tag("puck.keyed.v1") ‖ key)
```

The first question starts the world. The asker keeps no route.

The [scheduler](../src/node/scheduler.puck) resets the quiet count on each
incoming question and every tick with a seated player. After the
[delay](lang.md#ports), the world stops ticking unless it awaits an
answer. Sleeping too soon could lose its asker row and cause a repeat.
A save can mark a world asleep only when it has no children or recording
buffer. Once saved, the node can release its memory and table entry.
Launch skips sleeping worlds.

The next question wakes the world at its next instant. Time asleep
doesn't count as play, and the world may have lost its asker rows.
Apply [missed edits](plan.md#6-migration-programs) before answering.
If migration fails, keep the save and pending questions. Other worlds
can still take their edits.

Follow any rollback at launch (§4). If the newest save proves damaged
on wake, use the older one. Peers keep answers they received after that
save. If neither copy works, retain the index entry and leave questions
pending.

### Transferring an item between worlds

A row and question number suppress repeated decisions. A joint save
also lets the two worlds [resume](#4-lease-and-checkpoint) at one instant.
Independent rollback on two machines can still lose a transferred item.
For example, a receiver might acknowledge an item before saving it. If
the sender saves the removal and the receiver rolls back, neither saved
state contains the item.

### Pending questions during a plan change

Deliver outstanding decisions before switching
[co-running worlds](../src/puckc/README.md#playing-worlds) together.
Decide no new questions during this drain. Running scripts don't delay
it. Stopped worlds take their answers on recovery unless the
[question type changed](layout.md#7-zero-initialization-and-derived-migrations).

## 6. Prepare, switch and report

A **prepare** acknowledgement records whether a candidate plan is ready.
A **report** records the outcome of an offer. The local node stores
unsigned prepare and report bodies with node ID zero.

```
prepare body = tag("puck.prepare.v1") ‖ world[32] ‖ u32 epoch ‖ node[32] ‖ predecessor[32] ‖ candidate[32] ‖
               u32 status (1 ready with '' reason, 2 refused with non-empty reason) ‖ str reason
prepare      = prepare body ‖ str scheme ‖ u32 n ‖ sig[n]
```

After [admission](budget.md#5-node-pools-and-admission), the worker
stores a ready acknowledgement independently of
[pipeline preparation](frame.md#5-the-frame-thread). A live offer
specifies the earliest switch tick. A scheduled switch requires that exact
tick (`NOD15`).

Offers at the same time are one edit: if a world refuses its plan, the others refuse theirs
(`NOD01`), and all keep their current plans. See [plan §4](plan.md#4-one-tick-in-order)
for migration refusal. A release naming the current plan gets its original activation tick.
Rollback requires a later release.

`puckc run` offers plans through the store's `edit` file. If the file is
missing, unreadable or incomplete for any world, no world takes an edit.
The node logs the problem once (`NOD35`).

The report signature covers the first seven ASCII lines including each
line feed (LF). Use lowercase hexadecimal digits and decimal numbers
without leading zeros. A refusal requires a nonempty printable ASCII
reason (`0x20..0x7e`). Validate the bytes before decoding (`INP12`).
The last line contains the signature (`INP17`).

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

The window thread collects keyboard, pointer, text and controller events
in a single stream. It writes them to a circular buffer, the
[`Devices.Ring`](../src/std/input/devices.puck). The tick thread reads
the events, routes them to players and converts them to seat commands.
Device clocks, drivers and keyboard layouts can differ across systems.
The recording captures the resulting numeric input for each tick.

### Event buffer

Align the ring to 64 bytes. The first 64 bytes form the header.

| Offset | Type | Meaning |
|---|---|---|
| 0 | `u32` | `capacity`, 4,096 events (a power of two) |
| 4 | 4 bytes | Zero |
| 8 | `u64` | `written`, number of events published |
| 16 | `u64` | `read`, number of events consumed |
| 24 | `bool` | `leaves`, set on window event 3 and cleared by the reader |
| 32 | `u64` | `opened`, host clock in nanoseconds when the ring opened |
| 40 | 24 bytes | Zero |

Event `n` occupies 16 bytes at offset `64 + 16 × (n mod capacity)`.
For example, event 4,096 uses the slot that previously held event 0.

```
u16 kind, u16 code, u32 device, i32 value, u32 microseconds
```

Write the event before releasing `written`. Acquire that count before
reading and release `read` after consumption. The
[memory ordering rules](pir.md#34-words-that-threads-share) ensure the
reader can see a complete event before the writer reuses the slot.
A full ring drops ordinary events, and a driver tells what it could
not tell with the next report.

The timestamp counts microseconds since `opened`. It wraps after about
71 minutes. Use the best available estimate of when the input occurred,
from the device or kernel clock where available. The number of a device is the same
whenever it comes. The keyboard, mouse and screen use device 0.

### Event codes

| Kind | Code | Value |
|---|---|---|
| 1 axis | `0, 1` left stick x/y, `3, 4` right stick x/y, `2, 5` left/right triggers | Sticks `-32767..32767` with positive y down, triggers `0..32767` |
| 2 button | Bit index in [`Gamepads.Buttons`](../src/std/input/gamepads.puck) | `1` down, `0` up |
| 3 key | Physical key position, using evdev `KEY_*` numbers below 256 on all systems | `1` down once per press, `0` up |
| 4 text | UTF-8 byte count `1..4` | One Unicode scalar encoded in UTF-8 in memory order, unused bytes zero |
| 5 pointer or wheel | `0` client position, `1` vertical wheel, `2` horizontal wheel, `3` relative motion with exclusive mouse access (§8) | Signed coordinates, x in the low 16 bits and y in the high 16 bits, or signed wheel delta with 120 units per step |
| 6 pointer button | `1` left, `2` right, `3` middle, `4` X1, `5` X2, up to 16 | `1` down, `0` up |
| 7 window | `1` resize, `2` close, `3` save now because the window might never resume, `4` lost keyboard focus, release all controls | Respectively `width × 2^16 + height`, `0`, `1`, `0` |
| 8 gamepad | [Controller family](../src/std/input/gamepadmodels.puck) | `1` connected, `0` disconnected |
| 9 contact | Contact number, kind and phase packed as described below | x in the low 16 bits and y in the high 16 bits, in client pixels or units of 1/65,535 of the touchpad's width and height from its upper left corner |
| 10 force | Code of the contact that follows | Pressure up to 65,535 |
| 11 motion | Pair index `0..4` | Two signed 16-bit components, as described below |
| 12 power | `0` unknown, `1` battery, `2` charging, `3` charged, `4` plugged in without charging | Charge percentage |
| 13 composing | `0` starts a new composition, other codes as for text | At code 0, byte offset of the caret. Otherwise, a scalar of the text the input method is still composing. |
| 14 letter | Physical key position | Unicode scalar produced by that key on the current layout |

**Contact codes.** Bits 0–5 hold the contact number. Bits 6–9 select
mouse (1), finger (2), pen (3), right touchpad (4) or left touchpad (5).
Bits 10–11 give the phase, from 0 to 3 in the order begin, move, end,
cancel.

**Motion.** Read each pair low half first. The x-axis points right,
y points up and z points toward the player. A quaternion is a
four-component representation of orientation.

| Code | Low 16 bits | High 16 bits |
|---|---|---|
| 0 | Rotation x | Rotation y |
| 1 | Rotation z | Acceleration x |
| 2 | Acceleration y | Acceleration z |
| 3 | Quaternion x | Quaternion y |
| 4 | Quaternion z | Quaternion w |

Rotation measures the change since the previous sample in units of
`2⁻¹⁸` turns. Acceleration uses units of 1/4,096 g. Quaternion components
use units of 1/32,767.

### Platform input drivers

The platform layer opens the device and moves bytes. The
[drivers](../src/std/input/drivers.puck) decode reports into events and
prepare bytes to send back. They make no system calls. On Linux,
[SteamInputs](../src/std/input/steaminputs.puck) selects a single input
path for each controller and determines which commands Puck can send
to a device managed by Steam.

| Feature | Windows | Linux | Browser |
|---|---|---|---|
| DualSense and Edge, Switch Pro, Steam Controller (2015 and 2026) | Human Interface Device (HID) reports | `hidraw` | Browser mapping |
| Steam Deck | Xbox gamepad through Steam | `hidraw`, or Steam's gamepad plus motion from raw reports | Browser mapping |
| Xbox | XInput, plus GameInput for trigger motors | evdev | Gamepad API |
| Other gamepads | XInput-compatible | Devices with `BTN_SOUTH` | Those that are `standard` |
| Motion, touchpads, lights, trigger effects, battery | Through HID | Through `hidraw`, with battery also available through evdev | Unavailable |
| Rumble | Yes | Yes | `vibrationActuator`, including triggers in Chrome and Edge |
| Press timing | Device clock or 4 ms polling | As on Windows, plus the kernel clock for evdev | Event timestamp or 4 ms polling |
| Text | `WM_CHAR` | libxkbcommon with dead keys and Compose | Hidden text field |
| Input methods | IMM32 composition and candidate window placement | No XIM or IBus support | `composition*` events |
| Letters on the current layout | `MapVirtualKey` | libxkbcommon | Chrome and Edge |
| Finger and pen input | `WM_POINTER` with pressure | Fingers through XInput 2.2 without pressure | Pointer events with pressure |

For device trials, set `PUCK_INPUT` to a
[scripted input file](../src/std/input/scripteddevices.puck) containing
timed actions, or to `none` for no devices. The trial driver turns the
actions into device reports. Either setting disables local player
input. On Linux, `PUCK_DEVICES` names a directory to use in place of `/`
for device discovery. It contains files in place of `/sys/class` entries
and pipes in place of devices in `/dev`.

### Player input for each tick

There are four local player places. A returning gamepad gets its previous
place if free, otherwise the first free place. A place still represents
a player when no device is attached. The keyboard, mouse, screen and
text input belong to the first player. Using them counts as having a
device. In a window, that player can occupy a seat for keyboard input
even before the first key press.
Only recordings admit other seat types (`NOD03`).

| Seat record | Input for one tick |
|---|---|
| [`Gamepads.Gamepad`](../src/std/input/gamepads.puck) | Sticks and buttons. The first player can also use the substitutes below. |
| [`PlayerDevices.State`](../src/std/input/playerdevices.puck) | Keys, mouse, gamepad, fingers, pens, motion, the last eight presses with their time in the tick, a new letter from the keyboard layout and any change of active device. A finger still controls the virtual stick. |
| [`Bindings.Given`](../src/std/input/bindings.puck) | Up to 32 commands mapped by the world's `commands` table (§8). Each reports whether it is active, began or ended, and when it began within the tick. The first four can express two-dimensional movement. This record stores commands without the original keystrokes. |
| [`TextInput.Text`](../src/std/input/textinput.puck) | Committed text and text still being composed for the first player while `writing` is enabled (§8). No player occupies this seat. |
| [`Datagrams.Batch`](../src/std/datagrams.puck) | Incoming datagrams (§9). No player occupies this seat. |

The first three record types also support `[T?; n]` for `n` places. An
empty place or a player without a device yields `none`. A connected
gamepad at rest is present. Omit a command if the single record consists
entirely of zeros, or if every element of the optional array is `none`.
A press since the last tick that consumed input counts even if the player
has already released the control.

**Gamepad substitutes for the first player**

| Input | Gamepad control |
|---|---|
| Arrow keys or WASD | Left stick |
| Space, Enter, E, Q | South, east, north, west buttons, respectively |
| Left and right Shift | Corresponding shoulder buttons |
| Z, C | Left and right triggers |
| Backspace, Escape | Back and Start |
| Finger or mouse drag | Stick centered where the drag began |
| Short tap, second finger | South, east |

**Bindings.** [`How`](../src/std/input/bindings.puck) selects an
immediate press held until release (`held`), a short press (`tap`),
a sustained press (`hold`), a second press (`double`) or a switch
between on and off (`toggle`). Timing uses microseconds in the event
stream, independent of the world's tick rate.

If several bindings match one control, use those that require the most
additional controls to be down. For example, Ctrl+S takes precedence
over S alone. When the world changes its table, all commands end.
Only held controls bound to directions can continue under the new table.

Programs outside a world can use the same stream. Open a window through
[`Os`](../src/os/os.puck), pass the ring and
[`InputRequests`](../src/std/input/inputrequests.puck) to `pump`,
and read [`Devices.Connected`](../src/std/input/devices.puck).
[`Glyphs`](../src/std/input/glyphs.puck) supplies the name and icon for
a control on the active device.

### Who has the focus

A window can contain a tree of **parts**. A part can be a world on this
node, a program's view, the image of another program or an on-screen
control. One [`Focus`](../src/std/input/focus.puck) router per node,
in `Connected.focus`, sits between the event ring and all seats and
readers.

The drawing code calls `arrange` with the parts in drawing order, main
part first. It supplies each part's position in its parent and the pixel
dimensions of its picture. [`HitTests`](../src/std/input/hittests.puck)
uses fixed-point arithmetic to find the part and pixel under a point
without reading pixels back from the GPU.

Each player has one focused part for keyboard, gamepad, touch and text
together. Players sharing a window can focus different parts. Focus
changes on a pointer press, a player control or the disappearance of
the focused part. A press outside all parts selects the main part.
A part cannot request or take focus.

**Changing focus.** From the tick of the change, the previous part gets
neutral input. A connected device appears at rest, and an absent device
remains absent. The player keeps the seat. The recording captures this
neutral input, so replay doesn't need the window arrangement.

The newly focused part starts with no held input. A control held across
the change must be pressed again before it counts. Neither part receives
its release. A stick or trigger must first return near its rest position.
For example, holding a movement key while opening a chat doesn't send
that held key to the chat.

**Limits on a part.** A focused part can request exclusive pointer
access, gamepad motion, text input with an input method and device
effects. Worlds use [exports](#8-device-requests-and-other-world-exports).
Views use [`InputRequests`](../src/std/input/inputrequests.puck).

No part can prevent the player from reclaiming focus, intercept a
reserved player control or observe another part's input or presence.
A world cannot open another program as a part. Only the player can
authorize such a part (`by_player`).

**Player controls.** The player's table binds `mute`, `deafen`, `talk`,
`trade`, `arrange` and `back`, plus 16 program-defined commands. These
bindings apply to keys, mouse buttons and gamepad buttons regardless
of which part has focus. A command reserves a control only while a
handler answers it (`answers`). For example, when a lone world has
nothing to trade with, it receives the button normally.

A reserved control's press and release never reach a part, even if
focus changes between them. A part of kind `control` can provide the same
command on a touchscreen without taking focus. Programs read their
commands through `Devices.mine_of`. These commands never enter a tick.

| Command | Default control | Effect |
|---|---|---|
| `back` | Ctrl+Alt+Escape | Return focus to the main part and release exclusive pointer access. The part can recapture the pointer on the next press on it. |
| `trade` | Ctrl+Alt+Enter or tap the controller's logo button | Swap the focused part with the main part. If the main part has focus, swap with the next part. Give all players focus on the new main part. |

The router applies these changes in event order, so the next event
reaches the new focus. Only drawing code sees the pointer hovering
over an unfocused part (`Devices.hover`) or a wheel event over it.
Neither enters a tick. A world displaying a picture on its own surface
can use `HitTests.on_surface` with a fixed-point ray during its tick.

**Multiple worlds.** A local player can occupy seats in up to four
worlds in one window. The player table treats them as distinct slots.
In world `n`, numbered from zero, `slot = 4 × n + local player place`.
The player receives a place when focus first reaches that world.

[`puckc run --beside`](../src/puckc/README.md#playing-worlds) makes the
first four standalone worlds parts. The node displays and plays audio
from the main part alone.

### Where a player is

A player keeps one seat place across device changes. Assign new players
to free places in plan order in the first standalone world in
[boot order](abi.md#entry-points). If it is full, wait for a place
there. Other worlds receive players by transfer. The window follows
slot 0, defaulting to that first world. A replay uses recorded players
only and appears only in the absence of a standalone live world.

`_world` stores a `u64` [mark](../src/node/players.puck) for each
[seat place](layout.md#6-the-world-arena). Zero means the place is
empty. Otherwise use the following formula.

```
mark = 256 × moves + 1 + slot
```

Increment `moves` on assignment. For example, slot 0 has mark 257
after one assignment and 513 after two. After a transfer or rollback,
two worlds might claim the same player. The greater mark wins. Clear
the other claim in that world's next input. If no world claims the
player, repeat initial assignment with `moves` one above the last known
count.

### Transferring a player between worlds

[`seat gamepads from enter`](../cases/seat.puck) reserves a destination
place `gamepads[who]` for each asker. A world created by a `new` port
ends as soon as it answers, so it cannot receive a player
([`W017`](../cases/refused/W017-6.puck)).

1. **Choose the player.** If the asking world has no seat of the
   destination record type, the question carries no player. Otherwise
   at least one seat of that type must match the port's place count. A question at place `i`
   carries the player, if any, at place `i` of the first matching seat.
   The earliest open question at that place takes precedence.
2. **Wait for delivery.** From the next tick until delivery, the asking
   world sees the device at rest. A connected device supplies zeros.
   An absent device gives `none`.
3. **Apply the decision.** On `true` or a present `T?`, the deciding
   world sets the incremented mark immediately and reads the device
   from its next tick. The asker loses it on delivery. On `false` or
   `none`, the player stays with the asker.

The destination place stays occupied until another transfer. When all
places are taken, the node answers `false` or `none` without calling
the world.

## 8. Device requests and other world exports

The node recognizes [exports](lang.md#ports) with the names below.
The composer checks their types (`W018`). The node reads requests after
each tick of the world in the window. Device effects also follow the
players in other worlds.

| Export | Type | Meaning |
|---|---|---|
| `sound` | `[i16x2; N]` | Stereo samples for this tick, left channel first. The sample rate is `N × tick rate`, from 8,000 to 192,000 sample pairs per second. |
| `mouse` | `bool` | Request exclusive mouse access. Hide the pointer, confine it to the window and report relative motion. Requires focus and a `PlayerDevices.State` or `Bindings.Given` seat. |
| `commands` | `[Bindings.Bind; N]` | Map controls to commands for `Bindings.Given` seats. The table belongs to world state, so rebinding persists across saves and replay. |
| `motion` | `bool` | Request gamepad motion and orientation. Without it, `PlayerDevices.State` omits that information. |
| `haptics` | [`Haptics.Effects`](../src/std/input/haptics.puck), or `[Haptics.Effects; n]` for the places of its seat | Control motors, trigger resistance, lights and touchpad pulses for the world's players. Effects persist as requested and end 250 ms after the last tick. Without an effect, a light identifies the player. |
| `writing` | [`TextInput.Writing`](../src/std/input/textinput.puck) | Enable text input and give the caret position. Only then can an input method receive keys or a phone display its keyboard. |
| `over` | `bool` | End the game. The node saves and exits as if the window had closed. |
| `datagrams` | [`Datagrams.Batch`](../src/std/datagrams.puck) | Specify where to receive datagrams and which ones to send after this tick (§9). |
| `parting` | `[u8; N]` | Final UTF-8 message through the first zero byte, with optional `ESC [ ... m` color sequences. After the node exits, `puckc run` reads the message and writes it to the terminal. |

### Audio timing

The tick thread writes stereo sample pairs into a
[ring of 16,384 pairs](../src/node/stages.puck). The sound thread reads
them. For example, 800 pairs per tick at 60 ticks per second supply
48,000 pairs per second.

The system clock schedules ticks and the audio device runs on its own
clock. To keep the two in step, playback can speed up or slow down by
up to one part in 200 (0.5%). The sound thread measures the samples
remaining after filling all available space on the device. The target is
8–16 ms of audio left in the ring just before the next tick.

| Platform | Additional audio queued on the device | Typical tick-to-speaker delay, plus system latency |
|---|---|---|
| Windows | 25 ms | 45–60 ms |
| Linux | 30 ms | 45–60 ms |
| Browser | 80 ms | 100–110 ms |

A late tick first consumes the reserve. A delay of about 15 ms can be
inaudible, or about 8 ms for a device that takes 21 ms of audio at once.
A browser can absorb a longer delay. Missing samples produce silence.
Counted runs and nodes without a window play no audio. Playback timing
never feeds back into simulation.

## 9. Datagrams between machines

A **datagram** is a message sent as a unit. A world can send and receive
up to 16 datagrams per tick, each with up to 120 payload bytes. Treat
received messages as untrusted. They can be lost, duplicated or delivered
out of order, and the sender's identity is unauthenticated.

The world's `datagrams` export specifies a UDP port and whether to accept
traffic only from the local machine. The node opens that port. Before
each tick it copies incoming messages since the previous tick into the
[`Datagrams.Batch`](../src/std/datagrams.puck) seat. A recording
includes these messages, and a replay sends and needs none.

Only the world in the window can use this interface. Without a window,
the same rule applies to the world that would be displayed. Start the node
with [`--network`](../src/puckc/README.md#playing-worlds) to enable it
(flag 4 in the [boot record](../src/std/contracts/boots.puck)).
Browsers have no UDP interface. The [page server](web.md#10-datagrams)
carries datagrams for them.
