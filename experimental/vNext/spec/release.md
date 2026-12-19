# Release

Signed release manifests, publisher certificates, head acceptance, the atomic install record and selector, and Windows
Authenticode signing (`bootstrap/Formats/Release.cs`).

## 0. Signatures and names

The root, publishers and nodes use separate keys under `ecdsa-p384-sha384` (FIPS 186-5 P-384 with SHA-384):
- A public key is a 97-byte uncompressed SEC1 point `04 ‖ X ‖ Y` (`REL21`); private files store the local 48-byte
  scalar. A key's name (owner, `NodeId`, lease signer) is the SHA-256 of those 97 bytes, while `signer` in a manifest or
  build association is the SHA-256 of the entire signed certificate text.
- A signature is 96 bytes, IEEE P1363 big-endian `r ‖ s` (192 lowercase hex digits in text, no DER), with
  `1 ≤ r, s < n` (`REL20`, `INP20`) and canonical low-S `s ≤ floor(n / 2)` (`REL19`, `INP19`, never normalized on
  verification). Signed product names hash every byte including the signature line. Open: post-quantum scheme rotation.

## 1. The manifest

LF-terminated ASCII with no trailing spaces, every line in this order (`REL01`–`REL09`, `REL18`, `REL32`):

```
puck-release 1
channel <name>                    1 to 32 of [a-z0-9-] (REL05)
sequence <n>                      decimal without leading zeros, ≥ 1 (REL04)
parent <hash>                     64 zeros at sequence 1, else previous manifest hash (REL08)
stub <platform> <hash> <size>     sorted bytewise: linux, win (REL06, REL07)
node <platform> <hash> <size>     node plan per platform, sorted bytewise
world <family> <hash> <size>      1..64-byte family, sorted, at most 48 worlds (REL32)
object <hash> <size>              deduplicated transitive closure of stubs and plans (excluding role lines/cert), sorted
signer <hash>                     signer certificate hash (§2)
signature ecdsa-p384-sha384 <192 hex>   over every byte through signer's trailing LF
```

## 2. The signer certificate

```
puck-cert 1
key ecdsa-p384-sha384 <194 hex>
channels <name>[,<name>…]         sorted, unique
not-after <seconds>               UTC Unix time
root ecdsa-p384-sha384 <194 hex>
signature ecdsa-p384-sha384 <192 hex>   by root over every byte above this line
```

The root public key is compiled into the stub. `selector install <store> <server> <channel> <digest>` fetches the
out-of-band pinned stub `<digest>`, checks its SHA-256, and runs it once to accept the channel's head (requiring its
platform `stub` line to equal `<digest>`) before keeping `stubs/<hash>/` and writing the install record.

## 3. Accepting a head

Against `(last_name, last_seq)` in the install record (§4), a node accepts head `H` only if:
1. `H` parses canonically and `H.channel` equals the requested channel (`REL31`).
2. Certificate `H.signer` verifies under the stub's root, lists `H.channel`, has not expired (`REL11`–`REL13`), and
   `H.signature` verifies under its key (`REL14`).
3. If `H` equals `last_name`, the node resumes unchanged; otherwise `H.sequence > last_seq` (`REL16`) and verified
   `parent` links reach `last_name` (`REL15`, starting from `tried` when present, §4).
4. Every closure object is fetched and matches its declared SHA-256 and size before mapping (`PKM20`).

The verified head is persisted atomically (`Open:` `host.install` returns failure today; the stub updates the record
before `run`). Worlds switch only when their authority commits a switch (`spec/input.md` §6).

## 4. The install record and the selector

The store path is at most 512 bytes. The install record is at most 53,312 bytes before its trailing `record` line (up to
10 header lines, 120 `world` lines `REL33`, and 120 `checkpoint` lines, each ≤ 270 bytes). Writers replace it atomically
via temporary file, flush, and POSIX `FileRenameInfoEx` followed by flush (falling back to
`MoveFileExA(MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)`) on Windows, or `rename(2)` and directory `fsync` on
Linux, retrying locked files or writer locks every 10 ms for up to 0.5 s (`REL23`):

