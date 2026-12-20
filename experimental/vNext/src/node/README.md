# The node

The node runs worlds: it is the plan the stub starts (`spec/abi.md` §1), written in the language and composed by `puckc`
(`node Windows` and `node Linux` in `scheduler.puck`). It ticks each world as its authority, switches a world to a new plan
while it runs, and publishes what a frame reads.

Before calling any host entry the node compares the HostTable header with `puckc`'s `host_interface_hash`.
It calls `host.ready()` once every world requested at boot has completed a tick, skipping worlds whose saves are both
missing or damaged by hash (`spec/release.md` §4); when every boot world has lost saves, it waits five seconds after
the last verdict. An empty boot, any other refused world or an empty recording leaves a trial unpromoted. The device
ring has capacity 1024 before `events()` exposes it.

| Module | What it does |
|---|---|
| `scheduler` | the world table, the ticks, prepare and switch, reports, `run` and its worker |
| `plans` `layouts` `programs` `inputs`, and `std`'s `boots` | read the spec's formats; `plans` runs a tick too |
| `migrations` | runs a migration program from one arena into another |
| `refusals` | why a plan, a layout, a recording or a checkpoint is refused or the game cannot be shown: the codes and their words |
| `std`'s `presents` | the present region's slots (`spec/layout.md` §10) |
| `states` | the state hash (`spec/layout.md` §9) |
| `devices` | the platform's event ring, and seats' commands from it (`spec/input.md` §7) |
| `frames` | the platform, swapchain and frame threads, through Os and the shared GPU executor |
| `reader` | bounds-checked fields in order |

## The tick thread and its worker

`run`'s thread ticks. The **worker** does what may take long: it fetches, checks and maps plans, frees them, and writes
reports. They share the world table in the node's declared state. Each word has one writer at a time, and the word that
hands the rest over is written last (`spec/pir.md` §3.4). A thread rings the other's bell (`work`, `bell`) after it.

For a recorded world the tick thread logs the chain and state hash after each completed tick,
including switches and migration refusals.

## Replay and hot update

`puck run <store> --record` makes such a recording: each world of devices keeps its seats' commands, and the log names it
when the node ends (`spec/input.md` §2).

`puck run <store> --play slice <recording> --switch 301 <plan>` supplies a boot schedule alongside the recorded
commands. Each world has its own list in tick order. The worker puts the next item through the same prepare,
retirement reservation and acknowledgement as a channel offer. It holds the offer slot until the last scheduled
request is admitted or refused. A request for tick one gets its first preparation attempt during startup.

The tick thread seals a scheduled switch only at its named tick. A world that plays a recording waits before that
tick until the plan is ready or refused. One that is played live goes on: if preparation runs late or a retiring plan still
holds the space at that tick, the old plan keeps running, the worker reports the refusal and the next request can proceed. A live channel offer instead names the earliest tick at which it can switch.

`node/replay-schedule` compares all 600 published lines with the offer path. `stub/play-trace` runs the same replay
through the stub against the shared model over real plan hashes. `node/golden-trace` uses the stand-in plan hashes
of `spec/vectors/chain/slice-trace.txt`.

## World and candidate states

Each is an enum in `scheduler.puck` (`WorldState`, `CandidateState`), and memory holds the numbers below.

| `world.state` | Set by | Then |
|---|---|---|
| 1 preparing | `run`, from the boot record | the worker makes the first plan and sets tick 0, or empties the place |
| 2 active | the tick thread, when that plan is ready | it ticks when due |
| 3 dormant | the tick thread: its recording is played, or its seats' commands do not fit its plan | its state stays |

State 4, retiring, is kept for a world that leaves; nothing sets it yet.

When a world goes dormant the worker refuses pending switches and releases their memory. The last running plan and
its last published scene stay in place. A release naming the current plan gets an acceptance at that plan's original
activation tick without a switch in the input stream.

| `candidate.state` | Set by | Meaning |
|---|---|---|
| 1 ready | the worker | a generation is whole and may switch at `at`, or later for a channel offer |
| 2 switched, 3 refused at its tick | the tick thread | the worker reports it, then sets 0 |
| 4 missed deadline | the tick thread | the worker reports a late publication and discards the generation |

