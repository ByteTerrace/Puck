# Release

`bootstrap/Formats/Release.cs` defines the texts. The selector and stub read and change the same install record in `src/stub/records.puck`.

## 0. Signatures and names

The root, publishers and nodes use separate keys under `ecdsa-p384-sha384` (P-384 with SHA-384).
- A public key is a 97-byte uncompressed SEC1 point `04 ‖ X ‖ Y` (`REL21`); private files store the local 48-byte
  scalar. A key's name (owner, `NodeId`, lease signer) is the SHA-256 of those 97 bytes, while `signer` in a manifest or
  build association is the SHA-256 of the entire signed certificate text.
- Coordinates and scalars occupy 48 unsigned big-endian bytes each, including leading zeros. A signature is IEEE P1363
  `r ‖ s` (96 bytes, 192 lowercase hex digits in text). For subgroup order `n`, require `1 ≤ r, s < n` (`REL20`, `INP20`).
  Signers write `min(s, n − s)`. Readers reject high S before verifying (`REL19`, `INP19`). Names hash the signature too,
  so accepting both forms would give a head two names and break the next parent link.

Open: scheme rotation must re-establish trust in retained records before retiring the old keys.

## 1. The manifest

Write printable ASCII, one space between fields, no trailing spaces and LF after every line, in the order below.
Unexpected syntax gives `REL01` and a missing line or final LF gives `REL02`. Write hashes as 64 lowercase hex
digits (`REL03`). Sizes count bytes. Sorted groups have unique keys (`REL06`). Write decimal numbers without leading
zeros. The bootstrap accepts u64 values but the stub accepts at most 19 digits (`REL04`).

```
puck-release 1
channel <name>                    1 to 32 of [a-z0-9-] (REL05)
sequence <n>                      decimal without leading zeros, ≥ 1 (REL04)
parent <hash>                     64 zeros at sequence 1, else previous manifest hash (REL08)
stub <platform> <hash> <size>     one per supported platform, sorted bytewise: linux, win (REL07)
node <platform> <hash> <size>     one node plan per supported platform, sorted bytewise
world <family> <hash> <size>      1..64-byte family, sorted, at most 48 worlds (REL32)
object <hash> <size>              deduplicated transitive closure of stubs and plans (excluding role lines/cert), sorted
signer <hash>                     signer certificate hash (§2)
signature ecdsa-p384-sha384 <192 hex>   over every byte through signer's trailing LF
```

## 2. The signer certificate

Each publisher has its own key. The owner's root certifies that key for the listed channels.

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

The stub checks a new head before launch, in this order.

1. Parse the canonical manifest and match the requested channel (`REL31`). A key can sign for several channels.
   On first install also match the pinned stub before fetching dependencies.
2. Fetch the certificate by hash. Check its root, channel list and `now ≤ not-after` (`REL11`–`REL13`), then verify
   the certificate under that root and the manifest under the certified key (`REL14`).
3. First install needs no history. Otherwise start from `tried` if present, else `manifest` and `sequence`.
   The same name needs no update. Any other head must advance the sequence (`REL16`). For a one-step advance
   require the recorded name as parent. Across a gap walk back by hash to that name, parsing each intervening
   manifest and requiring its sequence above the recorded one (65,536 iterations, `REL15` on failure). The head's
   signature covers them by that chain. Do not check their signers: a certificate may have expired since it was used.
4. Fetch every `object` and `world` and this platform's `stub` and `node`. Check each hash and exact size (`PKM20`)
   before mapping. Store the verified head and publish it atomically as active or on trial (§4).

A published head alone cannot switch a running world ([input §6](input.md)).
Open: in-run installation via `host.install` still returns failure.

## 4. The install record and the selector

The store path fits in 512 bytes. The install record is one struct of 29,144 bytes (`src/stub/records.puck`), kept twice, in
`<store>/install-a` and `<store>/install-b`:

```
off    field
0      bytes[16] tag             "puck.install.v2", zero-padded; a later version changes the number after the v
16     u64 number                1 more with each change
24     u64 sequence              of manifest
32     u64 tried sequence        of tried, or 0
40     u32 attempts              0, 1 or 2; 0 without a trial
44     u32 n                     world count, at most 120
48     bytes[40] channel         1 to 32 of a-z, 0-9 and -, zero-padded
88     bytes[64] server          a.b.c.d:port, zero-padded; empty if the record names none
152    D active                  the selected stub
184    D previous                zero if none
216    D trial                   zero if none
248    D manifest                verified release paired with active
280    D tried                   release paired with trial or with a rolled-back trial; zero if none
312    120 world entries, 240 bytes each, the first n of them used, sorted by family then nonce:
  0      bytes[144] identity     what the WorldId is made of (spec/input.md §1)
  144    D newer                 checkpoint it goes on from, or zero for genesis
  176    D older                 checkpoint that newer continued, or zero
  208    D aside                 one that was newer and was refused, or zero
29112  D digest                  SHA-256 of every byte before it
```