```
puck-install 1
channel <name>
server <a.b.c.d:port>            optional
active <hash>
previous <hash>                   64 zeros if none
trial <hash>                      64 zeros if none
attempts <0, 1 or 2>
manifest <hash>
sequence <n>
tried <hash> <n>                  optional: release paired with trial or rolled-back trial
world <family> <nonce> <WorldId>  sorted by family then 32-hex nonce, unique WorldIds
checkpoint <WorldId> <newer> [<older> [<aside>]]   sorted by WorldId, unique, matching a world line (trailing zeros omitted)
record <hash>                     SHA-256 of every byte before this line (REL17)
```

Every reader verifies `record <hash>` and exact line order before using the record (`REL17`); only an absent file
permits a fresh install, and a damaged or unreadable record never resets a world to genesis.

- **Checkpoints (`host.checkpoint`):** on clean exit, each ticked device world stores its snapshot and checkpoint
  (`NOD18` on store failure) and updates its `checkpoint` line (`REL23` on replace failure). Resuming from `newer`
  writes `(new, newer, aside)`; resuming from `older` after a damaged or refused `newer` writes `(new, older, newer)`;
  genesis with no line writes `(new)`; anything else leaves the line unchanged (`REL34`). Evicted `aside` hashes are
  re-checked and logged once. First-time families receive a newly drawn `world` line before `run`.
- **Replays:** `puck run <store> [<server>] --play <family> <recording> [--switch <tick> <plan>]... [--from <checkpoint>]`
  (with optional `--record` for non-played device worlds) neither reads nor writes `world` or `checkpoint` lines and
  holds no world locks; all named recordings, plans and checkpoints must exist in the store. Open: replay does not wait
  for late switch preparation (`NOD15`).
