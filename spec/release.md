# Release

[Canonical texts](../src/host/release.puck) and [local records](../src/host/installs.puck)
share the [wire conventions](README.md#conventions) except where specified.

## 0. Signatures and names

The root, publishers and nodes use separate keys under `ecdsa-p384-sha384` (P-384 with SHA-384).
- A public key is a 97-byte uncompressed SEC1 point `04 ‖ X ‖ Y` (`REL21`); private files store the local 48-byte
  scalar. A key's name (owner, `NodeId`, lease signer) is the SHA-256 of those 97 bytes, while `signer` in a manifest or
  build association is the SHA-256 of the entire signed certificate text.
- Coordinates and scalars occupy 48 unsigned big-endian bytes each, including leading zeros. A signature is IEEE P1363
  `r ‖ s` (96 bytes, 192 lowercase hex digits in text). For subgroup order `n`, require `1 ≤ r, s < n` (`REL20`).
  Signers write `min(s, n − s)`. Readers reject high S before verifying (`REL19`). Names hash the signature too,
  so accepting both forms would give a head two names and break the next parent link.

## 1. The manifest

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
host <platform> <hash> <size>     zero or more platforms, sorted bytewise: linux, win (REL07)
node <platform> <hash> <size>     zero or more node plans, sorted bytewise
world <family> <hash> <size>      1..64-byte family, sorted
code <processor> <plan> <hash> <size>   the code table of a node or a world of this release, sorted by processor and plan (REL06)
object <for> <hash> <size>        what the plans and the code tables name, sorted by <for> and hash
signer <hash>                     signer certificate hash (§2)
signature ecdsa-p384-sha384 <192 hex>   over every byte through signer's trailing LF
```

The manifest leaves out the plans that a plan leads back to through [`before`](plan.md#7-migration-programs), which a
node fetches on demand when a save has to pass them.

`<processor>` is `x86-64`, `arm64` or `web` (`REL07`). `<for>` is one of these for what only the code for it takes, such as
an image or a frame program, and `all` for the layouts, which every machine takes. A `code` line is refused if its plan is
in no `node` or `world` line, and an object if it is in a line before (`REL06`). A processor that has no line for a plan
cannot run it: the publisher refuses a release in which one that has any lacks one for a world (`REL32`).

So the signature covers all that runs. It names each plan and each code table, a code table names its images, and an image
is verified by its name before it is mapped.

### The compiler list

[`puckc-release.txt`](../tools/release/compilerreleases.puck) uses the text, number, channel, SHA-256 and ordering
rules above. Its own title keeps an installer from reading a game manifest. The version is that of the landing: three numbers with
dots between them, such as `0.0.1`, in the order of their first difference, and never `0.0.0`.
The owner can skip landings, so there is no parent chain. Files replace plans, code tables and objects because
the installer needs exact paths and bytes. The machine names include the architecture.

```
puckc-release 1
channel <name>
version <v>
file <group> <path> <hash> <size>
signer <hash>
signature ecdsa-p384-sha384 <192 hex>
```

Repeat `file` in strictly increasing byte order of (group, path). All four groups are required.

| Group | Files |
|---|---|
| `all` | Shared installed files, including the standard library. The first component cannot be `puckc` or `puckc.exe` in any ASCII case. |
| `download` | Exactly `puck.vsix`, `puckc-<v>-linux-x64.tar`, `puckc-<v>-win-x64.tar`, in that order. |
| `linux-x64` | Only `puckc`. |
| `win-x64` | Only `puckc.exe`. |

The list is at most 1 MiB. Each download and each installation (`all` plus one executable) is at most 1 GiB.
Only shared files may be empty and together they must have at least one byte. Paths are at most 88 printable
ASCII bytes without spaces. Separate nonempty Windows filenames with `/`. No dot components, devices,
trailing dots or characters in `<>:"\|?*`. Installed paths are relative to `puckc-<n>/` in the tar.

Both final lines are absent today. An unsigned list relies on the repository and HTTPS for authenticity.
A digest catches corruption and mixed releases. Whoever can replace the list can replace the digests too.
With signing, use §0 including low S and the same signed byte range as above. For this one publisher,
`signer` identifies the pinned public key by its §0 name, without a certificate. Refuse signed lists without
verification and refuse unsigned ones once a key is required. To introduce signing without stranding older installs,
ship the pinned key in one release that verifies signatures when present before signing later releases and refusing
unsigned ones.

Fetch the list from the repository's latest release over HTTPS. Require the expected channel (`preview`),
and a sequence greater than the last installed one to update. Fetch the chosen download from tag `puckc-<n>`,
limit its size and verify it before opening it. Extract into an empty private folder. Refuse links, special
files, duplicate or aliasing paths and anything outside the named tree. Verify every installed file by exact
name, size and hash, refuse extras, then activate the installation and remember its sequence together.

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

The root public key is compiled into the host. `launcher install <store> <server> <channel> <digest>` fetches the
out-of-band pinned host `<digest>`, checks its SHA-256, and runs it once to accept the channel's head (requiring its
platform `host` line to equal `<digest>`), which writes the install record before the launcher keeps `hosts/<hash>/`.
It fetches and places no program of more than 256 MiB.

