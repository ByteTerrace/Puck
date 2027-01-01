# The stack rule on the Steam Machine

`vnext-0.0.1` at 42b5047f5e, merged as 2ffdf7faf5, with [commands](run4/commands.txt), [generations](run4/timings.txt)
and [ends](run4/checks.txt). Generation 2 of `seed --make` is generation 3 byte for byte, for Linux and for Windows.

[The plans](run4/plans.txt) has the plan digest and the seven stack figures of 34 worlds: those of the 22 folders of
`worlds` and Doom. `compose` with `--platform linux`, `windows` and `web` gave the same for each.

`check --passes` held for [21 other programs, 22 worlds and the port](run4/passes.txt), and failed for Doom alone.
The build of a page in itself ended after 102.6 s with "out of memory building the program", at 3,653 MiB.
