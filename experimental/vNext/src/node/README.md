# The node

[Scheduler](scheduler.puck) owns the world table. Publish the [handoff word](../../spec/pir.md#34-words-that-threads-share)
last, then ring
the receiving thread’s bell. Apply the [trial rule](../../spec/release.md#selection-and-trial)
before reporting readiness. An empty boot or recording cannot pass a trial.

## Replay and hot update

For [replays](../../spec/release.md#installed-worlds-and-replays), compare
the logged chain and state hash after each tick.

For [local play](../../bootstrap/Compiler/README.md#playing-worlds)
the worker reads `host.edit` and offers every world its plan when one changes. Publish objects
before replacing that file. The node logs once when there is no such file, or it cannot be read
or lacks a world (`NOD19`), and once when edits arrive again.
On resume, settle the initial offers before the first tick.

Offers that are pending together are one edit. The worker prepares them all (`made`) and `join`
hands them over (`ready`) or refuses them all. `switch_together` then waits until no decided answer
is under way, migrates every world and moves all of them or none. A moved world reads and is read
in its new plan at once. Its next tick publishes the new scene and reports.
A fixed tick count is of the fastest world. It starts at the resumed tick and ends
with the normal shutdown checkpoint.
The worker prepares each scheduled switch like a channel offer, holding the offer slot
until the last request is admitted or refused. Prepare tick one during startup.

## Instants

The worlds of a boot start at one instant, once each has its first plan or has failed.
`turn` then runs the due ticks of all worlds in the order of their times. At one
instant it calls `seal_world` for every due world before it calls `tick_world` for any,
because [ports](../../spec/input.md#5-ports) read the other worlds' arenas while sealing.
No two worlds of an instant depend on each other within one of these steps, so the threads share the worlds of each.

An instant must cost nothing for a world that has no part in it. So never loop over the table: [Sets](sets.puck)
say which worlds are awake, ask, start others, leave or wait for the worker, with one word for 64 places. The time of each next tick
stands apart from the worlds, with the earliest of each 64, so that an instant skips the blocks in which nothing is due.
Change the state of a world with `become` and that of its candidate with `hand`, which keep the sets right. Call the worker
with `call_worker`, as it looks only at the worlds that it was called for and those that it is not done with.

## World and candidate states

| `world.state` | Set by | Then |
|---|---|---|
| 1 preparing | `run`, from the boot record, or the tick thread for a question | the worker makes the first plan and sets tick 0, or empties the place |
| 2 active | the tick thread, when that plan is ready | it ticks when due |
| 3 dormant | the tick thread: its recording is played | its state stays |
| 4 stopped | the tick thread: [a tick failed](../../spec/plan.md#a-tick-that-fails) | its state is that of its last completed tick |
| 5 pattern | the tick thread: a port [starts worlds](../../spec/input.md#a-question-that-starts-a-world) of its family | it takes edits and does not tick, until no port does |
| 6 leaving | the tick thread: no open question names this started world | the worker frees its memory |
| 7 gone | the worker | the save thread takes it out of the index of worlds and empties the place |

An edit lets a stopped world [go on](../../spec/plan.md#a-tick-that-fails). The worker logs the stop first (`failure_length`), and until then the
tick thread takes no edit.

When a world is dormant, or a replayed world stops, the worker refuses pending switches and releases their memory. The last running plan and
its last published scene stay in place. See [switch reports](../../spec/input.md#6-prepare-switch-and-report).

| `candidate.state` | Set by | Meaning |
|---|---|---|
| 1 made | the worker | a generation is whole and waits for the other worlds of the edit |
| 2 ready | the worker | it may switch at `at`, or later for an edit |
| 3 moved | the tick thread | the world's state is in it, and its first tick is to come |
| 4 switched, 5 refused | the tick thread, or the worker after a first tick that failed | the worker reports it, then sets 0 |
| 6 missed deadline | the tick thread | the worker reports a late publication and discards the generation |

On every wake reclaim for all worlds first (`collect_all`), before [admitting offers](../../spec/budget.md).
A later world can free a place for an earlier one. Each world has three generation
slots. Keep pool offsets in state. Migrate into a fresh arena so refusal needs no undo.

## The window

[Win](../os/win/README.md) and [Linux](../os/linux/linux.puck) run on the
platform thread. Win32 requires the creating thread to
[dispatch messages](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-peekmessagew)
and [destroy the window](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-destroywindow).
The frame thread presents world 0. Without a window system the node still ticks.

The platform wakes the tick thread after publishing device events. A window close requests `stop` through
the same ring. The platform keeps pumping while the frame finishes its last presentation and the swapchain
worker stops. It closes the GPU before destroying the window. The tick thread waits for both the platform
and the worker to finish before returning to the stub.

Treat external window destruction or a lost X connection, even during open,
as a normal close. A [display failure](../../spec/frame.md#5-the-frame-thread)
(`NOD11`, `NOD22` and above) stops play with checkpoints and exit 4. Leave the diagnostic last
in the log for the stub to display.

### Releasing scenes

Call `watch(node, world, true)` before reading scenes. After the GPU
releases every older scene, call `drawn(host, node, world, number)` so
the worker can reclaim those plans. A refused program also releases
older plans because the fallback has independent storage.
Call `watch(node, world, false)` to wake the worker on the last release
even if no further frame will run. See [frame slots](../../spec/layout.md#10-present-blocks-and-snapshot-tags).

## Quit and resume

Check quit and stop before each instant, including in a late batch. Follow the
[ABI wake order](../../spec/abi.md) even when no tick is due.
After the worker and platform return, checkpoint each world that ticked.
Log `world <family> <id>: checkpoint <hash> after tick <t>`.
For replay use that hash with `--from`. Only device worlds update the index of worlds.

For [periodic saves](../../spec/release.md#installed-worlds-and-replays)
the worker commits space for a copy of every playing arena, and `save_play` begins the copies between two instants.
[Snapshots](snapshots.puck) makes them on the save thread while the worlds tick.
`agree` holds the first tick back until the resumed worlds are of one instant. The save thread
alone reports failures. Update the parent and saved tick on success
before releasing the copy. On quit follow the [save protocol](../../spec/abi.md#5-the-hosttable-v1)
before writing the final checkpoint, even at the same tick.
