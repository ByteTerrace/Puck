# stub

The one program the OS starts (`spec/executables.md`, `spec/release.md` §4 and §5), in the language, linked by
`puckc link` with this directory, `std`, one root module and one os module (`win` or `linux`). The laws are
`bootstrap/Laws/StubLaws.cs`.

| Module | What |
|---|---|
| `Stub` | the entry and its verbs: the launch from the install record, the update from the channel, the first install's acceptance, and verbs a person runs (`put`, `get`, `fetch`, `range`, `head`, `plan`, `image`, `map`, `manifest`, `certificate`) |
| `Host` | the HostTable v1 (`spec/abi.md` §5), each entry a Puck function: threads, park, retirement epochs, pools, `ready`, `quit` and `checkpoint`. Entries 23 to 25 (`stage_stub`, `spawn`, `install`) are still stand-ins that return failure |
| `Map`, `Pkm`, `Plan`, `Pool` | the two-phase map (`spec/image.md` §5) into the image pool, the image and plan readers |
| `Gates` | the 64 gates' table (`spec/abi.md` §6); their bodies are in each os module |
| `Cas`, `Http` | the store and the channel client (`spec/channel.md`) |
| `Release` | the manifest and certificate readers (`spec/release.md` §1 and §2) |
| `Root` | the compiled-in root: for a release `root.puck`, the owner's public key as `puck-channel root` prints it, which the owner generates and the repository does not hold; for the laws `test-root/root.puck` |

## Quit

The stub owns one quit word (HostTable entry 28, in the os module's cell) and listens for it once per process, before an
update and a launch. On Linux SIGTERM, SIGINT and SIGHUP set it (`sigaction`, a System V handler that writes memory and
calls `futex`). On Windows the stub is a GUI program with no console, so a launcher or a law sets the manual-reset event
`Local\puck-quit-<pid>`, which a thread of the stub waits on (the window's `WM_ENDSESSION` does not set it yet); a console's Ctrl+C, close, logoff and
shutdown set it too where there is a console, and that handler holds the process until the node has returned. Setting the
word rings the bell the node gave, so the node finishes the tick in hand, checkpoints its worlds and exits 0.
`stub/quit-switch` replays across the cut and quits again with nothing due. `stub/quit-trial-win` checks that only a
trial that reached `ready` stays active.

A kill (SIGKILL, `TerminateProcess`) starts no checkpoint. If it interrupts a quit, the last atomic replacement of
`install` decides which checkpoint the next launch sees. Laws `stub/quit-resume`, `stub/quit-installed`,
`stub/kill-restart` and `stub/kill-write-win` cover these launches.

The selector and stub read the same install record through `Cas.read_install`. Its bound covers
the header and all 120 retained identities, each with a 64-byte family and a checkpoint, including families absent from
the current release. Law `stub/quit-many-worlds` crosses the first 4 KiB with a checkpoint and relaunches.

On Windows a replacement of `install` (or of a corrupt object) that the OS refuses because another process has the file
open, even shared for delete, is tried again every 5 ms for up to 200 ms: an indexer's or antivirus scan's read, or a
law's poll, would otherwise cost a healthy trial its promotion. Law `stub/install-held-win` holds `install` open across
the trial's `ready`.

On a duplicate write the store verifies the existing bytes. If they no longer match the name it replaces them atomically
with the verified temporary file. Law `stub/quit-refusals` checks the genesis launch after each refusal and the relaunch
after writing a fresh checkpoint over a corrupt snapshot.

## Measurement (M3)

A long run's whole-process committed bytes stay inside the plan's declared pools plus the stub's fixed overhead (law
`stub/committed`; private commit on Windows, private resident bytes on Linux). On the 2060 (2026-12-18):

| Run | Committed |
|---|---|
| the stub's fixed overhead: a node that reserves nothing and waits | 756 to 768 KiB |
| a long run: a 4 MiB scratch pool committed whole, a worker calling quiescent, 2,000 maps, calls and unmaps of a world plan | peak 4,984 to 4,992 KiB |
| the plan's declared pools (code 2 MiB, scratch 4 MiB) | 6,144 KiB |

The long run's peak is the overhead, the scratch pool and 128 KiB (the worker's stack, the code pool's pages in use and
the pool's bookkeeping), inside the overhead and the declared pools. Its first and last quarters are within 12 KiB of each
other, and with 6,000 rounds they are equal: nothing grows.
