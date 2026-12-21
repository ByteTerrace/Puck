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

On Linux and Windows it also hears a loop that has more to do than its bound allows, in its own code and in the node's: it writes
`fault: a loop has more to do than its bound allows: ...` to standard error, and the process ends (SIGILL on Linux; illegal instruction on Windows).
Code that runs in a call of [Faults](faults.puck) does not end the process: the call returns `none` and the caller decides.
Another thread can end such a call too, if it runs steps behind the one that ended its loop.
[Team](team.puck) runs the ranges of a loop so ([ABI §8](../../spec/abi.md#8-a-loop-on-several-cores)).

A kill (SIGKILL, `TerminateProcess`) starts no checkpoint. If it interrupts a quit, the newest whole copy of the
install record decides which checkpoint the next launch sees.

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
