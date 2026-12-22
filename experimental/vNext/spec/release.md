# Release

`bootstrap/Formats/Release.cs` defines the texts. The selector and stub read and change the same install record, and the stub the index of worlds beside it, in
`src/stub/records.puck`.

## 0. Signatures and names

The root, publishers and nodes use separate keys under `ecdsa-p384-sha384` (P-384 with SHA-384).
- A public key is a 97-byte uncompressed SEC1 point `04 ‖ X ‖ Y` (`REL21`); private files store the local 48-byte
  scalar. A key's name (owner, `NodeId`, lease signer) is the SHA-256 of those 97 bytes, while `signer` in a manifest or
  build association is the SHA-256 of the entire signed certificate text.
- Coordinates and scalars occupy 48 unsigned big-endian bytes each, including leading zeros. A signature is IEEE P1363
  `r ‖ s` (96 bytes, 192 lowercase hex digits in text). For subgroup order `n`, require `1 ≤ r, s < n` (`REL20`, `INP20`).
  Signers write `min(s, n − s)`. Readers reject high S before verifying (`REL19`, `INP19`). Names hash the signature too,
  so accepting both forms would give a head two names and break the next parent link.

## 1. The manifest

Write printable ASCII, one space between fields, no trailing spaces and LF after every line, in the order below.
Unexpected syntax gives `REL01` and a missing line or final LF gives `REL02`. Write hashes as 64 lowercase hex
digits (`REL03`). Sizes count bytes. Sorted groups have unique keys (`REL06`). Write decimal numbers as `u64` values
without leading zeros, in 1 to 20 digits, in the bootstrap and the stub alike (`REL04`).