## 3. Accepting a head

The [host](../src/host/heads.puck) checks a new head before launch.

1. Parse the canonical manifest and match the requested channel (`REL31`). A key can sign for several channels.
   On first install also match the pinned host before fetching dependencies.
2. Fetch the certificate by hash. Check its root, channel list and `now ≤ not-after` (`REL11`–`REL13`), then verify
   the certificate under that root and the manifest under the certified key (`REL14`).
3. First install needs no history. Otherwise start from `tried` if present, else `manifest` and `sequence`.
   The same name needs no update. Any other head must advance the sequence (`REL16`). For a one-step advance
   require the recorded name as parent. Across a gap walk back by hash to that name, parsing each intervening
   manifest and requiring its sequence above the recorded one (65,536 iterations, `REL15` on failure). The head's
   signature covers them by that chain. Do not check their signers: a certificate may have expired since it was used.
4. Fetch every `world`, this platform's `host` and `node`, the `code` for this processor, and each `object` for it or for
   `all`. What is for another processor is never fetched. Check each hash and exact size (`PKM20`) before mapping. Store the verified head and publish it atomically as active or on trial (§4).

Publishing alone cannot [switch a running world](input.md#6-prepare-switch-and-report).

## 4. The install record and the launcher

Each [store](../src/host/README.md#limits-across-interfaces) holds a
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
152    D active                  the selected host
184    D previous                zero if none
216    D trial                   zero if none
248    D manifest                verified release paired with active
280    D tried                   release paired with trial or with a rolled-back trial; zero if none
312    D digest                  SHA-256 of every byte before it
```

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

Launch reads standalone entries and follows only the makers it runs.
Sleeping entries use `asleep-a` and `asleep-b` instead. Look them up
individually [on wake](input.md#a-world-for-each-key). Treat an identity
or sleep flag inconsistent with its path as damage.

### Which plans a machine takes

A plan is code, and a save, a replay, a switch or a question can name any. That an object lies in the store says nothing
of who made it. So a plan is taken only if it is the one of the release that runs for its family, or if that one leads
back to it by `before`. That is asked before anything of the plan is opened or fetched, and [one
function](../src/host/codes.puck) answers it for the host itself and for the node (`host.code`).

The [code tables](plan.md#the-code-table) show it. The signed manifest names the table of its plan for this processor, and
each table names its plan and the table `before` it. The host goes back from one to the next until a table names the
plan, and fetches those that it lacks, as for a release that this machine skipped. So all that it opens on the way was
signed, and a save of another machine needs no more than the release.

| Who names a plan | Asked by | If the release does not go back to it |
|---|---|---|
| a checkpoint, on launch or on waking | the node | `NOD37`: the world does not start from it, and its saves stay |
| the rules of a replay | the host | the replay plays with the plan of the release, and the host says why |
| `--switch` and `--from` | the host, then the node | the launch is refused |
| a question that starts a world | the node | `NOD37`: the question waits |
| the next plan of the node | the host | the launch ends (`PKM20`) |

If a table on the way cannot be had, nobody knows, and the plan is not taken either. A world then waits as for a file.
A save of a release that comes after the one that runs is refused too, as after a trial that did not hold. The world goes
on from its [older save](#installed-worlds-and-replays), or waits for that release if it has none.

**`--follow` is the one exception.** Whoever works on worlds has plans that nobody signed. `puckc run` passes it, and the
host then takes each plan for which `puckc` left `code/<processor>/<plan digest>` in the store. The host refuses
it (exit 1) where the install record or the command line has a server, and beside `--selected`. A first install always
records a server, and the [launcher](#selection-and-trial) always passes `--selected` and never `--follow`. So no
installed program can be started that way.

A store can lead from one name to another by a file that has a digest in lowercase hex and LF:

| File | Leads to | Written by |
|---|---|---|
| `rules/<rules>` | the newest plan of this store with these [rules](plan.md#the-rules), for a replay. Only a hint: the plan is asked for like any other. | the host for its release, and `puckc` |
| `code/<processor>/<plan digest>` | the code table of that plan, for `--follow` alone | `puckc` |

The file `<store>/data` says what [data](lang.md#data) the worlds are given: a line for each, at most 16, with its
name, a blank and the digest of the object that has the bytes, or nothing behind the blank if it has none.

Publishing `<store>/round` [commits all changes in a save](#installed-worlds-and-replays).

```
off    field
0      bytes[16] tag             "puck.round.v2", zero-padded
16     bytes[304] each           the new entry of a world, up to 4,096 of them; one whose newer is zero takes its world out
                                 of the index
...    D digest                  SHA-256 of every byte before it
```

For both records and entries, verify the digest before reading the version.
Prefer the higher record number. A missing or damaged copy leaves the
other usable. Conflicting copies at the same number, an unreadable copy
or an intact unsupported version block launch if confirmed under lock.
The readable copy may be stale. Preserve the version for rollback.

With neither copy whole, stop (`REL17`) and identify the saves directory.
Install only with no whole record and empty `saves/`. An empty index
beside existing world locks also stops launch because the index was lost.

Keep checkpoints, snapshots and replays under `saves/` by SHA-256.
Never request missing saves over the network. Channels can serve `objects/`.

A store can also have `console`, which says where an open [console](console.md#5-the-endpoint) is, `sources` with the paths that
`puckc run` was given, and the pictures in `captures/`. Nothing starts from them, and all can go once the worlds have ended.

Hold `<store>/open` exclusively during object cleanup. Keep each indexed
save's plan, including those of sleeping worlds, and all later plans that
lead back to it through [`before`](plan.md#7-migration-programs). Keep
their layouts, code tables and images too. A channel cannot know which plans sleeping
worlds need, so it retains every plan it has served.

`w/<family>` names the family's last plan for `puckc run` and `compose`.

At launch `puckc run` reads every object of its build and replaces damaged ones.
If a file that a save's plan needs is missing or damaged, it names that file and
makes the plan again from the sources. It refuses
only if they give another plan.

### The disk

Test the store before sweeping or writing. Linux must sync the root directory.
A launch that may create the store also tries to sync the directory above it.
Windows flushes renames through the file handle. While holding `open` exclusively,
both a shared and an exclusive request on separate handles must report contention.
On unsupported sync or locking, remove only the new lock file and empty directory
created by this launch. Linux `ENOLCK` can be temporary. Ordinary contention or
a full disk tells nothing about lock support.

On Linux a save [begins to write each file](../src/host/store/durablefiles.puck) as soon as it
has its bytes, and syncs all files and then their directories before the next
step that relies on them. So it waits for few flushes, and not for what other
programs write, as `syncfs` would. Windows flushes each file by itself.

### Replacing the record

Index entries have [`round`](#installed-worlds-and-replays) for recovery.
The install record relies on the following write order instead.

1. Hold [`open`](channel.md#4-objects-ohash) shared, then `trial` if needed
   (nonblocking), then `lock` for one change. Recheck absence or compare
   both number and digest under `lock`. Retry on change.
2. For a first write, [rename whole copies](channel.md#4-objects-ohash)
   into place. Otherwise sync the copy relied on before overwriting the
   other. A killed writer may have left the only good copy in memory.
3. Write the other copy in place, recreating an overlong file. Sync it and
   its directory to commit the change. On success update the original likewise.
   In-place writes can succeed on a full disk if overwrites need no new blocks.
4. If the first sync after writing fails, zero the new tag and sync again
   to refuse the change (`REL23`). If that fails too, the outcome is unknown.
   Reading the bytes back cannot establish durability.

[Readers](../src/host/installs.puck) first try without `lock`. Accept a
usable result or absence immediately. Retry other outcomes under `lock`.
Retry held reads and writer contention every millisecond for up to 0.5 s.
Refuse a timed-out write (`REL23`). Release `lock` before waiting for a child.

On Windows rename through the file's own handle opened with
`FILE_FLAG_WRITE_THROUGH` and flush it (`FileRenameInfo`).

### What the player is told, and the log

Report the cause, remedy, log path and final code once. Suppress trial
messages while fallback is possible. The launcher reports its own failures.
The host reports its own and the node’s.

Every process appends whole lines to `log.txt` in the store. On startup replace
`log-before.txt` with it if over 128 KiB. At 256 KiB log only the outcome, and say once that the log is full.
`records.txt` beside it holds [what a program reads of a run](input.md#11-what-a-run-says-as-data), has no such limit
and is put aside in the same way.
Once the [console](console.md) is open they also go to standard error in the place of standard output.
Replace the store path with `<game>`. The log includes world and save hashes and the graphics card.

### Installed worlds and replays

Under `lock`, recheck and add missing device families with the host’s root
and zero maker before accepting a same-host release. This prevents concurrent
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

Attempt periodic saves once a minute for device worlds. Capture one instant
across worlds. The first tick to modify an uncopied page must copy it first.

1. [Finish the previous round](../src/host/installs.puck) under `lock`.
   A round already applied by this process can stay until replaced.
2. Write snapshots and checkpoints to `saves/` and draft `round` in `tmp/`.
   Sync them together with the preceding index changes.
   Before that, [sync the objects](../src/host/store/contentstore.puck) that this process
   opened and has not synced yet, since `puckc run` writes plans without waiting.
   A world runs from no others, so every indexed save can be loaded.
3. Under `lock`, recheck the predecessor of each entry. Retry on change.
   Rename `round` into place and sync it. If durability is uncertain,
   leave the index untouched and keep both saves.
4. Write both copies of each entry or remove departing worlds. Sync the
   names of folders made for them up to the store. For `moved`
   entries, remove the old pair only after writing the new pair.
5. Reclaim eligible saves as described below.

A path in a store can be longer than the 259 characters that Windows takes as they stand: the host and `puckc` then
open it in its extended form, `\\?\`, so a store lies as deep as its folder does.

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
them and the `round` that takes them out of the index is synced. The index
itself can follow later, as each start finishes the round first. Include saves inherited
on waking a sleeping world. Delete the checkpoint before its snapshot
so interruption leaves only unused files. Retry held files on the next save.

Quit withdraws a periodic save before step 3 or finishes one already
committing. Then checkpoint each ticked device world again. This final
save cannot be withdrawn. Report `NOD18` for checkpoint failure and
`REL23` for index failure. Keep unindexed final checkpoints in the store.
Boot offers `newer` and `older`.

| Resumed from | newer, older, aside |
|---|---|
| newer | new, newer, aside |
| older, or genesis before the first save, the newer being refused at this boot | new, older, newer |
| older, arriving again at the damaged newer | unchanged: storing it mended it |
| genesis, all three zero | new |
| anything else | unchanged (`REL34`), with the new checkpoint only in the store |

A child of the same parent that another copy wrote was not refused at this boot and keeps its place (`REL34`).
Recheck and log a displaced aside, leaving its objects in the store.

A launch with a [replay](input.md#10-replays) takes no world lock and has no entry in the index. A text is the only
replay of a launch. It has each world of the release, with its seed: those that it names begin by themselves, and the
others when a world asks for one. One in bytes runs its world and no other of the release, with the identity of that
world and what it was given. `--replay` takes a file, or the digest of a replay in `saves/`.

- **Who watches it** finds his store as it was, but for the log. Check, and write nothing: the node reads the replay from
  the memory of the host, which refuses each save (`host.save`), keeps nothing (`host.store` gives the digest
  alone) and finds no world of the index (`host.recall`). So this holds for each world, also for one that a question
  starts, and after a crash nothing is left to be removed. `--record` does not go with it.
- **An author** (`--follow`) has a text play the worlds of the index, which have to begin with it. The last checkpoint of
  one in bytes stays in the store without an entry.

Check the federation, plans and any starting checkpoint and snapshot before
launch. Take [a plan with the rules of the replay](input.md#what-a-replay-is-held-to) if the store has it and the
[release goes back to it](#which-plans-a-machine-takes).
Allow up to 16 replays in bytes, one for a family, and 16 switches for each at strictly
increasing positive ticks. See [resume](input.md#4-lease-and-checkpoint).

A replay waits at a scheduled switch until preparation succeeds or fails.
Live play continues on the old plan if preparation misses the tick (`NOD15`).

### Selection and trial

`launcher setup <dir> <server> <channel> <digest>` installs the launcher and store. With no arguments the launcher
uses its directory and the recorded server. It hashes `hosts/<hash>/puck[.exe]`, repairs from the store or channel,
falls back from `active` to `previous` and refuses if neither works.

`launcher [<store> [<server>]]` and `launcher <file>.replay` take `--devices none|<name>` behind their other words, and
pass it to each host that they start, a host on trial too. It says which gamepads the window takes
([input](input.md#7-devices-and-players)). An empty name, one over 127 bytes and a word behind it are refused before
anything starts, and so is `--devices` with `install` or `setup`, which open no window.

- After downloading, recheck `active`, `manifest`, `trial` and `tried`. Respect any intervening update. A changed
  selection (`--selected`) or newly staged host returns 2 to restart selection (at most 16 rounds).
- Hold `trial` while trying a host. Other launchers run `active`. An updater holding this lock can supersede an
  unstarted trial. A trial runs its own `tried` release without checking for a new head.
- Verify or repair the trial program, mark attempts 1 and launch with `--trial`. If placement or marking fails, run
  `active`. The host tries to write 2 on entry. Finding 1 at the next launch permits one retry, marking 2 first.
  Restore 0 on exit 3 or OS launch failure (a close-on-exec pipe distinguishes Linux exec failure from exit 127).
- The node calls `host.ready` once each boot world completes a tick. Ignore worlds whose available saves are all
  missing or damaged by hash (checkpoint or snapshot). If all are lost wait 5 s after the last verdict. A held file
  or a whole but refused save still counts against the trial.
- The promoter thread retries after 0.5 s, doubling to 8 s, with one final try on exit. Promotion moves `active` to
  `previous`, `trial` to `active` and `tried` to `manifest` and `sequence`, clearing `tried`, `trial` and attempts.
- After an unpromoted run or on finding attempts 2, clear the trial and attempts and run `active`. Keep `tried`
  as the last verified head so a rollback neither retries that release nor cycles between failed ones.

## 5. The host's own update and Windows signing

Before launching the node, the host stages a changed platform binary in `hosts/<hash>/`, records `trial` and
`tried` together and returns 2 to the launcher. Keep the active host paired with its manifest until promotion
because the new node may depend on the new host.

Link production hosts with the owner's `src/host/root.puck` (`puck-channel root`). `puck-channel release` refuses
the public test key anywhere in a host (`REL22`) or a Windows host lacking PE identity (`REL24`).
See [PE subsystems and identity](executables.md#3-pe32-windows).

1. For each parent fetch its Windows host if listed (`REL26` on failure). Compare after matching version fields and
   removing the signature ([executables §3](executables.md#3-pe32-windows)). Reuse identical parent bytes to avoid restarting every player. A signing
   release reuses only a signed, trusted parent. `unsigned` cannot replace a signed parent (`REL30`).
2. Otherwise stamp `0.0.{sequence >> 16}.{sequence & 65535}` (`REL25` above 2³² − 1) and `sequence {n}, parent {16 hex}`.
   Use the parent prefix because the new manifest will name this host by the hash of its final signed bytes.
3. Choose `unsigned` or `signing={file}` (`REL29` for invalid settings). SignTool uses `sign /v /fd SHA256` with
   Artifact Signing (`/dlib` and `/dmdf`), a store thumbprint or a test certificate. Require RFC 3161 timestamping
   (`/tr {timestamp} /td SHA256`, optional for test files) so the signature survives certificate expiry. Require exit 0
   and the unchanged program under the signature (`REL28`). Require chain and revocation trust (`REL27`).
4. [Follow `before`](../src/channel/reachablesaves.puck) from each world plan, itself included, to the first that the server has with
   its layouts, its [code table](plan.md#the-code-table) and the images of that. Do so for each processor that the plan has a
   table for, from table to table as [a host does](#which-plans-a-machine-takes). Refuse the release if the server lacks a plan on the
   way or its code (`REL36`), since a save from before it could not go on, or if one cannot be read. Upload nothing before
   that. Release what lies between first, or compose again from the plan that the server has. Nothing is missing on a
   channel without a head, where `before` ends at zero without such a plan, as in the first release of a family, or before
   a plan that the server has and that was never made for a processor. Follow at most 65,536 plans. A node plan has no saves
   to bring over.
5. Compute the [plan closure](../src/channel/publishing.puck), sign the manifest and publish it. Repeat on a new parent.
   Releases carry no launcher. Sign it separately with `puck-channel sign program`.

At first install the launcher checks the incoming host, and before staging the running host checks its successor.
A signed Windows program accepts only a successor with exactly its own offline `WinVerifyTrust` status, without querying
revocation. Failure (`REL27`) leaves the install unchanged. Unsigned programs and Linux skip this check.
