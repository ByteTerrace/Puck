# Golden vectors

Every format and rule in `spec/` has vectors here, positive and refusal, and every vector is checked by a law in
`bootstrap/Laws` (`dotnet run --project experimental/vNext/bootstrap/Laws`). P1, P2 and P3 check their own
implementations against these same files.

## Two kinds

**Byte vectors** (`<format>/<case>.hex` or `<case>.txt`, beside `<case>.expect`) hold one instance of a format:

- `.hex`: the exact bytes as pairs of hex digits separated by any whitespace; `#` starts a comment that runs to the end
  of the line. Comments annotate fields; they are not bytes.
- `.txt`: the exact bytes of a text format (a manifest, PIR text), LF line endings, nothing added.
- `.expect`: lines of `key: value`. Every file has `meaning:` (what the case shows) and `expect:` (`accept`, or
  `refuse <CODE>`). An accepted case may add derived values its law checks (`sha256:` of the exact bytes, decoded
  fields, a state hash); a refused case may add `at:` (the field the reader stops at).

Positive byte vectors are written by the writers in `bootstrap/Formats` from the models in
`bootstrap/Laws/Vectors.cs` (`dotnet run --project experimental/vNext/bootstrap/Laws -- --write-vectors`); their laws
check that the committed bytes equal the writer's, that the reader accepts them, and that reading then writing gives
the same bytes. Refusal vectors are made by hand from a positive one, one defect each, and their laws check that the
reader refuses with the stated code.

**Table vectors** (`<rule>/<case>.txt`) hold many cases of one rule, one per line: `op operands = result` or
`op operands = refuse CODE`, with `#` comments. The law for the file runs every line. The grammar of each table is given
at the top of the file.

## Index

| Directory | Spec | Law prefix |
|---|---|---|
| `fixed/` | `arithmetic.md` | `fixed/` |
