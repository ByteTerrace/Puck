# The node

[Scheduler](scheduler.puck) owns the world table. Publish each [handoff word](../../spec/pir.md#34-words-that-threads-share)
last, then ring the receiving thread’s bell. Keep idle worlds out of the cost of an
[instant](../../spec/input.md#5-ports). Each group of 64 places has a next deadline
and [sets](../std/collections/atomicbitsets.puck) of participants. Use `become` for a world, `hand` for its
candidate and `call_worker` for new work. Bypassing them can leave a world asleep.

## World and candidate states

| World | Who moves it here | What happens next |
|---|---|---|
| preparing | Boot or tick thread | The worker prepares the first plan or reports why it could not start |
| active | Tick thread | Tick when due |
| dormant | Tick thread at end of replay | Keep the last state and scene |
| stopped | Tick thread on [failure](../../spec/plan.md#a-tick-that-fails) | The worker must log the fault before an edit can resume the world |
| stopped | Tick thread at startup if the save [cannot migrate](../../spec/plan.md#7-migration-programs) to the offered plan | The next edit retries migration (`catch_up`) |
| pattern | Tick thread while a port [starts worlds](../../spec/input.md#a-question-that-starts-a-world) | Take edits without ticking |
| leaving | Tick thread or worker when the question closes | The worker frees memory and returns the place through `saver.finished` |
| gone | Tick thread if the index still holds the world awake | A save removes the entry and returns the place through `saver.finished` again |

Before `agree` admits the tick thread, the worker can free boot places. From then on
only the tick thread frees a place or takes one. A failed start stays in `coming`
until `attend` takes the `refused` result. A departing world stays in `going` until
`free_gone` takes the last return from `saver.finished`. The worker drops `called`
and `busy` before returning a place or refusing a start. On a return, `put_away`
takes the notice in `saver.returned` before checking which places the save still owns
(`saver.in_save`). The others can go straight back into use. The save gives notice
again after releasing its places, so a return put off then cannot be missed. In `become`
(`Places.free_place`), storing `.none` comes before clearing `going`, and removing the
place from `used` last makes it free. The next occupant replaces its link in the chain
of ids and leaves the state word alone until `seat`. Lost and refused worlds keep their places.

The next save reuses the pool of the last one. Retire a copy only while its world
still owns it. The worker computes a departing world's digest directly from its
arena so it never keeps pages in room that another save can already be using.

In a counted run or a text replay, neither a timer nor window focus may decide which place is
free. Both settle boot retries before play. A shortage can request a save, and a failed tick
ends the batch so the save captures that instant. These runs settle any save under way and
its returned places in `is_unsettled`, and save at exit when the run keeps saves.
In a run by the clock the minute timer and leaving the window also request saves.

| Candidate | Who moves it here | What happens next |
|---|---|---|
| made | Worker | Wait for every plan of this edit |
| ready | Worker | Switch at the scheduled tick, or later for a live edit. `brought` means the worker already migrated the state. |
| moved | Tick thread | State has migrated. The first tick is pending |
| switched or refused | Tick thread or worker | Report a switch outcome and clear the candidate, or on a preparing world free the place in `attend` |
| missed | Tick thread | Report the missed deadline and discard the generation |

In any run that follows edits, a question claims `seating` in `edit_waits`
(`Places.claim_seat`) before taking a place and keeps it through `seat` and
`call_worker`. An edit claims `editing` in the same word (`Places.claim_edit`) and
rechecks `coming`. If the start won, the worker waits until it finishes preparing so
the new world gets the edit too. If the edit won, the question stays open until the
edit settles.

On every wake reclaim for all worlds first (`collect_all`), before [admitting offers](../../spec/budget.md).
A later world can free a place for an earlier one. Each world has three generation
slots. Keep pool offsets in state. Migrate into a fresh arena so refusal needs no undo.

## The window

[Frames](frames.puck) is one module for all systems. It has the window from [Os](../os/os.puck)
and the card from [Cards](../gpu/cards.puck), and the declaration of a node
([Windows](../os/win/node.puck), [Linux](../os/linux/node.puck), [web](../os/web/node.puck)) says whose these are.

The [platform](../os/win/win.puck) thread owns the window. It keeps pumping
through the last presentation and swapchain worker shutdown. Close the GPU
before destroying the window. Treat external destruction or a lost X connection
as a close. On [display failure](../../spec/frame.md#5-the-frame-thread),
checkpoint and leave the diagnostic last for the host.

Read scenes only after `watch` succeeds. A late frame can find that the world
has already left. Advance `drawn` only when the GPU releases
all older scenes. A refused program can release them because the fallback owns
its storage. Disable `watch` on the last release to wake the worker even if no
further frame runs. The window follows the [first player](../../spec/input.md#where-a-player-is), so watch the
world that it leaves until no frame reads it. Scene numbers count for the whole node. See [frame slots](../../spec/layout.md#10-present-blocks-and-snapshot-tags).

## The console

`serve_console` does what the [desk](../../spec/console.md#5-the-endpoint) asks for, on the tick thread and between two
instants. It has little stack, so put a value together in the room of the desk. A question gets its row in
`put_joins` and `put_questions` like that of a port. The answer is read in `collect`. End every open operation before
the thread returns, or its channel waits for nothing.

A picture pins the snapshot slot of its tick until the frame thread has read it back.
That thread draws it between two frames. Finish the capture against the pinned world
even if the window has moved on. The worker needs the pin released before it can
return the place, so the console still runs while that return holds up an instant.

## Quit and resume

Settle [resumed saves](../../spec/input.md#4-lease-and-checkpoint) and initial
edits before the first tick. Check quit before each instant, even when catching up.
Wait for both platform and worker. Finish the [save protocol](../../spec/abi.md#5-the-hosttable-v1)
before the final checkpoint, even when a periodic save covers that tick.
