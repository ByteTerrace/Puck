# The seed

`puckc.exe` and `puckc` are the compiler for Windows and Linux, as `puckc` made
them from [its sources](../../src/puckc/README.md). They need nothing but the system.
On a checkout they are the compiler that you call.

`puckc` is made of [these sources](../../src/compiler/README.md). Beside it lies `puckc-tools`, a finished program without
sources here: `puckc` hands it each command and each option that it does not have yet, and it links `puckc`. It goes as
soon as `puckc` does both itself. `lines` belongs to it: what it found out of the lines with `=>`.

After a change to `src/compiler`, `src/puckc`, `src/std` or `src/host`, `sh tools/counts/count.sh seed` in a clean
checkout makes `puckc` for both systems and puts it here. It is the same on every machine, byte for byte.

A new form of the language needs two seeds: one that takes it, and after that one
whose own sources use it. To recover, restore the seed of a known good revision.
