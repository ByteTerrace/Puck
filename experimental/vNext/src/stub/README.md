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

## Processor check

The selector and stub call `Cpu.lacks` before reading arguments. On failure they report the missing feature to standard
output and exit 1. If the write fails, a Windows GUI launch shows a message box and Linux tries standard error.
Laws `std/processor-probe`, `x86/processor-baseline` and `stub/processor-refusal` exercise the checks and the report.

## Disk check

Before sweeping temporary files or publishing anything, the selector and stub try the store's own locks and, on Linux,
directory sync. A launch holding `open` exclusively checks that a second handle can take neither kind of lock.
An unsupported operation stops the launch with a message about moving the game folder. See
[release §4](../../spec/release.md#the-disk).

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

The selector and stub read the same install record through `Cas.read_install`, which checks the record's last line, the SHA-256 of
all before it, and gives the lines without it; `write_install` adds it. A record that does not match is refused (`REL17`), starts nothing and is left as it lies
(`stub/record-every-byte`). Its bound covers
the header and all 120 retained identities, each with a 64-byte family and a checkpoint, including families absent from
the current release; `Cas.replace_install` writes none larger, and both say which bound was passed (`stub/record-bounds`).
`stub/quit-many-worlds` crosses the first 4 KiB with a checkpoint and relaunches, and `stub/promote-full` promotes a trial with the fullest record.

On a duplicate write the store verifies the existing bytes. Linux syncs the directories even on a match, since the
previous writer may have died just after the rename. Windows requests write-through on the rename and flushes
the renamed file. The store replaces damaged bytes atomically with the verified temporary file.

Automatic saves need the world's lock. If the world started without it, the stub retries before each save.
During play the stub remembers only checkpoints it created. Once a synced install record drops the older checkpoint
for a second successor, the stub removes that checkpoint and then its own snapshot. A held file waits for the next
save. A failed write may leave an unused object because it could also have repaired a previous save (`node/save-life`).

## Records under a reader

The selector and stub use `Cas.replace_install` for every install record write, including the first.
`Cas.write_named` publishes the record and programs by the same rename. A failed lock acquisition refuses a write.
The player can still run an existing release from a read-only store. See
[release §4](../../spec/release.md#4-the-install-record-and-the-selector) and `stub/copies-record`. On Windows
the os module requests POSIX semantics so a reader sharing deletion can finish on the old file. Where they are
unavailable it uses `MoveFileExW`. `Cas` waits up to half a second for a blocking reader, then refuses (`REL23`).
The selector passes the chosen digest with `--selected`. A `--trial` launch requires that digest to match
the marked trial before it records the start or runs the paired release. The `tried` line alone can also
describe a rolled-back release.

`ready` touches no file. It starts
the promoter, a thread of the stub's that makes the trial the active stub and tries again until the node ends, and `settle`
tries a last time. On the Surface
(i7-1255U, 2026-12-18) `ready` takes 22 to 42 us, the record held or free.

## What it reads, and what bounds it

Every length the stub and the selector take from outside, and the memory it goes to. Neither reads the environment. A law in brackets fails without
the bound; a row without one rests on the code named.

| From | What | Into | Bound |
|---|---|---|---|
| the command line | each argument | 1,024 bytes | `Os.argument` refuses more than 1,023 bytes plus a zero. Windows also refuses unpaired surrogates and uses the Microsoft C quoting rules |
| | the store's root | the first 512 of each path's 1,024 | `Cas.root_fits`, before anything else (`stub/store-path-bounds`) |
| | a hash | 32 bytes | `name`: 64 digits, no more and no fewer |
| | a played family, its switches, the plays | 64 bytes, 16, 16 | `entry` takes each family once and reads the entire schedule, up to 16 switches for each of 16 plays |
| | a server | a request's `Host`, 4,096 bytes with the rest | `Cas.endpoint` takes `a.b.c.d:port`, 21 bytes at most, without leading zeros, on the command line and in the record |
| | a channel | the request path | `Cas.channel_ok` checks 1 to 32 of a-z, 0-9 and - on install and on every read |
| the selector | the stub's arguments | 2,048 bytes | a root of 512, then arguments of 1,023: each place lies past the last (`stub/selector-long-server`) |
| the install record | the file | 65,536 bytes | `Cas.read_install`: the record's bounds, `spec/release.md` §4 (`stub/record-bounds`) |
| | its names, sequence, channel, server | 80, 20 digits, 32, 64 | each copy's own count; a name is read as hex before it is used |
| | its worlds | 128 bytes each, 120 | `launch_installed` refuses a family over 64 bytes, and reads no line past the record's end |
| | a new record | 65,536 bytes | each loop stops a longest line, 271 bytes with its newline, short of the end; `Cas.replace_install` refuses one past the record's bounds |
| the network | a response's head | 16,384 bytes | `Http.more` asks for what is left; a head over 8,192 is `CHN07` |
| | an ETag | 64 bytes of 128 | `Http.head` takes 2 to 66 with its quotes |
| | a body | a file, or the caller's buffer | to a file, its `Content-Length`; to a buffer, code 12 when that is larger |
| | a manifest, a certificate | 65,536 and 4,096 lines of 16 bytes, 8 fields, 512 bytes of results | `Release.split` and `fields` refuse more; keys and signatures have their length checked before `unhex` |
| | a manifest's worlds | a launch's 48, the record's 120 | `Release.manifest` refuses a 49th and a family over 64 bytes; `worlds_fit` a family the record has no place for (`stub/record-worlds-full`) |
| the store | an object | pages of its size | `Cas.open_object`: at most 4 GiB, its hash its name |
| | a plan | the object's bytes | `Plan.check` walks the code, the blocks, the targets and the pools, each inside the plan, and each block inside the arena |
| | a plan's arena and entry block | the arena's pages | `Plan.check` refuses a block outside it, and a swapped plan's arena is no larger than the first's (`stub/arena-bounds`) |
| | an image | its extent in the code pool | `Pkm.check` before any field is used; `Map` gives each a slot count that matches its plan's |
| | a recording, a checkpoint | the object's bytes | `commands_only` asks before each field; a checkpoint is 175 bytes |
| the OS | its own path | 1,024 bytes | Windows: a longer one is refused. Linux: `readlink` cuts it at 1,023, and `root_fits` refuses what is left |
| | a Windows file path | 1,024 UTF-16 units | `path_units` rejects invalid or oversized text and converts separators for extended paths |
| the node | a log line | 4,096 bytes | `Host.log` copies a shorter one and writes a longer one where it lies |

Cut or unasked, and no memory is at risk:

- A `bound` ends a loop without a word. The ones that a long input reaches: `commands_only` passes ticks past 1,048,576 unread, and the node reads them all again.
- Most `Os.reserve` results are used without asking for null, so a machine with no memory left ends the stub by a fault at address 0.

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
