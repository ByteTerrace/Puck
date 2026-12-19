# stub

The one program the OS starts (`spec/executables.md`, `spec/release.md` §4 and §5), in the language, linked by
`puckc link` with this directory, `std`, one root module and one os module (`win` or `linux`). The laws are
`bootstrap/Laws/StubLaws.cs`.

| Module | What |
|---|---|
| `Stub` | the entry and its verbs: the launch from the install record, the update from the channel, the first install's acceptance, and verbs a person runs (`put`, `get`, `fetch`, `plan`, `image`, `map`, `manifest`, `certificate`) |
| `Host` | the HostTable v1 (`spec/abi.md` §5), each entry a Puck function: threads, park, retirement epochs, pools, `ready`, `quit` and `checkpoint` |
| `Map`, `Pkm`, `Plan`, `Pool` | the two-phase map (`spec/image.md` §5) into the image pool, the image and plan readers |
| `Gates` | the 64 gates' table (`spec/abi.md` §6); their bodies are in each os module |
| `Cas`, `Http` | the store and the channel client (`spec/channel.md`) |
| `Release` | the manifest and certificate readers (`spec/release.md` §1 and §2) |
| `Root` | the compiled-in root: `root.puck` for a release, `test-root/root.puck` for the laws |

## Quit

The stub owns one quit word (HostTable entry 28, in the os module's cell) and listens for it once per process, before an
update and a launch. On Linux SIGTERM, SIGINT and SIGHUP set it (`sigaction`, a System V handler that writes memory and
calls `futex`). On Windows the stub is a GUI program with no console, so a launcher or a law sets the manual-reset event
`Local\puck-quit-<pid>`, which a thread of the stub waits on (the window's `WM_ENDSESSION` does not set it yet); a console's Ctrl+C, close, logoff and
shutdown set it too where there is a console, and that handler holds the process until the node has returned. Setting the
word rings the bell the node gave, so the node ends at once, checkpointing its worlds, and the stub exits 0. A kill
(SIGKILL, `TerminateProcess`) checkpoints nothing. Laws `stub/quit-resume`, `stub/quit-installed` and
`stub/kill-restart`.

## Records under a reader

`Cas.write_record` is the one way a record (the install record, a staged stub, the selector's copy) is replaced. On Windows
the os module renames with POSIX semantics, so a reader that shares deletion is no obstacle, and `Cas` waits up to half a
second for one that does not, then refuses (`REL23`, `spec/release.md` §4). `ready` touches no file: it starts
the promoter, a thread of the stub's that makes the trial the active stub and tries again until the node ends, and `settle`
tries a last time. Laws `stub/record-held`, `stub/promote-held`, `stub/checkpoint-held`, `stub/selector-held`,
`stub/ready-no-files` (what `ready`, `wait` and `quiescent` can reach, by the stub's calls) and `stub/ready-time`. On the Surface
(i7-1255U, 2026-12-18) `ready` takes 23 to 29 us, the record held or free.

## Measurement (M3)

A long run's whole-process committed bytes stay inside the plan's declared pools plus the stub's fixed overhead (law
`stub/committed`; private commit on Windows, private resident bytes on Linux). On the 2060 (2026-12-19):

| Run | Committed |
|---|---|
| the stub's fixed overhead: a node that reserves nothing and waits | 756 to 768 KiB |
| a long run: a 4 MiB scratch pool committed whole, a worker calling quiescent, 2,000 maps, calls and unmaps of a world plan | peak 4,984 to 4,992 KiB |
| the plan's declared pools (code 2 MiB, scratch 4 MiB) | 6,144 KiB |

The long run's peak is the overhead, the scratch pool and 128 KiB (the worker's stack, the code pool's pages in use and
the pool's bookkeeping), inside the overhead and the declared pools. Its first and last quarters are within 12 KiB of each
other, and with 6,000 rounds they are equal: nothing grows.
