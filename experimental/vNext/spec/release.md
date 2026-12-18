# Release

Every machine runs what a signed channel publishes (driver 4, M5), and every product is named by the SHA-256 of its
bytes (driver 5). This file defines the canonical text manifest, the signer certificate, the signing input, how a node
accepts a head, the install record and its selector, and the stub's update through the join path (choices 13 and 14).
The reader and writer are `bootstrap/Formats/Release.cs`.

**Every signature is a composite at NIST category 5** (choice 14), valid only if both halves verify, so each rests on
two independent assumptions. Each publishing machine's **signer** (and each node, `spec/input.md`) is
`mldsa87-ecdsa-p384-sha512`: draft-ietf-lamps-pq-composite-sigs-15's id-MLDSA87-ECDSA-P384-SHA512, ML-DSA-87 (FIPS 204)
with ECDSA P-384 (FIPS 186-5, SHA-384), public key 2,689 bytes, signature 4,627 bytes then a DER ECDSA signature. The
owner's **root** is `slhdsa256s-ecdsa-p384-sha512`: SLH-DSA-SHA2-256s (FIPS 205, hash-based) with ECDSA P-384 in the
same construction under Puck's label `PUCK-COMPSIG-SLHDSA256S-ECDSA-P384-SHA512` (no IETF composite pairs SLH-DSA with
ECDSA), public key 161 bytes, signature 29,792 bytes then a DER ECDSA signature; it signs certificates and the owner's
leases, rarely. Both follow draft-15 §2.2 to §4: each half signs M' = Prefix ‖ Label ‖ len(ctx) ‖ ctx ‖ SHA-512(M), the
post-quantum half with the label as its own FIPS 204 or FIPS 205 context, ECDSA with SHA-384; the context is empty here;
signing is hedged. A signature is the post-quantum half, fixed in size, then one canonical DER Ecdsa-Sig-Value (RFC 3279
§2.2.3) of 8 to 103 bytes with low S. In `bootstrap/Crypto`, the signer's composite is .NET's `CompositeMLDsa`, checked against
draft-15's own vector; SLH-DSA-SHA2-256s is written in C# from FIPS 205 (.NET's `SlhDsa` has no Windows provider),
checked against NIST's ACVP vectors and OpenSSL 3.5; ECDSA P-384 is .NET's `ECDsa` (`spec/vectors/composite`,
`ml-dsa-87`, `slh-dsa-sha2-256s`); the stub's verifier in the language is checked against the same. Measured on the
slowest machine (the 2060, `design/probes-p3/pq-sign`): a signer signature in 1.7 ms, verified in 0.68 ms; a root
signature in 1.95 s, verified in 3.4 ms. Names are SHA-256 (FIPS 180-4) of the exact bytes, never an embedded self-hash
(the attack on A 7); a key's name is the SHA-256 of its public key, both halves. Considered and not used: minisign and
signify (signature files with no certificate chain, which the per-machine signers need), and OCI's distribution
manifests (JSON, which the stub would have to parse).

