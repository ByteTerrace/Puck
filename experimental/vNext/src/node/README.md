# The node

The node runs worlds: it is the plan the stub starts (`spec/abi.md` §1), written in the language and composed by `puckc`
(`node Windows` and `node Linux` in `scheduler.puck`). It ticks each world as its authority, switches a world to a new plan
while it runs, and publishes what a frame reads.

| Module | What it does |
|---|---|
| `scheduler` | the world table, the ticks, prepare and switch, reports, `run` and its worker |
| `plans` `layouts` `migrations` `inputs` `boots` | read the spec's formats and run what they describe |
| `presents` | the present region's slots (`spec/layout.md` §10) |
| `devices` | the platform's event ring, and seats' commands from it (`spec/input.md` §7) |
| `frames` | the platform, swapchain and frame threads, through Os and the shared GPU executor |
| `reader` | bounds-checked fields in order |

## The tick thread and its worker

`run`'s thread ticks. The **worker** does what may take long: it fetches, checks and maps plans, frees them, and writes
reports. They share the world table in the node's declared state. Each word has one writer at a time, and the word that
hands the rest over is written last (`spec/pir.md` §3.4). A thread rings the other's bell (`work`, `bell`) after it.

| `world.state` | Set by | Then |
|---|---|---|
| 1 preparing | `run`, from the boot record | the worker makes the first plan and sets tick 0, or empties the place |
| 2 active | the tick thread, when that plan is ready | it ticks when due |
| 3 dormant | the tick thread: its recording is played, or its seats' commands do not fit its plan | its state stays |

State 4, retiring, is kept for a world that leaves; nothing sets it yet.

| `candidate.state` | Set by | Meaning |
|---|---|---|
| 1 ready | the worker | a generation is whole, and may switch at tick `at` or the first after it |
| 2 switched, 3 refused at its tick | the tick thread | the worker reports it, then sets 0 |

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

## What other threads call

| Export | Caller | |
|---|---|---|
| `offer(host, node, world, plan, release, at)` | the channel's poller | a plan to switch to at tick `at` or the first after it is ready; false while the last offer is in hand |
| `events()` | the os module's platform thread | the ring it puts device events in; null before `run` has begun |
| `watch` `scene` `drawn` | the frame | below |
| `stop(host, node)` | anyone | `run` returns 0 after the tick in hand |

A frame calls `watch(node, world, true)` once. Each frame, `scene(node, world, out)` gives the number of the plan to draw
(0: none yet) with its present region, schema, frame program and rate. The frame pins a slot of that region
(`presents.puck`), draws, and unpins it. When the GPU is done with every older scene it calls `drawn(host, node, world, number)`,
and only then may an older plan's memory go. A tick never waits for a frame: with every other slot pinned the tick goes
unpublished, and an undrawn plan only makes the next offer wait. After `watch(node, world, false)` no frame holds a plan, and
what was held goes when the worker next wakes.

## What this node does not do yet

- It refuses a plan with ports or exports (`NOD01`). Ports arrive only as `TickInput` records: no world reads another's arena.
- It refuses a layout with a pool, a handle or a stream (`NOD02`), and a seat that is no `Stick` (`NOD03`).
- It does not take over from a running node (`boot` reason 3, `NOD09`).
- It writes no checkpoint, so after a restart (`boot` reason 2) a world keeps its identity and starts again at tick 0.
- Reports and prepare bodies are unsigned and name node zero: the HostTable has no entry that signs with the node's key, and
  the boot record does not say who the node is.

## Refusals

A report and a log line carry the code of the spec the bytes broke (`PLN`, `LAY`, `INP`, `BUD`, `PKM`), or one of these.

| Code | Meaning |
|---|---|
| `NOD01` | the plan has ports or exports |
| `NOD02` | a layout holds a pool, handle or stream, or nests deeper than sixteen |
| `NOD03` | no device reaches a seat's layout |
| `NOD04` | the recording was made in another world |
| `NOD05` `NOD06` | a product is not on the channel; the network failed |
| `NOD07` | the plan is another family's, or no world's |
| `NOD08` | the plan's code has no tick or migrate where it says |
| `NOD09` | the boot record asks for a takeover |
| `NOD10` | the boot record has more worlds than the table |
| `NOD11` | the stub gave no thread for the worker |
| `NOD12` | the OS gave no pages for the plan's code |