The last 32 bytes of every version of the record are that digest, and nothing is believed before it holds. The record is the copy with
the higher number. Equal numbers with different digests leave no way to choose. If they still disagree under the lock,
refuse both (`REL17`) and ask the player to restore a matching pair. A missing or damaged copy leaves the other,
and the next change writes both again. Where one cannot be read
now, or has a whole digest and another version, nothing is read from the other: it says what was true before, and a world that went on
from there would lose what was played since. With neither copy whole nothing starts (`REL17`), and the message says that the saves are
still there, and where. Only a store with no whole record and an empty `saves/` is installed into.

A trial can go back to the stub before it, and a release does not replace the selector. Both then read what the newer stub wrote, so a
stub writes the version of the record that it found, and one that meets a later version says so and touches nothing.

`saves/` holds what belongs to this machine alone: checkpoints, snapshots and recordings, by their SHA-256. `objects/` holds what any
channel may serve. A name that is missing in `saves/` is never asked for over the network.

Open: to build a lost record again from `saves/`, whose checkpoints each name their world by themselves.

### The disk

Before sweeping temporary files or writing game data, each selector and stub checks the store. Linux first tries to sync
the root directory even when another copy is running. `EINVAL`, `ENOSYS` or `EOPNOTSUPP` means it cannot. Windows
flushes renames through the file itself. Both systems check file locking. If either check finds an unsupported operation,
the program removes only its own new lock file and empty store directory, tells the player why and where to move the
game, and exits.

While alone on `open`, try both an exclusive and a shared lock on separate handles. Both must report contention.
On Linux `ENOLCK`, `ENOSYS` or `EOPNOTSUPP` on the first lock or the lifetime shared lock also stops the launch.
`ENOLCK` can be temporary, so the message suggests trying again before moving the game.
Contention and a full or read-only store do not by themselves mean the disk lacks locks.

### Replacing the record

1. Take locks in order. Hold `open` shared ([channel §4](channel.md)), then `trial` if needed (nonblocking), then
   `lock` for a single change. Under `lock`, compare the record's number and digest with those of the copy used to prepare the
   change. On mismatch retry from the new record. Even first install checks absence under this lock.
2. Sync the copy relied on, since a writer killed before its flush can have left it in memory alone. Write the other
   in place (recreate an overlong damaged copy so nothing follows the digest) and sync it and the root directory:
   now the change is made. Then write the copy relied on in the same way.
   Whatever cuts this short costs one of the two copies, and the one left is the old record or the new.
3. If the sync of the first copy fails, its bytes can be read back and still not be on the disk. Write zeros over its tag and
   sync those, and the change is refused (`REL23`). If that fails too, nobody can say which record the next launch
   finds: both checkpoints then stay in the store.
4. A reader takes no lock. If it finds neither copy whole, it looks once more under `lock`.
5. Retry held reads every 10 ms and writer lock contention every 1 ms, each up to 0.5 s. A writer timeout costs the
   write (`REL23`). Never bypass the lock on timeout. Release `lock` before waiting for a child.

A record written in place needs no new space where the disk writes over old bytes (ext4, NTFS), so there a full disk can still
record a trial's end. btrfs and ReFS write changed blocks elsewhere and can refuse. The life of an install
holds on NTFS, ReFS, ext4, btrfs and exFAT.

Other files are renamed into place from a flushed temporary one. Linux syncs the directories. Windows sets the name through the
file's own handle, opened with `FILE_FLAG_WRITE_THROUGH`, and flushes it (`FileRenameInfo`).

### What the player is told, and the log

When a launch ends for a reason, one message says so: plain words and what to do, where the log is, and last the line for us
with its code. It goes to standard output, or to a message box where Windows gives the program none (Linux: standard error). The launcher
tells its own refusals and the node's, the selector its own and a crash. A trial says nothing, for the launcher before it may go on.

What the selector, the stub and the node say is also appended to `log.txt` in the store, whole lines, by every copy that
runs. When it has over 128 KiB as a program starts, it becomes `log-before.txt` in place of the one before. At 256 KiB only how a
run ended still goes in. So both files have about half a MiB at most, which is the last few dozen runs or more. The store's
path, which may name the player, is written `<game>`. The log names the channel's addresses, worlds and saves by their hashes, and the graphics card.

### Installed worlds and replays

