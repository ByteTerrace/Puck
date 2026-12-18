# Release

Every machine runs what a signed channel publishes (driver 4, M5), and every product is named by the SHA-256 of its
bytes (driver 5). This file defines the canonical text manifest, the signer certificate, the signing input, how a node
accepts a head, the install record and its selector, and the stub's update through the join path (choices 13 and 14).
The reader and writer are `bootstrap/Formats/Release.cs`.

**Signatures are post-quantum** (choice 14). The owner's **root** is an SLH-DSA-SHA2-128s key (FIPS 205: hash-based,
SHA-256 only; public key 32 bytes, signature 7,856), which signs certificates rarely; each publishing machine's
**signer** is an ML-DSA-87 key (FIPS 204: public key 2,592 bytes, signature 4,627), which signs manifests and build
associations. Both sign the pure variant (the message itself, never a prehash) with an empty context, hedged with
fresh randomness, and each signed text names its scheme, so any FIPS 204 or FIPS 205 implementation verifies a
release with no Puck code. In `bootstrap/Crypto`, ML-DSA-87 is .NET's `MLDsa` and SLH-DSA-SHA2-128s is written in C#
from FIPS 205 (.NET's `SlhDsa` has no Windows provider); both are checked against NIST's ACVP vectors and OpenSSL 3.5
(`spec/vectors/ml-dsa-87`, `spec/vectors/slh-dsa-sha2-128s`), and the stub's verifier in the language is checked
against the same. Measured on the slowest machine (the 2060, `design/probes-p3/pq-sign`): an ML-DSA-87 signature in
0.5 ms, verified in 0.13 ms; an SLH-DSA-SHA2-128s signature in 1.24 s, verified in 1.3 ms (OpenSSL: 0.82 s and 0.78 ms). Names are SHA-256 (FIPS
180-4) of the exact bytes, never an embedded self-hash (the attack on A 7). Considered and not used: minisign and
signify (signature files with no certificate chain, which the per-machine signers need), and OCI's distribution
manifests (JSON, which the stub would have to parse).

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
signature ml-dsa-87 <9254 hex>    ML-DSA-87 by the certificate's key over every byte above this line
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
key ml-dsa-87 <5184 hex>          the signer's ML-DSA-87 public key (FIPS 204, 2,592 bytes)
channels <name>[,<name>…]         the channels it may sign, sorted, each once
not-after <seconds>               Unix time, UTC; the certificate is invalid after it
root slh-dsa-sha2-128s <64 hex>    the root public key that signed it (FIPS 205: PK.seed ‖ PK.root, 32 bytes)
signature slh-dsa-sha2-128s <15712 hex>   SLH-DSA-SHA2-128s by the root over every byte above this line
```

The root public key is compiled into the stub. A trusted install provisions the first stub by a digest pinned out of
band (the channel page shows it; `sha256sum` or `Get-FileHash` checks it), so nothing on the network authenticates the
root it carries (the attack on C 7).

## 3. Accepting a head

A node holds the last verified manifest's name and sequence in its install record (§4). It accepts a fetched head `H`
only if, in order:

1. `H` parses canonically (`REL01`–`REL09`).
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
| `REL03` | `'{text}' is not 64 lowercase hex digits; write the SHA-256 as 64 characters 0-9a-f`, or for a key or signature `'{text}' is not {n} lowercase hex digits ({bytes} bytes of {scheme}); write it as hex` |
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
| `REL18` | `{line} names the scheme '{scheme}', but v1 uses {expected} there; write the scheme spec/release.md names` |
| `REL17` | `install record line {n} is '{line}' but must be '{expected}'; write the record as spec/release.md §4 shows` |

## Vectors

`spec/vectors/release/`: the slice's manifest at sequence 1 and 2 (stubs and node plans for win and linux, the slice's
world plan and its closure), a certificate, an install record with a trial, and refusals for `REL01`–`REL09` and `REL17`.
Each signed text's `.expect` gives its signing input's length and SHA-256, and its signature is real: the **test
root** is the SLH-DSA-SHA2-128s key whose SK.seed, SK.prf and PK.seed are the first 48 bytes of
`SHA-512(tag("puck.test.root"))` (`slh_keygen_internal`), and the **test signer** the ML-DSA-87 key of the seed
`SHA-256(tag("puck.test.signer"))` (`ML-DSA.KeyGen_internal`): public, for vectors and laws only (a stub built with the
test root trusts anyone who reads this line). Signing is hedged, so a regenerated vector keeps the signature on disk
while its signing input is unchanged and the signature verifies. Refusals add `REL18` (`refuse-scheme`) and a short
signature (`refuse-signature-size`, `REL03`).
`release/accept` checks §3's sequence and parent rules (`Manifest.Follows`); `release/signatures` verifies the texts on
disk, and `release/refuse-signatures` the refusals `REL11`–`REL14` with real signatures (`bootstrap/Crypto`).