Before acknowledging an update the worker reserves a retirement place for the running generation. A refusal gives
the place back. After a switch the old generation keeps it until reclaimed. Each time the worker wakes it reclaims
across the whole table before admitting offers, so a later world can free a place for an earlier one.

A **generation** is a plan in memory: its index and seats' types in the scratch pool, its arena and present region in the
worlds pool, its code in the stub's code pool. A world has three places for one. Its sealed inputs and `TickEnv`s lie beside
them in a ring, which the next plan takes over when it fits, so a world takes exactly the `cpu need` its composer gave
(`spec/budget.md` §3; law `node/memory`). State holds offsets into pools, never addresses.

Everything that can fail does so at prepare, with two exceptions: a migration may refuse the world's data at the switch
tick (`PLN20`), and seats' commands may not fit their plan. A switch migrates into the new arena and never writes the old
one, so the first needs no undoing.

## The window

The Windows plan instances [Win](../os/win/README.md), the Linux plan [Linux](../os/linux/linux.puck).
The platform thread opens the window and GPU, starts the swapchain and frame threads, and pumps the
window. Win32 requires the creating thread to [dispatch messages](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-peekmessagew)
and [destroy the window](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-destroywindow).
The swapchain thread prepares frame programs and replaces swapchains. The frame thread presents world 0.
If the window system is unavailable the platform thread returns and the node still ticks.

The platform wakes the tick thread after publishing device events. A window close requests `stop` through
the same ring. The platform keeps pumping while the frame finishes its last presentation and the swapchain
worker stops. It closes the GPU before destroying the window. The tick thread waits for both the platform
and the worker to finish before returning to the stub.
If Vulkan reports device loss during play, the frame thread logs it and requests the same checkpointed stop.

On Linux a window that another client destroys, or whose X connection is lost (the server ended it, or died), even while it opens,
is a window close too: the log says so in one line, the worlds keep their checkpoints and `run` returns 0.

## What other threads call

| Export | Caller | |
|---|---|---|
| `offer(host, node, world, plan, release, at)` | the channel's poller | a plan to switch to at tick `at` or the first after it is ready. Returns false while an offer is pending or the boot schedule owns the slot |
| `events()` | the os module's platform thread | the ring it puts device events in; null before `run` has begun |
| `watch` `scene` `drawn` | the frame | below |
| `stop(host, node)` | anyone | `run` returns 0 after the tick in hand, each world checkpointed |

A frame calls `watch(node, world, true)` once. Each frame, `scene(node, world, out)` gives the number of the plan to draw
(0: none yet) with its present region, schema, frame program and rate. The frame pins a slot of that region
([`Presents`](../std/presents.puck)), copies it, unpins it and draws. When the GPU is done with every older scene it calls `drawn(host, node, world, number)`,
and only then may an older plan's memory go. A frame program refused at prepare also releases older plans. The fallback
program owns its bytes and pipelines separately and reads no present region. This lets the next offer repair the refusal.
A tick never waits for a frame. With every other slot pinned the tick goes unpublished. `watch(node, world, false)` releases the frame's
hold and wakes the worker even when no more frames will be drawn.

## Quit and resume

The stub's quit word (HostTable entry 28) is read at each turn of the tick thread, after its bell, and the stub rings the
bell when it sets the word, so a quit wakes a node that has nothing due. The scheduler checks quit and stop before each
due tick, even within a batch on a late wake (`node/quit-during-catch-up`). A quit, a window's close and `stop` end `run` the
same way: once the worker and the platform have returned, each world that ticked in this run is kept as a checkpoint
(`spec/input.md` §4) after the tick in hand: its arena's raw bytes, then the checkpoint naming them, both through
`host.store`, and a log line `world <family> <id>: checkpoint <hash> after tick <t>`. A world of devices also gets the
install record's names through `host.checkpoint` (entry 29); a replay's only the log line, which `--from` takes.

