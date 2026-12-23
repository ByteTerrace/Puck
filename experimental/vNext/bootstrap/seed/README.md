# The seed

`front.code` contains baseline machine code for [Front](../../src/compiler/front.puck)
and its dependencies, with Linux and Windows entry conventions in one file.
Behind it stands [ShaderMath](../../src/compiler/shader_math.puck) as PIR text: what
shaders have no instruction for, found by the word of the step and the kinds.
Change [`Mark`](../Compiler/Front/Front.cs) with the format.

The checker in the seed checks the sources of the next one. `puckc seed` replaces
the seed only when the new code reads and checks the same sources and reproduces
itself byte for byte.

If the seed is already right, `puckc seed` also has the compiler's own code for
the upper target make it, in another process and without the build cache. That runs
only on a processor with that target. The bytes must be the same. If they are not,
it names the first function that differs and leaves both seeds in `out/seed`. It
says which functions have other code there. Making a seed need not run all of them.
That process first runs [each instruction on 64 bytes](../Compiler/Products/Halves.cs)
beside its form on 32, on both halves.

To recover, restore a matching compiler and seed from a known good revision.
If C# needs a new entry, first build the revision that can produce it,
then build the one that calls it.
