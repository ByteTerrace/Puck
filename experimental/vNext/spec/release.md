# Release

[Canonical texts](../bootstrap/Formats/Release.cs) and [local records](../src/stub/records.puck)
share the [wire conventions](README.md#conventions) except where specified.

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
Unexpected syntax gives `REL01`, a missing line or final LF gives `REL02`, non-printable ASCII, blank lines or trailing spaces give `REL09`, and an unsupported scheme gives `REL18`. Write hashes as 64 lowercase hex
digits (`REL03`). Sizes count bytes. Sorted groups have unique keys (`REL06`). Write decimal numbers as `u64` values
without leading zeros, in 1 to 20 digits (`REL04`).

```
puck-release 1
channel <name>                    1 to 32 of [a-z0-9-] (REL05)
sequence <n>                      decimal without leading zeros, ≥ 1 (REL04)
parent <hash>                     64 zeros at sequence 1, else previous manifest hash (REL08)
stub <platform> <hash> <size>     zero or more platforms, sorted bytewise: linux, win (REL07)
node <platform> <hash> <size>     zero or more node plans, sorted bytewise
world <family> <hash> <size>      1..64-byte family, sorted
object <hash> <size>              deduplicated transitive closure of plans (excluding role lines/cert), sorted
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
platform `stub` line to equal `<digest>`), which writes the install record before the selector keeps `stubs/<hash>/`.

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

The index of worlds has an entry of 304 bytes for each world. It is kept twice as well, in
`<store>/index-a/<maker>/<WorldId>` and `<store>/index-b/<maker>/<WorldId>`. `<maker>` is the WorldId of the world whose
[question started it](input.md#a-question-that-starts-a-world), or 64 zeros for a world that runs by itself:

```
off    field
0      bytes[16] tag             "puck.indexed.v2", zero-padded
16     u64 number                1 more with each change
24     u32 asleep                1 if a question has to wake it (spec/input.md §5)
28     u32 moved                 1 if this change sent it to sleep or woke it
32     bytes[144] identity       what the WorldId is made of (spec/input.md §1)
176    D newer                   checkpoint it goes on from, or zero for genesis
208    D older                   checkpoint that newer continued, or zero
240    D aside                   one that was newer and was refused, or zero
272    D digest                  SHA-256 of every byte before it
```

A change of one world writes its entry and no other, and nothing limits how many there are. A launch reads the entries under
the 64 zeros and then those under each world that it runs, so a world whose maker does not run costs it nothing.
The entry of a world that is asleep lies in `asleep-a` and `asleep-b` instead, under the same names. A launch does not look
there. The node asks for the one entry when a question [wakes the world](input.md#a-world-for-each-key).
An entry whose identity gives another path counts as damaged.

All entries that one save changes are first in one file, `<store>/round`. [Moving it there](#installed-worlds-and-replays)
is the moment from which the save counts:

```
off    field
0      bytes[16] tag             "puck.round.v2", zero-padded
16     bytes[304] each           the new entry of a world, up to 4,096 of them; one whose newer is zero takes its world out
                                 of the index
...    D digest                  SHA-256 of every byte before it
```

What follows holds for the record and for every entry. Verify the trailing digest before interpreting any version. Choose the higher record number.
If equal numbers still disagree under lock, refuse both (`REL17`). A missing or damaged copy
leaves the other usable. Rewrite both on the next change. A failed size query, incomplete read
or intact unsupported version blocks launch even with a good second copy. That copy may be stale.
Preserve the version on write so the selector and rollback stub can read it.
With neither copy whole, stop (`REL17`) and identify the saves directory.
Install only with no whole record and empty `saves/`. An index without any world although `worlds/` has the lock of one
was lost, and stops the launch (`REL17` when `saves/` is non-empty).

`saves/` holds what belongs to this machine alone: checkpoints, snapshots and recordings, by their SHA-256. `objects/` holds what any
channel may serve. A name that is missing in `saves/` is never asked for over the network.

Any cleanup of `objects/` must hold `<store>/open` exclusively, and must keep each plan
that a save of the index names, awake or asleep, and each later plan that leads back to it by
[`before`](plan.md#6-migration-programs), with their layouts and images. Without them a world that wakes stays on its plan.
A channel does not know who sleeps on which plan, so it keeps every plan that it has ever served.

`w/<family>` names the family's last plan for `puckc run`, `compose` and `serve`.

### The disk

Test the store before sweeping or writing. Linux must sync the root directory.
Windows flushes renames through the file handle. While holding `open` exclusively,
both a shared and an exclusive request on separate handles must report contention.
On unsupported sync or locking, remove only the new lock file and empty directory
created by this launch. Linux `ENOLCK` can be temporary. Ordinary contention or
a full disk tells nothing about lock support.

On ext4, btrfs, xfs, f2fs and tmpfs the stub waits for all files of a save at once, with `syncfs` on the root. That also
waits for what other programs wrote to the same file system. Since Linux 5.8 it reports a failed write. On any other file
system, and on Windows, each file is flushed by itself.

### Replacing the record

Steps 2 and 3 are those of the install record. [An entry of the index](#installed-worlds-and-replays) has the file
`round` behind it, so both of its copies are written in place without a wait between them.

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
4. A reader takes no lock. If either copy is damaged, unreadable, in conflict or of another version, it looks once more under `lock`; when both are absent it returns missing without locking.
5. Retry held reads and writer lock contention every 1 ms, each up to 0.5 s. A writer timeout costs the
   write (`REL23`). Never bypass the lock on timeout. Release `lock` before waiting for a child.

Write in place so a full disk can still record a trial's end where overwrites need no new blocks.
For other files follow [object publication](channel.md#4-objects-ohash).
On Windows rename through the file's own handle opened with `FILE_FLAG_WRITE_THROUGH`
and flush it (`FileRenameInfo`).

### What the player is told, and the log

Report the cause, remedy, log path and final code once. Suppress trial
messages while fallback is possible. The selector reports its own failures.
The launcher reports its own and the node’s.

Every process appends whole lines to `log.txt` in the store. On startup replace
`log-before.txt` with it if over 128 KiB. At 256 KiB log only the outcome.
Replace the store path with `<game>`. The log includes world and save hashes and the graphics card.

### Installed worlds and replays

Under `lock`, recheck and add missing device families with the stub’s root
and zero maker before accepting a same-stub release. This prevents concurrent
starts and full disks from separating the release from its [identities](input.md#1-identities).
Never evict a device identity.

A [child](input.md#a-question-that-starts-a-world) joins the index on its
first checkpoint and boots under its maker’s lock. Skip it during maker
replay. It leaves with the save in which its maker no longer waits for it,
and this process’s saves of it go then.

Hold `worlds/<WorldId>` for the process lifetime. Allow 0.5 s total for all worlds, skip those held elsewhere and
exit 3 if all are held. Other lock errors log a warning and the world runs. Retry a missing lock before each
automatic save. Until it succeeds, skip that save. Two copies at the same tick can produce the same snapshot
with different checkpoints, so neither can safely remove a cancelled save without the lock. Reread checkpoints after
acquiring the worlds so a previous process's final save reaches the boot record.

Attempt periodic saves once a minute for device worlds. Capture one instant
across worlds. The first tick to modify an uncopied page must copy it first.

1. End the last save, as a launch does (below). A `round` that this process
   wrote and ended stays, for the next one takes its place.
2. Store the snapshots and checkpoints in `saves/` and write the new `round` in `tmp/`.
   Wait once until all are on the disk, and with them the entries of the last save.
3. Under `lock`, compare each entry with the one that the new one follows. If
   another process changed one, begin again. Otherwise move `round` into its
   place and wait for that. Now the save counts, for all its worlds.
4. Write both copies of each entry, or remove those of a world that leaves. If the entry
   has `moved`, remove the two in the other place after that.
5. Delete the saves that no entry names. If the wait of step 3 failed, leave the
   index as it is and keep them, since a power cut can bring the save before back.

A launch ends the last save before it reads the index, and so does the last save
of a run. Under `lock`, put `round` on the disk, write each entry again that has no
higher number in the index, wait, and delete `round`. A kill or a power cut at any
point leaves all worlds at one save, and whoever comes next goes on from there.
If `round` itself is damaged, as on a disk that reports a write too early, log it
(`REL17`), delete it, and go on with the entries that the index has.

If one world cannot be saved, no world of that save is. A world whose entry another
process took (`REL34`) drops out alone. A world without its lock fails a periodic save, and in the last save writes its checkpoint and entry without deleting older files.
A failure leaves play running. Warn once until success. An arena that exceeds
the saves pool waits for clean exit. Quit withdraws a save before step 3,
finishes one that is in it, and checkpoints afresh.

Remove only saves of this process, and only once two newer checkpoints continue them and the synced record no longer
names them. The saves of a world that was asleep count as this process's, because no other had them
to go on from. Remove the checkpoint before its snapshot. A kill between steps leaves something unused, never
something missing. A held file waits for the next save.

On clean exit the node saves each ticked device world in the same way (`NOD18` if a checkpoint is not stored, `REL23` if
the index is not changed). Nothing withdraws this save, and a checkpoint that no entry takes stays in the store. An entry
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

A [replay](input.md#2-tickinput) uses the recording’s identity and commands.
It takes no world lock, records nothing and creates no periodic saves.
Check the federation, plans and any starting checkpoint and snapshot before
launch. Allow up to 16 families and 16 switches per family at strictly
increasing positive ticks. See [resume](input.md#4-lease-and-checkpoint).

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
   removing the signature ([executables §3](executables.md#3-pe32-windows)). Reuse identical parent bytes to avoid restarting every player. A signing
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
A signed Windows program accepts only a successor with exactly its own offline `WinVerifyTrust` status, without querying
revocation. Failure (`REL27`) leaves the install unchanged. Unsigned programs and Linux skip this check.
