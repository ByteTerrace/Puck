# The seed

`puckc.exe` and `puckc` are the compiler for Windows and Linux, as `puckc` made
them from [its sources](../../src/puckc/README.md). They need nothing but the system.
On a checkout they are the compiler that you call.

`puckc` is made of [these sources](../../src/compiler/README.md).

After a change to `src/compiler`, `src/puckc`, `src/std` or `src/host`, `puckc seed` in a clean
checkout makes `puckc` for both systems and puts it here. It is the same on every machine, byte for byte: the
compiler has to make itself again, on one core and with other tables, before anything here changes.

A new form of the language needs two seeds: one that takes it, and after that one
whose own sources use it. To recover, restore the seed of a known good revision.
