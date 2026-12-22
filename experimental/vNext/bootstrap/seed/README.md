# The seed

`front.code` contains baseline machine code for [Front](../../src/compiler/front.puck)
and its dependencies, with Linux and Windows entry conventions in one file.
Behind it stands [ShaderMath](../../src/compiler/shader_math.puck) as PIR text: what
shaders have no instruction for, found by the word of the step and the kinds.
Change [`Mark`](../Compiler/Front/Front.cs) with the format.

After changing these sources or their code generation, run `puckc seed`,
rebuild and run `compiler/same`. The compiler replaces the seed only when
the new code reads the same sources and reproduces itself byte for byte.

To recover, restore a matching compiler and seed from a known good revision.
If C# needs a new entry, first build the revision that can produce it,
then build the one that calls it.