**One encoding per signature.** Puck narrows [draft-15](https://www.ietf.org/archive/id/draft-ietf-lamps-pq-composite-sigs-15.html)
for manifests, certificates, build associations, leases, prepares and reports. Names cover signatures and some records
are compared byte for byte. ECDSA accepts both `(r, s)` and `(r, n − s)`. Accepting both would give a signed head two
names and break its successor's parent link (`REL15`). This rule preserves a single encoding for the pair. A fresh
hedged signature of the same input can still differ.

For the P-384 subgroup order `n` ([RFC 5903 §3.2](https://www.rfc-editor.org/rfc/rfc5903#section-3.2)), signers
write `min(s, n − s)` after signing (the [LOW_S convention](https://bips.dev/146/) applied to P-384).
Before checking either half, readers and verifiers require exactly one DER sequence of two minimally encoded
integers ([RFC 3279 §2.2.3](https://www.rfc-editor.org/rfc/rfc3279#section-2.2.3)), `1 ≤ r < n` and
`1 ≤ s ≤ floor(n/2)`, with no trailing bytes. Refuse a noncanonical ECDSA half (`REL19`, or `INP19` for input
records). Never normalize on receipt. Both original Appendix E examples have high S. The laws check the original
bytes with the draft provider, then check Puck's low-S and empty-context requirements separately.

## 1. The manifest

ASCII, LF line endings, no trailing spaces, every line in this order:

```
puck-release 1
channel <name>                    1 to 32 of [a-z0-9-]
sequence <n>                      decimal, no leading zeros, ≥ 1
parent <hash>                     the previous manifest's hash; 64 zeros at sequence 1
stub <platform> <hash> <size>     one per platform, sorted bytewise: linux, win (efi and the consoles are doors)
node <platform> <hash> <size>     the node plan per platform (spec/plan.md §2), sorted bytewise
world <family> <hash> <size>      each world plan, sorted by family
object <hash> <size>              every other product the stubs and plans name, sorted by hash, each once
signer <hash>                     the signer certificate's hash (§2)
signature mldsa87-ecdsa-p384-sha512 <hex>   the signer composite by the certificate's key over every byte above this line
```

Hashes are 64 lowercase hex digits, sizes decimal byte counts. The **closure** is every product a listed stub or plan
names, transitively (images, layouts, frame programs, shaders), excluding the role lines' own products; each appears
once, and nothing else does. The certificate is not in the closure: it is fetched by its hash. The **signing input** is
the manifest's bytes up to and including the newline that ends the `signer` line. A manifest's **name** is the SHA-256
of all its bytes, signature line included.

## 2. The signer certificate

The owner's root key signs one certificate per publishing machine, so each signs with its own key and no secret is
shared:

```
puck-cert 1
key mldsa87-ecdsa-p384-sha512 <5378 hex>   the signer's composite public key (2,689 bytes: ML-DSA-87, then the P-384 point)
channels <name>[,<name>…]         the channels it may sign, sorted, each once
not-after <seconds>               Unix time, UTC; the certificate is invalid after it
root slhdsa256s-ecdsa-p384-sha512 <322 hex>   the root public key that signed it (161 bytes: SLH-DSA PK.seed ‖ PK.root, then the point)
signature slhdsa256s-ecdsa-p384-sha512 <hex>  the root composite over every byte above this line
```

The root public key is compiled into the stub. A trusted install provisions the first stub by a digest pinned out of
band (the channel page shows it; `sha256sum` or `Get-FileHash` checks it), so nothing on the network authenticates the
root it carries (the attack on C 7).

## 3. Accepting a head

A node holds the last verified manifest's name and sequence in its install record (§4). It accepts a fetched head `H`
only if, in order:

1. `H` parses canonically (`REL01`–`REL09`, `REL18`, `REL19`).
2. The certificate `H.signer` names verifies under the stub's root, lists `H.channel`, and has not expired
   (`REL11`–`REL13`); `H.signature` verifies under its key (`REL14`).
3. `H.sequence > last`, and either `H.sequence = last + 1` with `H.parent = last's name`, or the node walks `parent`
   back (each manifest verified the same way) until it reaches `last`'s name (`REL15`). An `H` equal to `last` by name
   resumes with nothing to do; any other `H.sequence ≤ last` is refused (`REL16`).
4. Every closure object is fetched and its SHA-256 and size equal its line before anything is mapped (`PKM20`).

Then the node records `H`'s name and sequence atomically (`host.install`). The head is what is published, not what
runs: each world switches only when its authority commits the switch (`spec/input.md` §6).

## 4. The install record and the selector

The OS launches a minimal **selector**, written in the language like the stub and installed by the trusted install. It
reads one record, replaced atomically (written to a temporary file, flushed, then `MoveFileExW(MOVEFILE_REPLACE_EXISTING
| MOVEFILE_WRITE_THROUGH)` on Windows or `rename(2)` and an `fsync` of the directory on Linux):

```
puck-install 1
channel <name>
active <hash>                     the stub the selector launches
previous <hash>                   the stub before it (64 zeros if none)
trial <hash>                      a stub under trial (64 zeros if none)
attempts <0 or 1>                 trial launches made
manifest <hash>                   the last verified manifest's name
sequence <n>                      its sequence
```

Stubs live in immutable directories `stubs/<hash>/puck.exe` (Windows) or `stubs/<hash>/puck` (Linux). The selector
checks the SHA-256 of the stub it launches against the record. With a trial and `attempts 0`, it writes `attempts 1`,
then launches the trial with `--trial`; a trial that reaches a healthy running node acknowledges by rewriting the record
(`active` = trial, `previous` = the old active, `trial` zero, `attempts 0`). Otherwise (the trial exits, crashes or never
acknowledges, or `attempts` was already 1) the selector clears the trial and launches `active`. No step leaves the
machine without a launchable stub (the attack on C 11's two renames).

## 5. The stub's own update

A node that accepts a head whose `stub <platform>` differs from its own: fetches and verifies the new stub; calls
`host.stage_stub`, which writes `stubs/<hash>/` and the record's trial; persists its worlds' checkpoints; and returns 2
from `run`. The stub exits, the selector starts the trial, and the trial joins through the join path (checkpoint and the
inputs since, `spec/input.md` §4): a stub update is a restart, the one update that is not hot, and the old stub stays
`previous` for recovery. The stub's PE32+ is written by P3's PE writer and its ELF64 by P2's ELF writer
(`bootstrap/Executables`, one `ExecutableImage` for both); the PE writer's **subsystem is a parameter**:
2 (Windows GUI) for `stub win`, 3 (console) for tools, and 10 (EFI application) for a `stub efi` later.

**Open:** replacing the selector itself in band (it changes only with a trusted install in v1). The test that settles
it: a selector update staged as a trial selector that the old selector launches once and that rewrites a second record.

## Refusals

| Code | Text |
|---|---|
| `REL01` | `{kind} line {n} is '{line}' but must be '{expected}'; write the {kind} as spec/release.md shows` |
| `REL02` | `{kind} ends without its {field} line; add it` |
| `REL03` | `'{text}' is not 64 lowercase hex digits; write the SHA-256 as 64 characters 0-9a-f`, for a key `'{text}' is not {n} lowercase hex digits ({bytes} bytes of {scheme}); write it as hex`, or for a signature `'{text}' is not a {scheme} signature ({bytes} bytes, then a DER ECDSA signature) in lowercase hex; write it as hex` |
| `REL04` | `'{text}' is not a decimal without leading zeros; write the number plainly` |
| `REL05` | `channel name '{name}' is not 1 to 32 of a-z, 0-9 and -; rename the channel` |
| `REL06` | `{lines} are not sorted or repeat '{key}'; sort them and list each once` |
| `REL07` | `the manifest's {line} lines name an unknown platform '{platform}'; v1 has win and linux` |
| `REL08` | `sequence 1 must have parent 64 zeros, and a later sequence a non-zero parent; fix the parent` |
| `REL09` | `the text has a CR, a tab, trailing space or non-ASCII byte at line {n}; write LF-terminated ASCII` |
| `REL11` | `certificate {hash} is signed by root {root}, not this stub's root; sign it with the owner's root` |
| `REL12` | `certificate {hash} may sign {channels}, not '{channel}'; issue a certificate for the channel` |
| `REL13` | `certificate {hash} expired at {not-after}; issue a new certificate` |
| `REL14` | `the {kind}'s signature does not verify under the {scheme} {key}; it was altered or signed by another key, so fetch it again` |
| `REL15` | `head {sequence} does not reach the last verified manifest {last} through its parents; the channel forked, so refuse it and report` |
| `REL16` | `head {sequence} is not after the last verified {last}; a channel never goes back, so refuse it` |
| `REL17` | `install record line {n} is '{line}' but must be '{expected}'; write the record as spec/release.md §4 shows` |
| `REL18` | `{line} names the scheme '{got}', but v1 uses '{expected}' there; write the scheme spec/release.md names` |
| `REL19` | `the ECDSA half must be one minimal DER P-384 signature with low S. Fetch the canonical signed bytes` |

## Vectors

`spec/vectors/release/`: the slice's manifest at sequence 1 and 2 (stubs and node plans for win and linux, the slice's
world plan and its closure), a certificate, an install record with a trial, and refusals for `REL01`–`REL09` and `REL17`.
Each signed text's `.expect` gives its signing input's length and SHA-256, and its signature is real: the **test
root**'s SLH-DSA half has SK.seed, SK.prf and PK.seed `SHA-256(tag("puck.test.root.sk-seed"))`, `(...sk-prf)` and
`(...pk-seed)` (`slh_keygen_internal`) and its ECDSA half the scalar `SHA-384(tag("puck.test.root.ecdsa"))`; the **test
signer**'s ML-DSA seed is `SHA-256(tag("puck.test.signer"))` and its scalar `SHA-384(tag("puck.test.signer.ecdsa"))`:
public, for vectors and laws only (a stub built with the
test root trusts anyone who reads this line). Signing is hedged, so a regenerated vector keeps the signature on disk
while its signing input is unchanged and the signature verifies. Refusals add `REL18` (`refuse-scheme`) and a short
signature (`refuse-signature-size`, `REL03`).
`release/accept` checks §3's sequence and parent rules (`Manifest.Follows`); `release/signatures` verifies the texts on
disk, and `release/refuse-signatures` the refusals `REL11`–`REL14` with real signatures (`bootstrap/Crypto`).
