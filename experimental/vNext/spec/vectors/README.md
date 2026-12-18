Release texts carry real signatures by the test keys (`release.md`, Vectors): certificates by the root composite
(`slhdsa256s-ecdsa-p384-sha512`), manifests and build associations by the signer composite (`mldsa87-ecdsa-p384-sha512`),
checked by `release/signatures`. Input records too (`input.md`, Vectors): the epoch-0 lease is signed by the owner's
root composite, the others (later leases, prepares, reports) by node keys (`mldsa87-ecdsa-p384-sha512`), checked by
`input/signed-files`.# Golden vectors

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
| `layout/` | bytes | `layout.md` §4 | `layout/<case>` |
| `restore/` | bytes | `layout.md` §8 | `restore/<case>` |
| `present/` | bytes | `layout.md` §10 | `present/<case>` |
| `state/` | bytes | `layout.md` §9, `plan.md` §3 | `state/<case>` |
| `image/` | bytes | `image.md` | `image/<case>`, and `image/run-*`, which map the fixture images and call them |
| `plan/` | bytes | `plan.md` | `plan/<case>`, `plan/edits`, `plan/migrate-runs`, `plan/shrink-refuses` |
| `source/` | table | `plan.md` §1 | `source/keys` |
| `frame/` | bytes | `frame.md` §4 | `frame/<case>` |
| `budget` | (laws) | `budget.md` §3 | `budget/need` |
| `input/` | bytes | `input.md` §2, §5 | `input/<case>` |
| `chain/` | bytes and generated table | `input.md` §3 | `chain/first`, `chain/refuse-gap`, `chain/slice-trace` (600 ticks across a switch), `chain/plan-in-chain` |
| `lease/`, `checkpoint/`, `prepare/` | bytes | `input.md` §4, §6 | `<dir>/<case>` |
| `report/` | text | `input.md` §6 | `report/<case>` |
| `release/` | text | `release.md`, `channel.md` §5 | `release/<case>`, `release/accept`, `release/selector` |
| `channel/` | bytes (CRLF) | `channel.md` | `channel/<case>` |
| `ml-dsa-87/` | table | `release.md` (FIPS 204) | `ml-dsa-87/fips204` (NIST's ACVP cases for the signer's post-quantum half, through .NET's MLDsa) |
| `slh-dsa-sha2-256s/` | table | `release.md` (FIPS 205) | `slh-dsa-sha2-256s/fips205` (NIST's ACVP cases for the root's post-quantum half), `slh-dsa-sha2-256s/openssl` (keys and signatures by OpenSSL 3.5) |
| `composite/` | table | `release.md` (draft-ietf-lamps-pq-composite-sigs-15) | `composite/mldsa87-ecdsa-p384` (the draft's own vector and a refusal for each half), `composite/slhdsa256s-ecdsa-p384` (the root's, each half checked by OpenSSL) |

The signed vectors use the public test keys in `release.md` and `input.md`. The root signs the certificate and
genesis lease. The publishing key signs manifests and build associations. The test node signs the prepare and both
reports. HTTP examples embed those same records. For hedged signatures the generator compares signing inputs and
verifies the saved signature before reusing it, preserving the record's hash and all references to it.
Run `node design/probes-p3/verify.mjs` from vNext to check these records independently with Node 26 and OpenSSL 3.5.

`bootstrap/Pir/fixtures` holds PIR text (`pir.md` §7): laws `pir/<fixture>`, `pir/refuse-<fixture>`, `pir/tick-runs`.

The [independent probes](../../design/probes-spec/README.md) compare decoded PKM and TickInput fields and
refusals and follow `input/slice-spin` through migration, tick, chain, state and present bytes.
