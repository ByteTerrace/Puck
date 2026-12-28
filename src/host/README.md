# Host

Link the host with [std](../std/README.md), one OS module and one
[release root](../../spec/release.md#0-signatures-and-names). [HostProgram](hostprogram.puck) is the program.
[Host](host.puck) is the table that it gives the node, whose code calls it `host` too.

The [launcher](../launcher/launcher.puck) starts the host, which loads the [node](../node/README.md).
Launcher and host share the [install record](../../spec/release.md#4-the-install-record-and-the-launcher).
Match `--selected` to a marked trial before recording its start. `tried`
can survive rollback. Keep file I/O off the thread calling `ready`.

Threads get [names](win/os.puck) as they start, by which a debugger and
[`puckc profile`](../puckc/README.md#where-the-time-goes) tell them apart. The sampler of that lies beside each OS module
and is only in `puckc`.

By [Letters](letters.puck) one thread tells another something, for `puckc` and for the agents of
[tools](../../tools/agents/README.md). It lies here, on the OS module, since `puckc` and `puckc seed` take no
[`src/system`](../system/README.md).

All that a game keeps on a disk lies in one folder, the store. Its modules are in `store`, each on those before it:
[errors](store/fileerrors.puck), [access](store/fileaccess.puck) to files that others hold too,
[paths](store/storepaths.puck), [locks](store/storelocks.puck), files that [outlast a power cut](store/durablefiles.puck),
and what is [named by its digest](store/contentstore.puck). [Trials](../../tests/losstrials/losstrials.puck) see that a
store, a channel and a key outlast files that cannot be read. The compiler, the channel and the launcher link that folder
too.

[`src/system`](../system/README.md) has files, arguments and output for every other program. What is here of these goes over
to it.

A page of the web is one of the systems ([os.puck](web/os.puck)), with files that [page.js](web/page.js) has in memory
for those of a disk ([Web](../../spec/web.md)). Its host takes a [map](web/host/map.puck) of its own for the one
here, since code there is placed in a table and not in memory.

[Children](../system/children.puck) of that layer starts other programs. Only the launcher and the compiler still do so by
the OS modules here.

## The console

[Endpoint](endpoint.puck) opens the [console](../../spec/console.md#5-the-endpoint) if somebody asks, and only then has
threads, a port and memory for it. The log goes to standard error from then on, since the lines on standard output are
the answers of a channel. It proves the secret before it asks the channel for its proof. Remove the notice before the last save.

## Quit

Install [quit handlers](../../spec/abi.md#5-the-hosttable-v1) before update or launch.
On Linux the signal handler writes memory and wakes via `futex`.
On Windows a hidden window can wait up to ten seconds for shutdown.
The node window cannot wait because its thread must finish shutdown.

A forced kill starts no checkpoint. A failed or cancelled [save](saves.puck)
may have repaired an older one. Remove the pair only if the process owns it
and the index proves the checkpoint absent.

## Limits across interfaces

- Allow 1,023 bytes plus a zero per argument. The launcher has 2,048 bytes
  for the host command. Windows uses Microsoft C quoting.
- Reserve half of each 1,024-byte path for names below the store. Reject
  truncated Linux paths and invalid Windows paths before conversion.
  Windows extended paths have 1,024 UTF-16 units.
- A [server](../../spec/channel.md) is dotted IPv4 and port, at most 21 bytes
  without leading zeros.
- Serialize log writes through the newline even across buffer boundaries.