The stub draws a nonce for each new device family and records its identity before `run`. Its federation is the SHA-256 of the root key in the stub, and its maker is zero, since nobody has a key yet. A same-stub update writes
new identities with the release so a full disk cannot separate them. No identity is evicted. At 120 worlds a new
family blocks the update or, for an already installed release, the launch (`REL33`). Updates count every family,
including those replaced by recordings for this launch.

Hold `worlds/<WorldId>` for the process lifetime. Allow 0.5 s total for all worlds, skip those held elsewhere and
exit 3 if all are held. Other lock errors log a warning and the world runs. Retry a missing lock before each
automatic save. Until it succeeds, skip that save. Two copies at the same tick can produce the same snapshot
with different checkpoints, so neither can safely remove a cancelled save without the lock. The clean-exit
checkpoint uses a raw snapshot that is never reclaimed. Reread checkpoints after acquiring the worlds so a
previous process's final save reaches the boot record.

**A device world is saved once a minute as it plays**, so a crash or power cut costs a minute and the time of a save.
Between two ticks the tick thread copies the arena, and the save thread gives it to `host.save` ([abi §5](abi.md)).
Recordings hash the same with saves or without, and a replay is not saved.

- One copy at a time and no queue. A failed save is lost, play goes on, and it is said once until one succeeds (`REL35`, `REL23`).
- A quit drops a save whose record is not yet being written, waits for one whose is, and then makes its own checkpoint.
- An arena with no room in the saves pool is saved only at a clean exit (`BUD04`). Other worlds are saved as usual.

Remove only saves of this process, and only once two newer checkpoints continue them and the synced record no longer
names them. Remove the checkpoint before its snapshot. A kill between steps leaves something unused, never
something missing. A held file waits for the next save.

On clean exit the node stores a snapshot and checkpoint for each ticked device world (`NOD18` on store failure).
`host.checkpoint` replaces the three names together (`REL23` on write failure). Boot offers the newer and older names.

| Resumed from | newer, older, aside |
|---|---|
| newer | new, newer, aside |
| older, the newer being refused at this boot | new, older, newer |
| older, arriving again at the damaged newer | unchanged: storing it mended it |
| genesis, all three zero | new |
| anything else | unchanged (`REL34`), with the new checkpoint only in the store |

A child of the same parent that another copy wrote was not refused at this boot and keeps its place (`REL34`).
Recheck and log a displaced aside, leaving its objects in the store.

Use `puck run <store> [<server>] --play <family> <recording> [--switch <tick> <plan>]... [--from <checkpoint>]`
once per played family (up to 16). The stub substitutes the recording's identity and commands, takes no lock for
that world and records nothing of it. The recording and checkpoint lie in `saves/`. Check them and the named plans before launch, and refuse
a recording from another federation, for no world crosses between two. List up to 16
switches per family at strictly increasing positive ticks. A checkpoint must match the world and have its plan and
snapshot in the store. Resume after its tick, skipping switches up to that tick. `--record` captures device worlds.

A world that plays a recording waits before the tick of a switch until the plan is ready or refused, since it has no clock to keep. One that is
played live goes on without it: the node refuses the switch (`NOD15`) and continues on the old plan.

### Selection and trial

`selector setup <dir> <server> <channel> <digest>` installs the selector and store. With no arguments the selector
uses its directory and the recorded server. It hashes `stubs/<hash>/puck[.exe]`, repairs from the store or channel,
falls back from `active` to `previous` and refuses if neither works.

- After downloading, recheck `active`, `manifest`, `trial` and `tried`. Respect any intervening update. A changed
  selection (`--selected`) or newly staged stub returns 2 to restart selection (at most 16 rounds).
- Hold `trial` while trying a stub. Other selectors run `active`. An updater holding this lock can supersede an
  unstarted trial. A trial runs its own `tried` release without checking for a new head.
- Verify or repair the trial program, mark attempts 1 and launch with `--trial`. If placement or marking fails, run
  `active`. The stub tries to write 2 on entry. Finding 1 at the next launch permits one retry, marking 2 first.
  Restore 0 on exit 3 or OS launch failure (a close-on-exec pipe distinguishes Linux exec failure from exit 127).
- The node calls `host.ready` once each boot world completes a tick. Ignore worlds whose available saves are all
  missing or damaged by hash (checkpoint or snapshot). If all are lost wait 5 s after the last verdict. A held file
  or a whole but refused save still counts against the trial.
- The promoter thread retries after 0.5 s, doubling to 8 s, with one final try on exit. Promotion moves `active` to
  `previous`, `trial` to `active` and `tried` to `manifest` and `sequence`, clearing `tried`, `trial` and attempts.
