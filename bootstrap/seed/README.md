# The seed

`puckc.exe` and `puckc` are the compiler for Windows and Linux, as `puckc` made
them from [its sources](../../src/puckc/README.md). They need nothing but the system.
On a checkout they are the compiler that you call.

After a change to `src/compiler`, `src/puckc`, `src/std` or `src/stub`, `puckc seed`
makes the compiler of those sources, has it make itself, and puts both programs
here once the bytes repeat. The programs for both systems come from either one.
Each step lies in `out/seed`, so that a mistake can be looked at there.

A new form of the language needs two seeds: one that takes it, and after that one
whose own sources use it. To recover, restore the seed of a known good revision.
