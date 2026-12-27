# The system below a program

What a program needs of the system that it runs on, for all who write in Puck. [The page for authors](../../spec/system.md)
has a program and what each word promises. This one is for whoever changes these modules or brings a system.

[FileSystem](filesystem.puck), [Environment](environment.puck), [Console](console.puck) and [Program](program.puck) hold all
that is a rule: drafts, waiting, trying again, which folders are flushed. They call the four services below, and no one
else does but [the host](../host/README.md) and [the network](../net/README.md).

| Service | Has |
|---|---|
| `Disk` | files and folders |
| `Startup` | arguments, variables, folder, memory, chance, clocks |
| `Streams` | standard input and output |
| `Threads` | threads and their waits |

Each lies once in [`win`](win/disk.puck), [`linux`](linux/disk.puck), [`web`](web/disk.puck) and
[`memory`](memory/disk.puck). A function there asks the system one thing and gives its answer, with the number of that
system. [Services](services.puck) has the list of the functions as one constant struct for each service. Each module fills
it in the line `const holds`, so `check` says on any machine what a system lacks or takes less of. Check the callers with
each of them as well:

    puckc check src/system/*.puck src/system/win
    puckc check src/system/*.puck src/system/linux
    puckc check src/system/*.puck src/system/web
    puckc check src/system/*.puck src/system/memory

`FileSystem` needs `Disk` and `Startup`, and neither a thread, a console nor a folder to stand in. A machine without a
system can begin with these two, and answers what it cannot do with a number for `not_supported`. Never take the nearest
thing that it can do instead.

## Trials

An example cannot call a system (`X002`). So those of `FileSystem` run over the [disk of memory](memory/disk.puck), which
refuses each call of a write in turn and lets the power go, and a property holds it to a model
([trials](memory/filesystemtrials.puck)). No function of an example can keep an address between two calls either: a path of
that disk says where it lies.

[SystemTrials](../../tests/systemtrials/systemtrials.puck) holds the same promises against the system itself, and
[page.mjs](../../tests/systemtrials/page.mjs) in a page. Run them on each disk that matters after a change here. On a disk
that one system lends another, as `/mnt/c` under WSL, not all holds: readers can find no file while a move goes on, and
rights are not kept. A private file is refused there.

## A new system

Fill the four modules in a folder of its own, with the names above, and give the folder to
[Systems](../puckc/systems.puck), by which `puckc link` finds it. Map its numbers in
[SystemErrors](../std/text/systemerrors.puck) if it has its own. For ARM64 Linux the calls go by the names of the C library.
What is left of x86-64 there are the versions of these names and the number of `futex`.
