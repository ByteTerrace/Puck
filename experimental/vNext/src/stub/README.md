# Stub

Link with `puckc link`, the top-level files here, [std](../std/README.md),
one OS module (`win` or `linux`) and one [release root](../../spec/release.md).
Use `test-root/root.puck` only in laws.

[Selector](../selector/selector.puck) and stub share [record handling](records.puck).
Follow [release §4](../../spec/release.md#4-the-install-record-and-the-selector)
for locks, saves and trials. A read-only store can run an installed release.
Match `--selected` against the marked trial before recording its start.
`tried` alone may describe a rollback. Keep file I/O off the `ready` caller.

[Terminal](terminal.puck) pairs the last refusal with its explanation for
[the player and the log](../../spec/release.md#what-the-player-is-told-and-the-log).

## Quit

Install the [quit handlers](../../spec/abi.md) before updating or launching.
The Linux handler only writes memory and calls `futex`. On Windows keep a
hidden window for session end and `taskkill`. Session and console handlers
wait up to ten seconds for the node to return.

## Faults

The OS modules hear the [exceptions of the processor](../../spec/abi.md#9-a-fault-in-the-code-of-a-world). In a protected call of
[Faults](faults.puck) a fault ends only that call. `Host.attempt` runs the code of a world's tick in one, and [Team](team.puck) runs each range of a
loop in another. A thread can also end the range of another one, if an earlier iteration has left the loop. A loop at its iteration limit in any other code writes `fault: Module.function loop 1 reached its iteration limit` to standard error,
and the process ends (`SIGILL` on Linux, an illegal instruction on Windows).

## Kills

A kill (SIGKILL, `TerminateProcess`) starts no checkpoint. If it interrupts a quit, the newest whole copy of a world's
entry in the index decides which checkpoint the next launch sees.

## Limits across interfaces

- Arguments take at most 1,023 bytes plus a zero. Windows uses Microsoft C quoting
  and rejects unpaired surrogates. The selector has 2,048 bytes for the stub command.
- Leave half of each 1,024-byte path for store-relative names. Reject truncated
  Linux executable paths and invalid Windows paths before converting separators
  for extended paths (1,024 UTF-16 units).
- A server is a dotted IPv4 address and port, at most 21 bytes without leading
  zeros. Use [channel bounds](../../spec/channel.md) for requests and responses.
- A swapped node arena must fit the original reservation. See [mapping](../../spec/image.md).
- Serialize log writes through the newline, including lines longer than the 4,096-byte
  buffer. A failed automatic save can leave an unused object. It may also have
  repaired an older save, so leave it in place.

Test interrupted writes with `stub/copies-record`, `stub/record-every-byte` and `node/save-life`.