```
puck-release 1
channel <name>                    1 to 32 of [a-z0-9-] (REL05)
sequence <n>                      decimal without leading zeros, ≥ 1 (REL04)
parent <hash>                     64 zeros at sequence 1, else previous manifest hash (REL08)
stub <platform> <hash> <size>     one per supported platform, sorted bytewise: linux, win (REL07)
node <platform> <hash> <size>     one node plan per supported platform, sorted bytewise
world <family> <hash> <size>      1..64-byte family, sorted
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

## 4. The install record and the selector

The store path fits in 512 bytes. The install record is one struct of 344 bytes (`src/stub/records.puck`), kept twice, in
`<store>/install-a` and `<store>/install-b`:

```
off    field
0      bytes[16] tag             "puck.install.v3", zero-padded; a later version changes the number after the v
16     u64 number                1 more with each change
24     u64 sequence              of manifest
32     u64 tried sequence        of tried, or 0
40     u32 attempts              0, 1 or 2; 0 without a trial
44     u32                       zero
48     bytes[40] channel         1 to 32 of a-z, 0-9 and -, zero-padded
88     bytes[64] server          a.b.c.d:port, zero-padded; empty if the record names none
152    D active                  the selected stub
184    D previous                zero if none
216    D trial                   zero if none
248    D manifest                verified release paired with active
280    D tried                   release paired with trial or with a rolled-back trial; zero if none
312    D digest                  SHA-256 of every byte before it
```

The index of worlds has an entry of 296 bytes for each world. It is kept twice as well, in
`<store>/index-a/<maker>/<WorldId>` and `<store>/index-b/<maker>/<WorldId>`. `<maker>` is the WorldId of the world whose
[question started it](input.md#a-question-that-starts-a-world), or 64 zeros for a world that runs by itself:

```
off    field
0      bytes[16] tag             "puck.indexed.v1", zero-padded
16     u64 number                1 more with each change
24     bytes[144] identity       what the WorldId is made of (spec/input.md §1)
168    D newer                   checkpoint it goes on from, or zero for genesis
200    D older                   checkpoint that newer continued, or zero
232    D aside                   one that was newer and was refused, or zero
264    D digest                  SHA-256 of every byte before it
```

A change of one world writes its entry and no other, and nothing limits how many there are. A launch reads the entries under
the 64 zeros and then those under each world that it runs, so a world whose maker does not run costs it nothing.
An entry whose identity gives another path counts as damaged.

What follows holds for the record and for every entry. Verify the trailing digest before interpreting any version. Choose the higher record number.
If equal numbers still disagree under lock, refuse both (`REL17`). A missing or damaged copy
leaves the other usable. Rewrite both on the next change. A failed size query, incomplete read
or intact unsupported version blocks launch even with a good second copy. That copy may be stale.
Preserve the version on write so the selector and rollback stub can read it.
With neither copy whole, stop (`REL17`) and identify the saves directory.
Install only with no whole record and empty `saves/`. An index without any world although `worlds/` has the lock of one
was lost, and stops the launch too (`REL17`).

`saves/` holds what belongs to this machine alone: checkpoints, snapshots and recordings, by their SHA-256. `objects/` holds what any
channel may serve. A name that is missing in `saves/` is never asked for over the network.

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

On ext4, btrfs, xfs, f2fs and tmpfs the stub waits for all files of a save at once, with `syncfs` on the root. That also
waits for what other programs wrote to the same file system. Since Linux 5.8 it reports a failed write. On any other file
system, and on Windows, each file is flushed by itself.

### Replacing the record

Steps 2 and 3 are those of the install record. [An entry of the index](#installed-worlds-and-replays) is replaced by moving new
copies into its place.

1. Take locks in order. Hold `open` shared ([channel §4](channel.md)), then `trial` if needed (nonblocking), then
   `lock` for a single change. Under `lock`, compare the record's number and digest with those of the copy used to prepare the
   change. On mismatch retry from the new record. Even first install checks absence under this lock.
2. Sync the copy relied on, since a writer killed before its flush can have left it in memory alone. Write the other
   in place (recreate an overlong damaged copy so nothing follows the digest) and sync it and its directory:
   now the change is made. Then write the copy relied on in the same way.
   Whatever cuts this short costs one of the two copies, and the one left is the old record or the new.
   Where neither copy is there yet, [move each into its place](channel.md#4-objects-ohash) whole, so that a first write that is cut
   short leaves none and not a damaged one.
3. If the sync of the first copy fails, its bytes can be read back and still not be on the disk. Write zeros over its tag and
   sync those, and the change is refused (`REL23`). If that fails too, nobody can say which record the next launch
   finds.
4. A reader takes no lock. If it finds neither copy whole, it looks once more under `lock`.
5. Retry held reads every 10 ms and writer lock contention every 1 ms, each up to 0.5 s. A writer timeout costs the
   write (`REL23`). Never bypass the lock on timeout. Release `lock` before waiting for a child.

Write in place so a full disk can still record a trial's end where overwrites need no new blocks.
For other files follow [object publication](channel.md#4-objects-ohash).
On Windows rename through the file's own handle opened with `FILE_FLAG_WRITE_THROUGH`
and flush it (`FileRenameInfo`).

### What the player is told, and the log

Give one message with the cause, remedy, log location and final diagnostic code.
Use stdout, falling back to a Windows message box or Linux stderr. The launcher
reports node and launcher failures. The selector reports its own failures and
crashes. Suppress trial messages while fallback remains possible.

Every process appends whole lines to `log.txt` in the store. On startup replace
`log-before.txt` with it if over 128 KiB. At 256 KiB log only the outcome.
Replace the store path with `<game>`. The log includes channel addresses,
world and save hashes and the graphics card.

### Installed worlds and replays

Before `run`, enter each new device family's
[identity](input.md#1-identities) into the index with the stub's root and maker zero. Look for it once more under `lock`, for two
copies of the game can start at once. A same-stub update enters the new families before it accepts the release, so that a full
disk cannot separate them. No identity is evicted.

A world that a [question started](input.md#a-question-that-starts-a-world) gets its entry with its first checkpoint, and
`host.forget` removes both copies of the entry and, once the disk has that, the saves that this process made. It boots with the world that it names as `maker`, under that one's
lock, and not beside a recording that is played for that one. Of more worlds than a node has places, 4,096, the last do not
start, and the log says which.

Hold `worlds/<WorldId>` for the process lifetime. Allow 0.5 s total for all worlds, skip those held elsewhere and
exit 3 if all are held. Other lock errors log a warning and the world runs. Retry a missing lock before each
automatic save. Until it succeeds, skip that save. Two copies at the same tick can produce the same snapshot
with different checkpoints, so neither can safely remove a cancelled save without the lock. Reread checkpoints after
acquiring the worlds so a previous process's final save reaches the boot record.

Attempt a device save once a minute. Capture between ticks. Saves leave recording hashes
unchanged. Replays get no periodic saves.

- Copy every world as of one instant, and then save the copies together. The ticks after that instant do not wait for the copying: before a tick changes a page of the [last completed state](plan.md#4-one-tick-in-order) that is not copied yet, it copies that page itself. No copy waits in a queue. A failed save is lost, play goes on, and it is said once until one succeeds (`REL35`, `REL23`).
- Write the snapshots, the checkpoints and both new copies of every entry beside their places, and wait once until the disk has them all. Then, under `lock`, move each entry in whose old one still holds what the new one continues, and wait once more. An entry that another process changed meanwhile goes through this again.
- After that second wait delete the saves that no entry names any more. If it fails, a power cut can bring an old entry back, so they stay.
- A quit withdraws a save that has not begun to move entries, and waits for one that has. Then it makes its own checkpoints.
- A kill while the entries move leaves worlds of different instants. The node finds that on [resume](input.md#4-lease-and-checkpoint).
- An arena with no room in the saves pool is saved only at a clean exit (`BUD04`). Other worlds are saved as usual.

Remove only saves of this process, and only once two newer checkpoints continue them and the synced record no longer
names them. Remove the checkpoint before its snapshot. A kill between steps leaves something unused, never
something missing. A held file waits for the next save.

On clean exit the node saves each ticked device world in the same way (`NOD18` if a checkpoint is not stored, `REL23` if
its entry is not changed). Nothing withdraws this save, and a checkpoint that no entry takes stays in the store. An entry
gets its three names together. Boot offers the newer and older names.

| Resumed from | newer, older, aside |
|---|---|
| newer | new, newer, aside |
| older, or genesis before the first save, the newer being refused at this boot | new, older, newer |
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
snapshot in the store. See [recording](input.md#2-tickinput) for
`--record` and [resume](input.md#4-lease-and-checkpoint) for switch handling.

Replay waits at a scheduled switch until preparation succeeds or fails.
Live play continues on the old plan if preparation misses the tick (`NOD15`).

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

Link production stubs with the owner's `src/stub/root.puck` (`puck-channel root`). `puck-channel release` refuses
the public test key anywhere in a stub (`REL22`) or a Windows stub lacking PE identity (`REL24`).
See [PE subsystems and identity](executables.md#3-pe32-windows).

1. For each parent fetch its Windows stub if listed (`REL26` on failure). Compare after matching version fields and
   removing the signature. `Pe.stamp` excludes only CheckSum, directory 4 and the complete certificate table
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