- **Concurrency and locks:** locks acquire in order `open` (shared) → `trial` (selector, nonblocking) → `lock` (≤ 0.5 s,
  guarding compare-and-swap record updates; Linux `ENOLCK`, `ENOSYS` or `EOPNOTSUPP` degrades to lockless operation,
  logged once). After downloading, an update rechecks `active`, `manifest`, `trial` and `tried`, exiting 2 to the
  selector (`--selected`) if the stub changed. Each installed world holds `<store>/worlds/<WorldId>` (≤ 0.5 s wait;
  worlds held elsewhere are skipped, or exit 3 restores a trial's attempt when every world is held).
- **Selector and trial promotion:** `selector setup <dir> <server> <channel> <digest>` installs the selector and store;
  with no arguments the selector uses its own directory. It verifies `stubs/<hash>/puck[.exe]` by SHA-256, repairing
  from the store or channel or falling back to `previous`. When `trial` is set with `attempts 0`, it holds
  `<store>/trial`, writes `attempts 1` and launches `--trial` (using a close-on-exec pipe on Linux so exec failure
  restores `attempts 0`, and granting an interrupted `attempts 1` one retry), which writes `attempts 2` on entry. Once
  `host.ready` fires (`spec/abi.md` §5: after every boot world completes a tick, skipping worlds whose `newer` and
  `older` saves are both missing or damaged by hash, or 5 s after the last verdict when all boot worlds are lost), the
  stub's promoter thread retries promotion (`0.5 s` doubling to `8 s`, plus a final attempt on exit), moving `trial` to
  `active`, `active` to `previous`, and `tried` into `manifest`/`sequence`. Unacknowledged trials clear `trial` while
  retaining `tried` so the failed release is not retried.

## 5. The stub's own update and Windows signing

A release with a new platform stub stages `stubs/<hash>/` and `trial`/`tried` (today before `run`; `Open:` in-run
`host.stage_stub` and `run` returning 2) and restarts via the selector. Release binaries link with PE subsystem `2`
(`3` for console tools, `10` reserved for EFI) and identity (`puckc link --platform windows --subsystem gui --product
Puck --company ByteTerrace --version 0.0.0.0`, `spec/executables.md` §3). `puck-channel release` stamps Windows stubs
with `0.0.{sequence >> 16}.{sequence & 65535}` (`REL25` above `2^32 − 1`) and `sequence {n}, parent {16 hex}`, reuses
the parent's signed stub when only the version differs (`REL26` if the parent stub cannot be fetched), links production
stubs against `src/stub/root.puck` (`puck-channel root`), and refuses any stub carrying `src/stub/test-root/` (`REL22`)
or missing PE identity (`REL24`).

Windows releases specify `signing={settings}` (`bootstrap/Channel/signing/`: Artifact Signing `/dlib`/`/dmdf`, store
`thumbprint`, or test `certificate`, signed via `signtool sign /v /fd SHA256 /tr {timestamp} /td SHA256 ...` with RFC
3161 timestamping `http://timestamp.acs.microsoft.com` and exit code 0 required, `REL28`, `REL29`) or `unsigned` (`REL30`
refuses `unsigned` after a signed parent; selectors sign via `puck-channel sign program`). `PeSignature.cs` skips only
directory 4, the attribute certificate table and `CheckSum`. `WinVerifyTrust` (`REL27`) requires full chain and
revocation trust in `puck-channel`, while a signed selector or stub requires offline cached trust at least matching its
own (unsigned builds and Linux builds ask nothing). Open: in-band selector updates.

## Refusals

| Code | Text |
|---|---|
| `REL04` | `'{text}' is not a decimal without leading zeros; write the number plainly` |
| `REL05` | `channel name '{name}' is not 1 to 32 of a-z, 0-9 and -; rename the channel` |
| `REL07` | `the manifest's {line} lines name an unknown platform '{platform}'; v1 has win and linux` |
| `REL08` | `sequence 1 must have parent 64 zeros, and a later sequence a non-zero parent; fix the parent` |
| `REL09` | `the text has a CR, a tab, trailing space or non-ASCII byte at line {n}; write LF-terminated ASCII` |
| `REL11` | `certificate {hash} is signed by root {root}..., not this stub's root; sign it with the owner's root` |
| `REL12` | `certificate {hash} may sign {channels}, not '{channel}'; issue a certificate for the channel` |
| `REL13` | `certificate {hash} expired at {not-after}; issue a new certificate` |
| `REL15` | `head {sequence} does not reach the last verified manifest {last} through its parents; the channel forked, so refuse it and report` |
| `REL16` | `head {sequence} is not after the last verified {last}; a channel never goes back, so refuse it` |
| `REL18` | `{line} names the scheme '{got}', but v1 uses '{expected}' there; write the scheme spec/release.md names` |
| `REL21` | `the key must be an uncompressed point on P-384` |
| `REL31` | `head {hash} is of channel '{got}', not '{asked}'; the server answers for another channel, so refuse it and report` |
| `REL32` | `the manifest lists {n} worlds, and one launch takes {most}; release fewer` |

Other release refusal codes (`Release.cs`, `P384Signature.cs`, `puck-channel`, `stub.puck`): `REL01`, `REL02`, `REL03`,
`REL06`, `REL14`, `REL17`, `REL19`, `REL20`, `REL22`, `REL23`, `REL24`, `REL25`, `REL26`, `REL27`, `REL28`, `REL29`,
`REL30`, `REL33`, `REL34`.

## Vectors

[`release/`](vectors/README.md#release) (public test scalars `SHA-384(tag("puck.test.root.ecdsa"))`,
`SHA-384(tag("puck.test.signer.ecdsa"))` and `SHA-384(tag("puck.test.node.ecdsa"))`, for tests only),
[`ecdsa-p384-sha384/`](vectors/README.md#ecdsa-p384-sha384) and [`std/`](vectors/README.md#std).
