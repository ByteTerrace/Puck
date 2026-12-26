# Release

A release is a signed **manifest** that names the exact programs, plans and
other objects to distribute. The [channel](channel.md) publishes the newest
manifest as its **head**. Installing a release and switching a running
world to a new plan are separate operations.

| Component | Responsibility |
|---|---|
| Publisher | [Assemble and sign a manifest](#1-the-manifest) with a [certified key](#2-the-signer-certificate). |
| Selector | [Choose a launcher](#selection-and-trial) and recover if a new one fails. |
| Stub (launcher) | [Verify the head](#3-accepting-a-head), prepare files and start the node. |
| Node | Run the worlds and signal when a trial is ready for promotion. |

[Canonical text records](../src/stub/release.puck) and
[local binary records](../src/stub/installs.puck) follow the
[shared encoding conventions](README.md#conventions) except where specified.

## 0. Signatures and names

The root, publishers and nodes use separate keys under
`ecdsa-p384-sha384` (P-384 with SHA-384). A digest identifies bytes. A
signature lets a reader verify who authorized those bytes. The distinction
matters when a publisher renews a certificate for the same key. The key's
name stays the same, but the manifest must identify the certificate used.

| Value | Encoding or computation |
|---|---|
| Coordinate or scalar | Unsigned 48-byte big-endian integer, including leading zeros |
| Private key file | The local scalar |
| Public key | Uncompressed SEC1 point `04 ‖ X ‖ Y`, 97 bytes (`REL21`) |
| Key name (owner, `NodeId`, lease signer) | SHA-256 of the 97 public key bytes |
| `signer` in a manifest or build association | SHA-256 of the entire signed certificate text |
| Signature | IEEE P1363 `r ‖ s`, 96 bytes or 192 lowercase hexadecimal digits in text |

For subgroup order `n`, require `1 ≤ r, s < n` (`REL20`). Signers write
`min(s, n − s)`. Readers reject the larger form, called **high S**, before
verifying the signature (`REL19`). The digest includes the signature.
Accepting both forms would give one head two names and could break the
next manifest's parent link.

## 1. The manifest

The following grammar lists the lines in wire order. Angle brackets mark
placeholders. The annotations in the right column aren't part of the file.
The **closure** of a set of plans includes every object they depend on,
including dependencies reached through other objects.

Use printable ASCII, one space between fields and LF after every line.
Reject unexpected syntax (`REL01`), a missing line or final LF (`REL02`),
blank lines, trailing spaces or nonprintable text (`REL09`) and unknown
schemes (`REL18`). Write [digests](README.md#conventions) in lowercase
(`REL03`) and `u64` values in decimal without leading zeros (`REL04`).
Sizes count bytes. Sorted groups have unique keys (`REL06`).

```
puck-release 1
channel <name>                    1 to 32 of [a-z0-9-] (REL05)
sequence <n>                      ≥ 1 (REL08)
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

The root public key is compiled into the stub. For the first install,
obtain the expected stub digest independently of the channel. This
**pin** identifies the program trusted to check the first manifest.

Run `selector install <store> <server> <channel> <digest>`. The selector
downloads the stub, checks its SHA-256 against the pin and runs it once.
The stub requires the manifest's `stub` line for this platform to match
the pin. On acceptance, the stub writes the install record before the
selector keeps the program in `stubs/<hash>/`.

## 3. Accepting a head

The [stub](../src/stub/heads.puck) checks a new head before launch. A
manifest's **parent** names the previous manifest by its digest, including
its signature. Following those links lets a player skip releases without
losing the connection to a release it already verified.

1. Parse the canonical manifest and match the requested channel (`REL31`). A key can sign for several channels.
   On first install also match the pinned stub before fetching dependencies.
2. Fetch the certificate by hash. Check its root, channel list and `now ≤ not-after` (`REL11`–`REL13`), then verify
   the certificate under that root and the manifest under the certified key (`REL14`).
3. Check the history unless this is the first install. Use `tried` if
   present. Otherwise use `manifest` and `sequence`. The same manifest
   name requires no update. A different head must advance the sequence
   (`REL16`).
   - For the next sequence number, require the recorded name as parent.
   - Across a gap, follow parent digests back to the recorded name.
     Parse each intervening manifest and require its sequence number to
     exceed the recorded one. Limit the walk to 65,536 iterations
     (`REL15` on failure). The head's signature covers this chain. Skip
     the intervening signer checks because a certificate may have
     expired since it was used.
4. Fetch every `object` and `world` and this platform's `stub` and `node`. Check each hash and exact size (`PKM20`)
   before mapping. Store the verified head and publish it atomically as active or on trial (§4).

Publishing alone cannot [switch a running world](input.md#6-prepare-switch-and-report).

## 4. The install record and the selector

The **install record** selects programs for the whole installation. Each
**index entry** tracks the checkpoints of one world. A **round** groups
changes to multiple entries so that recovery can finish an interrupted
save. Offsets and lengths below count bytes from the start of each record.

### Install record

Each [store](../src/stub/README.md#limits-across-interfaces) holds a
344-byte record in both `install-a` and `install-b`.

```
off    field
0      bytes[16] tag             "puck.install.v3", zero-padded; a later version changes the number after the v
16     u64 number                increments on change, saturating at u64 maximum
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

The active program continues to use `manifest` while a trial runs against
`tried`. If the trial fails, `tried` still identifies the newest verified
head. This distinction prevents the next launch from retrying the same
failed release.

### World index

Each world has a 304-byte entry in `index-a/<maker>/<WorldId>` and
`index-b/<maker>/<WorldId>`. Use the [maker's ID](input.md#1-identities)
or 64 zeros for a standalone world.

```
off    field
0      bytes[16] tag             "puck.indexed.v2", zero-padded
16     u64 number                increments on change, saturating at u64 maximum
24     u32 asleep                1 if a question has to wake it (spec/input.md §5)
28     u32 moved                 1 if this change sent it to sleep or woke it
32     bytes[144] identity       what the WorldId is made of (spec/input.md §1)
176    D newer                   checkpoint it goes on from, or zero for genesis
208    D older                   checkpoint that newer continued, or zero
240    D aside                   one that was newer and was refused, or zero
272    D digest                  SHA-256 of every byte before it
```

At launch, read standalone entries first. For each running maker, read
the entries for the worlds it started. Sleeping worlds use `asleep-a`
and `asleep-b` instead. Look up a sleeping world individually
[when it wakes](input.md#a-world-for-each-key). Treat a mismatch between
the path and either the identity or the sleep flag as damage.

The file `<store>/data` lists up to 16 [data inputs](lang.md#data).
Each line contains the name, a space and the digest of the object
containing the bytes.

### Save round

Publishing `<store>/round` [commits all changes in a save](#installed-worlds-and-replays).

```
off    field
0      bytes[16] tag             "puck.round.v2", zero-padded
16     bytes[304] each           the new entry of a world, up to 4,096 of them; one whose newer is zero takes its world out
                                 of the index
...    D digest                  SHA-256 of every byte before it
```

### Choosing a copy

For both records and entries, verify the digest before reading the version.
Prefer the higher record number. A missing or damaged copy leaves the
other usable. Conflicting copies at the same number, an unreadable copy
or an intact unsupported version block launch if confirmed under lock.
The readable copy may be stale. Preserve the version for rollback.

With neither copy whole, stop (`REL17`) and identify the saves directory.
Install only with no whole record and empty `saves/`. An empty index
beside existing world locks also stops launch because the index was lost.

### Retaining and repairing objects

Keep checkpoints, snapshots and recordings under `saves/` by SHA-256.
Never request missing saves over the network. Channels can serve `objects/`.

Hold `<store>/open` exclusively during object cleanup. Keep each indexed
save's plan, including those of sleeping worlds, and all later plans that
lead back to it through [`before`](plan.md#6-migration-programs). Keep
their layouts and images too. A channel cannot know which plans sleeping
worlds need, so it retains every plan it has served.

`w/<family>` names the family's last plan for `puckc run`, `compose` and `serve`.

At launch, `puckc run` reads every object in its build and replaces
damaged objects. If a saved plan needs a missing or damaged file, the
command identifies the file and [rebuilds the plan](../src/puckc/running.puck)
from source. Recovery requires the rebuilt plan to match the saved plan.

### Storage and locking requirements

Test the store before sweeping or writing. Linux must sync the root directory.
A launch that may create the store also tries to sync the directory above it.
Windows flushes renames through the file handle. While holding `open` exclusively,
both a shared and an exclusive request on separate handles must report contention.
On unsupported sync or locking, remove only the new lock file and empty directory
created by this launch. Linux `ENOLCK` can be temporary. Ordinary contention or
a full disk tells nothing about lock support.

A successful write can leave bytes in the operating system's cache.
A **sync** asks the system to make the change durable. Syncing a file
and syncing its name in a directory are separate operations on Linux.

On Linux a save [starts writing each file](../src/stub/cas.puck) as soon
as its bytes are ready. Before a step depends on those files, sync the
files as a group, then their directories. This overlaps writes without
waiting for unrelated programs' writes as `syncfs` would. Windows flushes
each file individually.

### Replacing the record

Index entries have [`round`](#installed-worlds-and-replays) for recovery.
The install record relies on the following write order instead.

1. Acquire locks in order. Take a shared lock on
   [`open`](channel.md#publishing-files-to-the-local-store), then acquire
   `trial` without blocking if needed, then take `lock` for one change.
   Under `lock`, confirm that the record is still absent or that both
   its number and digest still match. Retry if another writer changed it.
2. For the first write, [rename complete copies](channel.md#publishing-files-to-the-local-store)
   into place. For an update, sync the copy you plan to keep before
   overwriting the other. If a previous writer stopped abruptly, the
   only valid copy may still be in the operating system's cache.
3. Write the other copy in place, recreating an overlong file. Sync it and
   its directory to commit the change. On success update the original likewise.
   In-place writes can succeed on a full disk if overwrites need no new blocks.
4. If the first sync after writing fails, zero the new tag and sync again
   to refuse the change (`REL23`). If that fails too, the outcome is unknown.
   Reading the bytes back cannot establish durability.

[Readers](../src/stub/installs.puck) first try without `lock`. Accept a
usable result or absence immediately. Retry other outcomes under `lock`.
Retry held reads and writer contention every millisecond for up to 0.5 s.
Refuse a timed-out write (`REL23`). Release `lock` before waiting for a child.

On Windows rename through the file's own handle opened with
`FILE_FLAG_WRITE_THROUGH` and flush it (`FileRenameInfo`).

### Player messages and log rotation

Report the cause, remedy, log path and final code once. Suppress trial
messages while fallback is possible. The selector reports its own failures.
The launcher reports its own and the node’s.

Every process appends complete lines to `log.txt` in the store. At startup,
if the file exceeds 128 KiB, rotate it to `log-before.txt`, replacing the
previous log. At 256 KiB, log only the outcome. Include the graphics card
and the world and save hashes. Replace the store path with `<game>`.

### Installed worlds and replays

Under `lock`, recheck and add missing device families with the stub’s root
and zero maker before accepting a same-stub release. This prevents concurrent
starts and full disks from separating the release from its [identities](input.md#1-identities).
Never evict a device identity.

A [child](input.md#a-question-that-starts-a-world) boots under its maker’s
lock. Skip it during maker replay.

Hold `worlds/<WorldId>` for the process lifetime. Allow 0.5 s total, skip
worlds held elsewhere and exit 3 if all are held. Log other lock errors
and continue play. Retry missing locks before automatic saves. Without
a lock another process can share a [snapshot](input.md#4-lease-and-checkpoint),
so deletion is unsafe. Reread checkpoints after locking to pick up the
previous process's final save.

#### Periodic saves

Attempt a save once a minute for device worlds. Capture one instant across
worlds. Ticks can continue during the copy. If a tick would modify a page
that the save hasn't copied yet, it must first copy the old contents.
This **copy-on-write** rule keeps later changes out of the snapshot.

1. [Finish the previous round](../src/stub/installs.puck) under `lock`.
   A round already applied by this process can stay until replaced.
2. Write snapshots and checkpoints to `saves/` and draft `round` in `tmp/`.
   Sync them together with the preceding index changes.
   Before that, [sync the objects](../src/stub/cas.puck) that this process
   opened and has not synced yet, since `puckc run` writes plans without waiting.
   Every running world uses only objects opened by this process. Syncing
   them first ensures that the plans needed by the new saves are durable.
3. Under `lock`, recheck the predecessor of each entry. Retry on change.
   Rename `round` into place and sync it. If durability is uncertain,
   leave the index untouched and keep both saves.
4. Write both copies of each entry or remove departing worlds. Sync the
   names of folders made for them up to the store. For `moved`
   entries, remove the old pair only after writing the new pair.
5. Reclaim eligible saves as described below.

#### Recovery and cleanup

Before reading the index at launch and after the final save, finish
`round` under `lock`. Before replay, sync `round` and its rename.
Replay each entry unless the index has a higher number. Sync the index,
then remove `round`. If `round` itself is damaged, log `REL17`, discard
it and use the surviving index entries.
They may describe different instants.

A failed save leaves play running. Warn once until success. The save
commits as a unit, excluding displaced worlds (`REL34`). A missing world
lock prevents periodic saving. At exit it prevents deletion only.
An arena larger than the saves pool also waits for exit.

Delete only this process's saves after two newer checkpoints continue
them and the synced index no longer names them. Include saves inherited
on waking a sleeping world. Delete the checkpoint before its snapshot
so interruption leaves only unused files. Retry held files on the next save.

#### Shutdown and checkpoint selection

Quit withdraws a periodic save before step 3 or finishes one already
committing. Then checkpoint each ticked device world again. This final
save cannot be withdrawn. Report `NOD18` for checkpoint failure and
`REL23` for index failure. Keep unindexed final checkpoints in the store.
Boot offers `newer` and `older`.

In the table, `new` is the checkpoint just written. The other names refer
to the index before the change. An entry in `aside` preserves a checkpoint
that this boot rejected.

| Resumed from | Resulting `newer`, `older`, `aside` |
|---|---|
| newer | new, newer, aside |
| `older` or, if there was only one save, genesis, after rejecting `newer` at this boot | new, older, newer |
| `older`, producing the same digest as the damaged `newer` | unchanged because writing the same bytes repaired the object |
| genesis, all three zero | new |
| anything else | unchanged (`REL34`), with the new checkpoint only in the store |

A child of the same parent that another copy wrote was not refused at this boot and keeps its place (`REL34`).
Recheck and log a displaced aside, leaving its objects in the store.

#### Replay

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

A trial is a launch of a candidate stub before it becomes the default.
The selector records an attempt before handing control to the candidate.
If the process stops unexpectedly, the next selector can tell how far
the launch progressed.

#### Choose the program

After downloading, recheck `active`, `manifest`, `trial` and `tried` to
respect any intervening update. If the selection (`--selected`) changed
or the stub staged a new program, return 2 to restart selection. Limit
selection to 16 rounds.

Hold `trial` while testing a stub. Other selectors run `active`. An
updater holding this lock can supersede a trial that hasn't started.
The trial runs its own `tried` release without checking for a new head.

#### Track attempts

| Event | Action |
|---|---|
| First trial | Verify or repair the program, record 1 attempt and launch with `--trial`. If placement or marking fails, run `active`. |
| Stub entry | The stub tries to set the attempt count to 2. |
| Next launch finds 1 | Permit one retry. Record 2 before launching. |
| Exit 3 or OS launch failure | Reset the count to 0. On Linux a close-on-exec pipe distinguishes an exec failure from a program returning 127. |
| Trial ends without promotion or next launch finds 2 | Clear the trial and attempt count and run `active`. Keep `tried` as the last verified head to prevent repeated trials of failed releases. |

#### Promote a trial

The node calls `host.ready` after each boot world has completed a tick.
Exclude a world if all its available saves are missing or fail a checkpoint
or snapshot hash check. If all worlds are lost, wait five seconds after
the final verdict. A held file or an intact save that fails validation
still counts against the trial.

The promoter retries after 0.5 seconds, doubling the delay up to eight
seconds, and makes one final attempt on exit. Promotion moves `active` to
`previous`, `trial` to `active` and the name and number of `tried` to
`manifest` and `sequence`. It clears `tried`, `trial` and the attempt count.

## 5. The stub's own update and Windows signing

Windows signing covers the executable. The publisher's manifest signature
covers the release, including the digest of that final executable. The order
matters because adding a signature changes the file's digest.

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
4. Compute the [plan closure](../src/channel/channel.puck), sign the manifest and publish it. Repeat on a new parent.
   Releases carry no selector. Sign it separately with `puck-channel sign program`.

At first install the selector checks the incoming stub, and before staging the running stub checks its successor.
A signed Windows program accepts only a successor with exactly its own offline `WinVerifyTrust` status, without querying
revocation. Failure (`REL27`) leaves the install unchanged. Unsigned programs and Linux skip this check.
