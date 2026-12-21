# The compiler in Puck, its first part

**This page ends** when the front of the compiler is Puck, or when we know why not.

The compiler is C#. In Puck it would start at once, need nothing installed, and be the hardest test that the language has had. It will not be done today. Its first part can be: text to tokens, tokens to the tree, the tree to formatted text.

**What to build**, in `src/compiler/`, reading `spec/lang.md` and the C# (`Lexer.cs`, `Syntax.cs`, `Parser.cs`, `Formatter.cs`):
1. `Words`: a module that turns a file into tokens in arrays of its caller, with the same kinds, spans and trivia.
2. `Grammar`: tokens to the flat tree (three arrays: tokens, nodes, children; `Syntax.cs` is that already), expressions by precedence, with a place for each error and no recursion that the language refuses: a stack of your own.
3. `Form`: the tree to text, as `puckc format` writes it.

**It is right when** it gives the same tokens, the same tree and the same text as the C# for every `.puck` file in the repository, broken ones too. The lead builds the C# side of that comparison and runs it; you give functions that take a view of bytes and fill views.

**What we want as much as the code:** what the language lacks for this kind of program, by count, dearest first, each with its smallest example: text, growing lists, trees, recursion, tables of words. Parts 1, 3 and 4 of this plan are being built at the same time; say where they would have helped.

**Measure:** the time to read all of `src` and `worlds`, beside the C#.
