# stub

The stub, launched by the [selector](../selector/selector.puck) (the two OS-started programs; `spec/executables.md`, `spec/release.md` §4 and §5), in the language, linked by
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

## Input limits

The store path is 1 to 512 bytes. An address fits 21 bytes, a channel 32, a hash 64 hex digits and a family 64 bytes.
The selector checks its own file and the stub against 256 MiB. The client takes at most 8 KiB of headers, 1 MiB
per manifest or certificate and 4 GiB per object, with a smaller declared size taking precedence. The release reader
bounds its line table before writing each entry. Production programs take no updater settings from the environment.
The laws' OS module alone reads `PUCK_FAULT`.

`Plan.check` validates the code table, slots and block extents before mapping. Each entry has at most 16 images
and 65,536 slots. `Pkm.check` checks the import, export, code, constant and unwind extents against the file.
`Map.map` requires matching slot counts and checks targets before binding. See `stub/plan-bounds`,
`stub/map-arena`, `stub/map-refusals`, `stub/argument-bounds` and `stub/no-update-pages`.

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
the current release; `Cas.replace_install` writes none larger, and both say which bound was passed (`stub/record-bounds`).
`stub/quit-many-worlds` crosses the first 4 KiB with a checkpoint and relaunches, and `stub/promote-full` promotes a trial with the fullest record.

On a duplicate write the store verifies the existing bytes. If they no longer match the name it replaces them atomically
with the verified temporary file. Law `stub/quit-refusals` checks the genesis launch after each refusal and the relaunch
after writing a fresh checkpoint over a corrupt snapshot.

## Records under a reader

The selector and stub use `Cas.replace_install` for every install record write, including the first.
`Cas.write_named` publishes the record and programs by the same rename. A failed lock acquisition refuses a write.
The player can still run an existing release from a read-only store. The order and recovery cases are in
[release §4](../../spec/release.md#4-the-install-record-and-the-selector) and `bootstrap/Laws/StubRecoveryLaws.cs`. On Windows
the os module renames with POSIX semantics, so a reader that shares deletion is no obstacle, and `Cas` waits up to half a
second for one that does not, then refuses (`REL23`, `spec/release.md` §4). `ready` touches no file: it starts
the promoter, a thread of the stub's that makes the trial the active stub and tries again until the node ends, and `settle`
tries a last time. Laws `stub/record-held`, `stub/promote-held`, `stub/checkpoint-held`, `stub/selector-held`,
`stub/ready-no-files` (what `ready`, `wait` and `quiescent` can reach, by the stub's calls) and `stub/ready-time`. On the Surface
(i7-1255U, 2026-12-18) `ready` takes 22 to 42 us, the record held or free.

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
