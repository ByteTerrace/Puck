# The system below a program

What a program needs of the system that it runs on, for all who write in Puck. [The page for authors](../../spec/system.md)
has a program and what each word promises. This one is for whoever changes these modules or brings a system.

[FileSystem](filesystem.puck), [Environment](environment.puck), [Console](console.puck), [Children](children.puck),
[Time](time.puck) and [Program](program.puck) hold all that is a rule: drafts, waiting, trying again, which folders are
flushed, who ends with whom. They call the five services below. Nobody else does but [the host](../host/README.md),
[the network](../net/README.md), and who needs `Threads`: no public module has them, since only
[the supervisor of agents](../../tools/agents/supervising.puck) does.

| Service | Has |
|---|---|
| `Disk` | files and folders |
| `Startup` | arguments, variables, folder, memory, chance, clocks |
| `Streams` | standard input and output |
| `Threads` | threads and their waits |
| `Processes` | other programs, their pipes and their numbers |

Each lies once in [`win`](win/disk.puck), [`linux`](linux/disk.puck), [`web`](web/disk.puck),
[`uefi`](uefi/disk.puck) and [`memory`](memory/disk.puck). A function there asks the system one thing and gives its answer, with the number of that
system. [Services](services.puck) has the list of the functions as one constant struct for each service. Each module fills
it in the line `const holds`, so `check` says on any machine what a system lacks or takes less of. Check the callers with
each of them as well:

    puckc check src/system/*.puck src/system/win
    puckc check src/system/*.puck src/system/linux
    puckc check src/system/*.puck src/system/web
    puckc check src/system/*.puck src/system/uefi src/host/uefi/firmware.puck src/host/uefi/memoryfiles.puck
    puckc check src/system/*.puck src/system/memory

`FileSystem` needs `Disk` and `Startup`, and neither a thread, a console nor a folder to stand in. A machine without a
system can begin with these two, and answers what it cannot do with a number for `not_supported`. Never take the nearest
thing that it can do instead.

## Other programs on Linux

Windows has jobs: a program and all below it are one thing, and end with the last handle of it. Linux has nothing like that
for every user, so [Processes](linux/processes.puck) puts a keeper between, a copy of this process that waits. `ps` shows
it as `puck-keeps`, or as `puck-waits` for `Children.run`, whose program may leave others behind. What runs in the copy
between `fork` and `execv`, and in the keeper for as long as it lives, may only call the system: another thread of this
process can have held any lock at that moment.

## Trials

An example cannot call a system (`X002`). So those of `FileSystem` run over the [disk of memory](memory/disk.puck), which
refuses each call of a write in turn and lets the power go, and a property holds it to a model
([trials](memory/filesystemtrials.puck)). No function of an example can keep an address between two calls either: a path of
that disk says where it lies.

[SystemTrials](../../tests/systemtrials/systemtrials.puck) holds the same promises against the system itself, with itself
as [the other program](../../tests/systemtrials/childpromises.puck), and
[page.mjs](../../tests/systemtrials/page.mjs) in a page. Run them on each disk that matters after a change here. On a disk
that one system lends another, as `/mnt/c` under WSL, not all holds: readers can find no file while a move goes on, and
rights are not kept. A private file is refused there.

## A new system

Fill the five modules in a folder of its own, with the names above, and give the folder to
[Systems](../puckc/systems.puck), by which `puckc link` finds it. Map its numbers in
[SystemErrors](../std/text/systemerrors.puck) if it has its own. For ARM64 Linux the calls go by the names of the C library.
What is left of x86-64 there are the versions of these names and the number of `futex`. The calls that `Processes` makes by
number have the same one on every processor.
