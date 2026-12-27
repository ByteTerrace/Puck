# The seed

`puckc.exe` and `puckc` are the compiler for Windows and Linux, as `puckc` made
them from [its sources](../../src/puckc/README.md). They need nothing but the system.
On a checkout they are the compiler that you call.

`puckc` is the new compiler. Beside it `puckc-tools` is the old checker with every command: `puckc` hands it, with
the same words, each command and each option that it does not have yet. The old checker makes both.

`lines` says which lines with `=>` of those sources hold and what their sides cost, and what the calls in the
compiler, the library, the node, the host and the worlds of the checkout cost beside a copy of what they call, as
that compiler found out. A
[command](../../src/puckc/README.md) takes them from here and does not prove them again. It is as good as the
compiler beside it and goes with it: without the file all of it is worked out anew.

After a change to `src/compiler`, `src/puckc`, `src/std` or `src/host`, `puckc seed`
makes the compiler of those sources, has it make itself, and puts its programs
and `lines` here once the bytes repeat. The programs for both systems come from either one.
Each step lies in `out/seed`, so that a mistake can be looked at there.

The program here can be the one that runs `puckc seed`. Windows lets nobody write over
a program that runs, so there the old one moves to `out/seed/old-<number>.exe` and the new
one takes its place. Any `puckc` that runs from the old one goes on with it, and the next `puckc seed`
takes it away. One that starts itself again, as `check --each` does, finds the new one:
that run fails and says so.

A seed with no `puckc-tools` has one program, the old checker, and its `seed` makes no second one. Link
[src/puckc](../../src/puckc/README.md) with it and run `seed` of the program that this gives.

A new form of the language needs two seeds: one that takes it, and after that one
whose own sources use it. To recover, restore the seed of a known good revision.
