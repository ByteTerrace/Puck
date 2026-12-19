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

| Directory | Kind | Spec | Laws |
|---|---|---|---|
| `fixed/` | table | `arithmetic.md` | `fixed/<file>`, `fixed/rational-agrees`, `fixed/shortest-round-trips` |
| `abi/` | table | `abi.md` | `abi/locate`, `abi/signatures`, `abi/host` |
| `boot/` | bytes | `abi.md` §1 | `boot/<case>` |
| `layout/` | bytes | `layout.md` §4 | `layout/<case>` |
| `restore/` | bytes | `layout.md` §8 | `restore/<case>` |
| `present/` | bytes | `layout.md` §10 | `present/<case>` |
| `state/` | bytes | `layout.md` §9, `plan.md` §3 | `state/<case>` |
| `image/` | bytes | `image.md` | `image/<case>`, and `image/run-*`, which map the fixture images and call them |
| `plan/` | bytes | `plan.md` | `plan/<case>`, `plan/edits`, `plan/migrate-runs`, `plan/shrink-refuses` |
| `source/` | table | `plan.md` §1 | `source/keys` |
| `frame/` | bytes | `frame.md` §4 | `frame/<case>` |
| `scanout/` | recorded table | `frame.md` §6 | `gpu/scanout-trust`: one device's present timing reports, with the first each swapchain's check must refuse |
| `budget` | (laws) | `budget.md` §3 | `budget/need` |
| `input/` | bytes | `input.md` §2, §5 | `input/<case>` |
| `recording/` | bytes | `input.md` §2 | `recording/<case>` |
| `chain/` | bytes and generated table | `input.md` §3 | `chain/first`, `chain/refuse-gap`, `chain/slice-trace` (600 ticks across a switch), `chain/plan-in-chain` |
| `lease/`, `checkpoint/`, `prepare/` | bytes | `input.md` §4, §6 | `<dir>/<case>` |
| `report/` | text | `input.md` §6 | `report/<case>` |
| `release/` | text | `release.md`, `channel.md` §5 | `release/<case>`, `release/accept`, `release/selector` |
| `channel/` | bytes (CRLF) | `channel.md` | `channel/<case>` |
| `ecdsa-p384-sha384/` | table | `release.md` §0 | `p384/<case>` checks each mutation against its positive fixture and refusal code |

The signed vectors use the public test keys in `release.md` and `input.md`. The root signs the certificate and
genesis lease. The publishing key signs manifests and build associations. The test node signs the prepare and both
reports. HTTP examples embed those same records. For randomized signatures the generator compares signing inputs and
verifies the saved signature before reusing it, preserving the record's hash and all references to it.
The refusal table names a fixture, field, replacement and code per law. `n` is the P-384 subgroup order,
`max` is 48 bytes of FF, and `short` and `long` change length by one byte. The `signed-by` rows sign the same
input with a different test key. The `byte` rows change one byte of the signed input, keeping the signature.
The `release/signatures` and `input/signed-files` laws verify the original files.
Run `node design/probes-p3/verify.mjs` from vNext to check these records independently with Node 26 and OpenSSL 3.5.

`bootstrap/Pir/fixtures` holds PIR text (`pir.md` §7): laws `pir/<fixture>`, `pir/refuse-<fixture>`, `pir/tick-runs`.

The [independent probes](../../design/probes-spec/README.md) compare decoded PKM and TickInput fields and
refusals and follow `input/slice-spin` through migration, tick, chain, state and present bytes.
