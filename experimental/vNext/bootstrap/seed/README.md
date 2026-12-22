# The seed

`front.code` holds the parts of the compiler that are written in Puck (`src/compiler`, with
what they use of `src/std`) as machine code: for the baseline target (Zen 2), with the
functions that `front.puck` exports entered by the conventions of Linux and of Windows. Behind it
stands `shader_math.puck` as PIR text, which shaders take their arithmetic from. `puckc`
is built with it, and reads every source by it. The form is in
[Front.cs](../Compiler/Front/Front.cs), beside `Mark`, which changes with it.

Run `puckc seed` after a change in `src/compiler` or in what the compiler does with it, and build
again. The file is replaced only after the new code has itself read the same sources and made
the same bytes. `compiler/same` fails when the file is not what the compiler makes.

If `puckc` does not start or reads wrongly after all, check out the last good `front.code` and
build. If a change of the C# needs a newer one than there is, build a commit where both fit and
write in steps: first what makes the new seed, then what needs it. The commits before this form
start from PIR text (`front.pir`), which needs no machine code from before.
