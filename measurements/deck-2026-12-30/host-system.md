# src/host and src/system

By reading the declarations of Linux, not each body.

- src/system has five services, each for win, linux, web and memory: Disk, Startup, Streams, Threads, Processes. Above them FileSystem, Environment, Console, Children, Time, Program hold the rules (drafts, waiting, trying again).
- src/host holds Os (one module a system, 147 functions on Linux with the private ones), the samplers, Letters, the store, and the host program itself. puckc and the compiler name about 90 things of Os.
- puckc also takes Letters and the samplers, both on Os. Beside puckc and the compiler, Os is imported by src/channel, gpu/vulkan, launcher, net, node, the host itself, and some tests and tools.

## The same in both

- Files: open_read, open_append, open_like, read, write, sync, sync_dir, replace, remove, create_dir, remove_dir, each_file/_directory/_link, is_link, file_size, lock_file = Disk.
- argument, variable, working_directory, own_path, open_memory, random, sleep_ms, now_ns, unix_seconds = Startup.
- out, warn, input = Streams. thread, wait_u32, wake = Threads. run_program, _into, _told, end_process, process_id = Processes and Children.

## What src/system lacks and puckc needs

- What a program cost (run_program_costed); the time stamp of a file and setting it (version, marked, mark: the cache); all variables by a front (variable_named); changing the folder (work_in); output only for a terminal (show); asking a program to end (ask_end) and the bond to an owner.
- Quit (listen_quit, times_asked, hear_on): there is a stops.puck for win and linux, which I have not read.

## What would stay in src/host

Sockets; ranks, pins, names and counters of threads and processor; pages that hold code, guards, faults, symbol; gates; the store; the host.

## Where it is not one for one

- A path of Os is an address with a NUL behind it and at most 1024 bytes; one of Disk is bytes of any length. Os says why by last_error, src/system by Failure. That is nearly every line of Shell that touches a file.
- Processes ends all below a program with it, by a keeper process on Linux. puckc's workers would get that too: its cost for the many short starts of a landing has to be measured first.
- host/README says that `puckc` and `puckc seed` take no src/system. The list of sources that seed takes has to gain it, and the 4070 rebuilds the seed.

## What it brings

The file code of puckc could be tried over the disk of memory, which refuses each call in turn. Today an example cannot reach it (X002).

## An order

First the lacking functions in src/system with trials, then the files of Shell, then starting programs, together with the piece "one function that starts a puckc" (starting-programs.md), then streams and threads.
