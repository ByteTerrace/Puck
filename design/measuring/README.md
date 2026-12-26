# Measuring puckc

Scripts that time and count what `puckc` does and what it makes. Nothing in a build
or a test runs them. Call them from the checkout. They need `bash`, `node`, PowerShell
or .NET, as their endings say, and write into `out/measuring` alone.

| Script | Question |
|---|---|
| [memory](memory/README.md) | From what size on would a copy past the caches or a prefetch pay, and does anything here have so much? |
| [waiting](waiting/README.md) | What does a thread lose while another one waits on the same core? |

The compiler of another commit is `git show <commit>:bootstrap/seed/puckc.exe > old.exe`.

## What misleads

- **Where the code lies.** Two compilers can differ by 2 % in a check only because the loop of the
  [interpreter](../../src/compiler/interpreter.puck) begins at another place of its cache line. Before calling one
  slower for less than that, link both with that function at the same place.
- **Which processor.** Lines set by times of one that is no [target](../../spec/abi.md#1-the-puck-abi) need a
  second look on a target. On Intel processors before Ice Lake, `popcnt` waits for the old value of the register that
  it writes, which Zen does not.
- **Other work.** Run the timings alone on the machine, and take the least of several turns.