A boot world with a checkpoint is prepared under the checkpoint's plan, its snapshot restored as the arena and checked (its
layouts, `LAY10`, and its state hash), its chain, epoch and tick taken, and a replay's recording played on from the next
tick, its scheduled switches at or before the checkpoint's tick behind it. It says `resumes after tick <t> from checkpoint
<hash>`, and its plan is accepted at `t`. When the boot record names another plan for a world of devices (a release
came while it was away), the world switches to it as from a channel offer, from `t + 1`. A checkpoint that does not restore
is said with its refusal, and the world resumes after the one it continued, or does not start: never at genesis
(`spec/input.md` §4, Resume). One another program holds is asked for again for 15 s.

## Saved as it plays

A world of devices is saved once a minute (`spec/release.md` §4). The tick thread copies its arena into the saves pool between two ticks (`save_play`; 4 MiB in 0.2 ms
on a Surface Laptop 5), the worker having committed room for the largest arena that plays, and the save thread hands the copy to
`host.save`. `saver.word` is 0 when the copy is free, 1 while it is stored and 2 once the stub claims the record write.
The save thread alone reports failures. It updates the world's parent and saved tick on success before returning the word to 0.
On quit, `end_saves` cancels at 1 or waits at 2. The node then writes its own checkpoint even if the minute save was at that same tick.
An arena too large for the pool leaves smaller worlds saving as usual.

## What this node does not do yet

- It refuses a plan with ports or exports (`NOD01`). Ports arrive only as `TickInput` records: no world reads another's arena.
- It refuses a layout with a pool, a handle or a stream (`NOD02`), and a seat that is no `Stick` (`NOD03`).
- It does not take over from a running node (`boot` reason 3, `NOD09`).
- Reports and prepare bodies are unsigned and name node zero: the HostTable has no entry that signs with the node's key, and
  the boot record does not say who the node is.

## Refusals

A report and a log line carry the code of the spec the bytes broke (`PLN`, `LAY`, `INP`, `BUD`, `PKM`), or one of these.
`Refusals.Why` names every one of them, and its words are a `match` over it, so a new one without words does not compile.

| Code | Meaning |
|---|---|
| `NOD01` | the plan has ports or exports |
| `NOD02` | a layout holds a pool, handle or stream, or nests deeper than sixteen |
| `NOD03` | no device reaches a seat's layout |
| `NOD04` | the recording was made in another world |
| `NOD05` `NOD06` | a product is neither in the store nor on the channel; the network failed |
| `NOD07` | the plan is another family's, or no world's |
| `NOD08` | the plan's code has no tick or migrate where it says |
| `NOD09` | the boot record asks for a takeover |
| `NOD10` | the boot record has more worlds than the table |
| `NOD11` | the stub gave no thread: for the worker, and the node does not start; or for the window, its swapchain or its frame, and the node ends |
| `NOD12` | the OS gave no pages for the plan's code |
| `NOD13` | the world went dormant before the switch |
| `NOD14` | the store refused the prepare acknowledgement |
| `NOD15` | a scheduled switch was not prepared in time; a world that plays a recording waits for it instead |
| `NOD16` | a checkpoint is not whole, or is another world's |
| `NOD17` | a checkpoint's snapshot does not give its state hash |
| `NOD18` | a checkpoint could not be stored as the node ended |
| `NOD19` | the window's helpers have not ended within what they wait on; the window stays open and finish is asked again |
| `NOD20` | the store cannot read a product now: another program holds the file, or the store refused |
| `NOD21` | the install record has a checkpoint that this run did not continue, and keeps it |
| `NOD22` | the window did not open |
| `NOD23` `NOD24` | there is no Vulkan; its instance was refused |
| `NOD25` `NOD26` | the window got no surface; no device has what the game needs and shows on it |
| `NOD27` `NOD28` `NOD29` | the device refused an object, or a first swapchain; it was lost while playing |

Where the game cannot be shown, `NOD11` and from `NOD22` on, the node saves its worlds and ends: the code and its sentence are the last
line of the log, `run` returns 4, and the stub shows that line where there is no console. A platform without windows is no such case.
