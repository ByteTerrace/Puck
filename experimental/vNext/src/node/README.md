# The node

[Scheduler](scheduler.puck) owns the world table. Check the [HostTable](../../spec/abi.md)
before any host call. Apply the [trial rule](../../spec/release.md#selection-and-trial)
before reporting readiness. An empty boot or recording cannot pass a trial.
For runtime codes see [Refusals](refusals.puck).

## The tick thread and its worker

`run`'s thread ticks. The **worker** does what may take long: it fetches, checks and maps plans, frees them, and writes
reports. They share the world table in the node's declared state. Each word has one writer at a time, and the word that
hands the rest over is written last (`spec/pir.md` §3.4). A thread rings the other's bell (`work`, `bell`) after it.

For a recorded world the tick thread logs the chain and state hash after each completed tick,
including switches and migration refusals.

## Replay and hot update

For commands see [installed worlds and replays](../../spec/release.md#installed-worlds-and-replays).

For [local play](../../bootstrap/Compiler/README.md#playing-one-world)
the worker reads the plan hash from `w/<world>` in the store and calls
`offer` when it changes. Publish objects before replacing this file.
On resume, settle the initial offer before the first tick.
A fixed tick count starts at the resumed tick and ends with the normal
shutdown checkpoint.
The worker prepares each scheduled switch like a channel offer, holding the offer slot
until the last request is admitted or refused. Prepare tick one during startup.

## World and candidate states

Each is an enum in `scheduler.puck` (`WorldState`, `CandidateState`), and memory holds the numbers below.

| `world.state` | Set by | Then |
|---|---|---|
| 1 preparing | `run`, from the boot record | the worker makes the first plan and sets tick 0, or empties the place |
| 2 active | the tick thread, when that plan is ready | it ticks when due |
| 3 dormant | the tick thread: its recording is played, or its seats' commands do not fit its plan | its state stays |

When a world goes dormant the worker refuses pending switches and releases their memory. The last running plan and
its last published scene stay in place. A release naming the current plan gets an acceptance at that plan's original
activation tick without a switch in the input stream.

| `candidate.state` | Set by | Meaning |
|---|---|---|
| 1 ready | the worker | a generation is whole and may switch at `at`, or later for a channel offer |
| 2 switched, 3 refused at its tick | the tick thread | the worker reports it, then sets 0 |
| 4 missed deadline | the tick thread | the worker reports a late publication and discards the generation |

On every wake reclaim across the whole table before [admitting offers](../../spec/budget.md).
A later world can free a place for an earlier one. Each world has three generation
slots. Keep pool offsets in state. Migrate into a fresh arena so refusal needs no undo.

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

### Releasing scenes

A frame calls `watch(node, world, true)` once. Each frame, `scene(node, world, out)` gives the number of the plan to draw
(0: none yet) with its present region, schema, frame program and rate. The frame pins a slot of that region
([`Presents`](../std/presents.puck)), copies it, unpins it and draws. When the GPU is done with every older scene it calls `drawn(host, node, world, number)`,
and only then may an older plan's memory go. A frame program refused at prepare also releases older plans. The fallback
program owns its bytes and pipelines separately and reads no present region. This lets the next offer repair the refusal.
A tick never waits for a frame. With every other slot pinned the tick goes unpublished. `watch(node, world, false)` releases the frame's
hold and wakes the worker even when no more frames will be drawn.

## Quit and resume

Check quit and stop before each due tick, including in a late batch. Follow the
[ABI wake order](../../spec/abi.md) even when no tick is due.
After the worker and platform return, checkpoint each world that ticked.
Log `world <family> <id>: checkpoint <hash> after tick <t>`.
For replay use that hash with `--from`. Only device worlds update the install record.

[Resume](../../spec/input.md) accepts the checkpoint plan at tick `t`.
Retry a held file for 15 seconds. Offer any different device boot plan from `t + 1`.

## Saved as it plays

For [periodic saves](../../spec/release.md#installed-worlds-and-replays) the worker commits
room for the largest playing arena. The save thread calls
`host.save`. `saver.word` is 0 when the copy is free, 1 while it is stored and 2 once the stub claims the record write.
The save thread alone reports failures. It updates the world's parent and saved tick on success before returning the word to 0.
On quit, `end_saves` cancels at 1 or waits at 2. The node then writes its own checkpoint even if the minute save was at that same tick.

## Display failure

Where the game cannot be shown, `NOD11` and from `NOD22` on, the node saves its worlds and ends: the code and its sentence are the last
line of the log, `run` returns 4, and the stub shows that line where there is no console. A platform without windows is no such case.