- After an unpromoted run or on finding attempts 2, clear the trial and attempts and run `active`. Keep `tried`
  as the last verified head so a rollback neither retries that release nor cycles between failed ones.

## 5. The stub's own update and Windows signing

Before launching the node, the stub stages a changed platform binary in `stubs/<hash>/`, records `trial` and
`tried` together and returns 2 to the selector. Keep the active stub paired with its manifest until promotion
because the new node may depend on the new stub.

Open: `host.stage_stub` returns failure. No node requests this restart during `run`. Selector updates require trusted installation.

Link production stubs with the owner's `src/stub/root.puck` (`puck-channel root`). `puck-channel release` refuses
the public test key anywhere in a stub (`REL22`) or a Windows stub lacking PE identity (`REL24`).
Use subsystem 2 for Windows GUI releases, 3 for console tools and reserve 10 for EFI ([executables §3](executables.md)).

1. For each parent fetch its Windows stub if listed (`REL26` on failure). Compare after matching version fields and
   removing the signature. `PeSignature.cs` excludes only CheckSum, directory 4 and the complete certificate table
   from the end of the program to EOF. Reuse identical parent bytes to avoid restarting every player. A signing
   release reuses only a signed, trusted parent. `unsigned` cannot replace a signed parent (`REL30`).
2. Otherwise stamp `0.0.{sequence >> 16}.{sequence & 65535}` (`REL25` above 2³² − 1) and `sequence {n}, parent {16 hex}`.
   Use the parent prefix because the new manifest will name this stub by the hash of its final signed bytes.
3. Choose `unsigned` or `signing={file}` (`REL29` for invalid settings). SignTool uses `sign /v /fd SHA256` with
   Artifact Signing (`/dlib` and `/dmdf`), a store thumbprint or a test certificate. Require RFC 3161 timestamping
   (`/tr {timestamp} /td SHA256`, optional for test files) so the signature survives certificate expiry. Require exit 0
   and the unchanged program under the signature (`REL28`). Require chain and revocation trust (`REL27`).
4. Compute the plan closure (`Closure.cs`), sign the manifest and publish it. Repeat on a new parent.
   Releases carry no selector. Sign it separately with `puck-channel sign program`.

At first install the selector checks the incoming stub, and before staging the running stub checks its successor.
A signed Windows program accepts offline `WinVerifyTrust` success or exactly its own trust status, without querying
revocation. Failure (`REL27`) leaves the install unchanged. Unsigned programs and Linux skip this check.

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
| `REL17` | `Puck cannot tell which world each of your saves belongs to, because the files install-a and install-b are missing or damaged. Your saves are still there, in {store}/saves, and nothing was changed. Keep that folder. If you have a copy of the game folder, put install-a or install-b back from it. To play a new game meanwhile, install it in another folder.` With no saves yet: `the install record is damaged, and there are no saves yet; install the game again`. Of a later version: `a newer Puck wrote this game's install record. Nothing was changed. Start the game with the newer Puck.` |
| `REL18` | `{line} names the scheme '{got}', but v1 uses '{expected}' there; write the scheme spec/release.md names` |
| `REL21` | `the key must be an uncompressed point on P-384` |
| `REL31` | `head {hash} is of channel '{got}', not '{asked}'; the server answers for another channel, so refuse it and report` |
| `REL32` | `the manifest lists {n} worlds, and one launch takes {most}; release fewer` |
| `REL35` | `the play could not be saved now ({operation} {path}: OS error {n}); it goes on, and is saved again in a minute` |

## Example of a signing input

For the [example build key](plan.md#example-of-a-build-key), a [build association](channel.md) signs
the following ASCII bytes, including the LF after the signer. Their SHA-256 is
`c9222a9a7908dd0a96215a87167a070ac85e833ea6c4d90845d2782c0acf2855`.

```text
puck-build 1
channel test
key 5938c1d554dd2bf2c4d81722c96402d1ece4cb5f8e80515ff1eb6f741f32d4c4
image 53e25eeb8031c6fac2a0655667c8fdeca7aff153e24f170eb592595622b9cee2 208
interface b430ea1af84407b7a161cff542e71314e46fdedc89355072379090f6bdb2f032 0
signer cb4ac0de55fac7cc3d0d5256a87d4a40bccb29b50ea92fbc186af9bcb63b034e
```

The laws use publicly known test scalars `SHA-384(tag("puck.test.root.ecdsa"))` and
`SHA-384(tag("puck.test.signer.ecdsa"))`. They belong only in tests. The [P-384 reference cases](vectors/README.md)
include signatures subject to the low-S rule in §0.
