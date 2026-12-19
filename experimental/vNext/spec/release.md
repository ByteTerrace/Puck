# Release

Every machine runs what a signed channel publishes (driver 4, M5), and every product is named by the SHA-256 of its
bytes (driver 5). This file defines the canonical text manifest, the signer certificate, the signing input, how a node
accepts a head, the install record and its selector, and the stub's update through the join path (choices 13 and 14).
The reader and writer are `bootstrap/Formats/Release.cs`.

## 0. Signatures and names

The root, publishers and nodes have separate keys and one scheme, `ecdsa-p384-sha384`.
[.NET ECDsa](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.dsasignatureformat)
signs the entire signing input with P-384 and SHA-384 ([FIPS 186-5](https://csrc.nist.gov/pubs/fips/186-5/final)).
The provider supplies key generation, randomness and curve operations.

- A public key is the 97-byte [SEC1 uncompressed point](https://www.rfc-editor.org/rfc/rfc5480#section-2.2)
  `04 ‖ X ‖ Y` on P-384. The private file holds the 48-byte scalar. Keep it local.
- A signature is exactly 96 bytes, IEEE P1363 `r ‖ s`
  ([RFC 7518 §3.4](https://www.rfc-editor.org/rfc/rfc7518#section-3.4)). Each coordinate and scalar is an unsigned
  48-byte big-endian integer, retaining leading zeros. Text uses lowercase hex. No DER is accepted.
- Let `n` be the [P-384 subgroup order](https://www.rfc-editor.org/rfc/rfc5903#section-3.2).
  Require `1 ≤ r,s < n` (`REL20`, `INP20`). After signing, write `min(s, n − s)`
  (the [LOW_S convention](https://bips.dev/146/) applied to P-384). Reject `s > floor(n/2)`
  before verification (`REL19`, `INP19`). Never normalize received bytes.
- A key's name is SHA-256 of its point, including the initial `04`. This names the owner, a node or a lease signer.
  The `signer` line in a manifest or build association names the **certificate** by SHA-256 of its entire signed text.

**One encoding per signature.** Names cover signatures and some records are compared byte for byte. ECDSA accepts
both `(r, s)` and `(r, n − s)`. Accepting both would give a signed head two names and break its successor's parent
link (`REL15`). The same encoding rule covers certificates, manifests, leases, build associations, prepares and
reports. A fresh randomized signature of the same message can still differ.

**Rotation.** The owner deferred post-quantum signatures. A signature must resist forgery whenever it is verified,
including any later verification of stored records. Before quantum computers threaten P-384, update old stubs,
introduce a new scheme name in the existing fields, rotate the keys and retire verification under the old scheme.
Re-establish trust in any records still needed while the old keys are trustworthy.

## 1. The manifest

ASCII, LF line endings, no trailing spaces, every line in this order:

```
puck-release 1
channel <name>                    1 to 32 of [a-z0-9-]
sequence <n>                      decimal, no leading zeros, ≥ 1
parent <hash>                     the previous manifest's hash; 64 zeros at sequence 1
stub <platform> <hash> <size>     one per platform, sorted bytewise: linux, win (efi and the consoles are doors)
node <platform> <hash> <size>     the node plan per platform (spec/plan.md §2), sorted bytewise
world <family> <hash> <size>      each world plan, sorted by family: 1 to 64 bytes, and 48 worlds at most, what one launch takes
object <hash> <size>              every other product the stubs and plans name, sorted by hash, each once
signer <hash>                     the signer certificate's hash (§2)
signature ecdsa-p384-sha384 <192 hex>   by the certificate's key over every byte above this line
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
key ecdsa-p384-sha384 <194 hex>   the publishing machine's public key
channels <name>[,<name>…]         the channels it may sign, sorted, each once
not-after <seconds>               Unix time, UTC; the certificate is invalid after it
root ecdsa-p384-sha384 <194 hex>  the owner's public key
signature ecdsa-p384-sha384 <192 hex>   by the root over every byte above this line
```

The root public key is compiled into the stub. A trusted install provisions the first stub by a digest pinned out of
band (the channel page shows it; `sha256sum` or `Get-FileHash` checks it), so nothing on the network authenticates the
root it carries (the attack on C 7). The first install (`selector install <store> <server> <channel> <digest>`)
fetches the pinned digest's stub, checks its SHA-256, and runs it once to accept the channel's head under its compiled-in
root and to write the record; a head whose stub for this platform is not the pinned digest is refused, and nothing is
written. Only an accepted install keeps the stub under `stubs/<hash>/`.

## 3. Accepting a head

A node holds the last verified manifest's name and sequence in its install record (§4). It accepts a fetched head `H`
only if, in order:

1. `H` parses canonically (`REL01`–`REL09`, `REL18`–`REL20`, `REL32`), and `H.channel` is the channel asked for (`REL31`): a key may sign for
   several, so a signature does not say which one a server answered with. The first install asks this too.
2. The certificate `H.signer` names verifies under the stub's root, lists `H.channel`, and has not expired
   (`REL11`–`REL13`, `REL21` for an invalid point), and `H.signature` verifies under its key (`REL14`).
3. `H.sequence > last`, and either `H.sequence = last + 1` with `H.parent = last's name`, or the node walks `parent`
   back (each manifest verified the same way) until it reaches `last`'s name (`REL15`). An `H` equal to `last` by name
   resumes with nothing to do; any other `H.sequence ≤ last` is refused (`REL16`).
4. Every closure object is fetched and its SHA-256 and size equal its line before anything is mapped (`PKM20`).

Then the node records `H`'s name and sequence atomically (`host.install`; open: the stub answers failure today and updates the record itself before launch). The head is what is published, not what
runs: each world switches only when its authority commits the switch (`spec/input.md` §6).

## 4. The install record and the selector

The OS launches a minimal **selector**, written in the language like the stub and installed by the trusted install. It
reads one record, replaced atomically (written to a temporary file, flushed, then renamed with `FileRenameInfoEx`
and POSIX semantics followed by a flush, falling back to `MoveFileExA(MOVEFILE_REPLACE_EXISTING |
MOVEFILE_WRITE_THROUGH)` on Windows, or `rename(2)` and an `fsync` of the directory on Linux). The store's
path is at most 512 bytes; the stub and the selector refuse a longer one before they read or write in it. The record:

```
puck-install 1
channel <name>
server <a.b.c.d:port>            optional: the channel server the stub asks for heads
active <hash>                     the stub the selector launches
previous <hash>                   the stub before it (64 zeros if none)
trial <hash>                      a stub under trial (64 zeros if none)
attempts <0, 1 or 2>              how far the trial came: 0 not started, 1 marked to start, 2 begun, or marked twice
manifest <hash>                   the verified manifest of the active release
sequence <n>                      its sequence
tried <hash> <n>                  optional: the manifest and sequence of the release whose stub is the trial, or was rolled back
world <family> <nonce> <hash>     zero or more: a world this machine created, with the 32 hex digits of the nonce it
                                  drew at genesis and its WorldId (spec/input.md §1); sorted by family, then nonce
checkpoint <WorldId> <newer> [<older> [<aside>]]
                                  zero or more: the checkpoint a world line's world resumes after (spec/input.md §4), the one
                                  it continued, and one set aside (below); sorted by WorldId, each once
record <hash>                     the last line: the SHA-256 of every byte before it
```

Every line is one of these, in this order, and each key but `world` and `checkpoint` stands once; two worlds have two WorldIds. A reader that meets any
other line refuses the record and does not pass over it, since it may be the one that says where a world's saves are (`stub/record-resealed`).

A record is at most 53,312 bytes before its last line: up to ten header lines, 120 world lines and 120 checkpoint lines, each line at most 270
bytes and ending in a newline. The stub and the selector refuse a larger or ill-formed one (`REL17`) and never rewrite it in part.

**The record knows when it is not itself.** Whoever writes it adds its last line, and the stub, the selector and the C# reference check that line before they use a
word of the rest. A record that does not match is refused (`REL17`): nothing starts and nothing is written. Without it a damaged byte in a world's or a
checkpoint's line, or a line gone missing, would be a world that has no checkpoint, and it would begin again. The checkpoints themselves are still in the
store then, so a copy of the file `install` put back is all that is needed. Law `stub/record-every-byte`: each byte of a record changed, lost or doubled, and the record
cut after each. This also refuses records made before the last line was introduced. An open or read error reports the operation and OS
error, so the player can release the file and retry. Only an absent file permits a fresh install. A launch alone never creates it.
With the file gone, installing again creates new identities beside the old saves. Restore a known good copy before reinstalling
to keep playing those worlds (`stub/record-open`).

It gives no world up, so a release with a new family for a record that has 120 is refused (`REL33`): as an update, and the installed one runs on;
and as the installed one, which then does not run.

The `world` lines are why a world keeps its identity, and the `checkpoint` lines why it keeps its state. A node that ends
(`run` returns 0: a quit, `host.quit`, or its window closed) checkpoints each world it ticked after the tick in hand and
gives a world of devices' checkpoint to `host.checkpoint`, which puts it in that world's line; the next launch puts the line's first two in the
boot world (`spec/abi.md` §1) and the world resumes after the newer's tick. If storing fails the node logs `NOD18`; if replacing
the record fails the stub logs `REL23`, the node notes it without `NOD18`, and the previous line stands. A kill leaves
the last whole record in place (the previous line before replacement, or the new one after). The
next launch resumes from the last checkpoint kept or, with none, at genesis with the same WorldId.

**A world is saved as it plays**, so that a crash, a kill or a power cut costs at most a minute of it and the time a save takes. Once a minute of the
node's clock, if the world has ticked since its last save, the tick thread copies its arena between two ticks, and a thread that does nothing else gives the
copy to `host.save` (`spec/abi.md` §5, entry 30), which stores it and puts it in the world's line by the rule below: the next save continues it.
Nothing of it reaches the simulation: a recording gives the same hashes whether its world was saved or not. A replay is not saved.

- There is one copy at a time. While it is being stored, the next save waits; there is no queue.
- A save that fails (a full disk, a held record) is lost, and the world goes on. Stub (`REL35`, `REL23`) and node say so once, until one succeeds.
- A quit makes its own checkpoint. A save whose record is not being written yet is then dropped; one that is, is waited for, as the quit waits for the record anyway.

**What stays in the store and what goes.** The stub holds this rule too. Everything stays but a save made in play, and that goes only when all of this is so: this very process
made its object, and did not find one of that name there, whole or damaged; two newer checkpoints of the world continue it; and the record
no longer names it and is synced (where a directory cannot be synced, `EINVAL`, a power cut may bring back a record that does, so there nothing goes). Then the checkpoint is removed, and after it its snapshot. So a process never removes a save it found, a quit's, one set aside or
another world's, and a kill between any two steps leaves something unused and never something missing. What a run that crashes leaves behind is the
two saves its line named. A file that another program holds is tried again after the next save. Law `node/save-life`: the real node over one store, run
after run, killed or cut from its power at any step of a save, with steps refused, a full disk, a held record, damaged saves and another copy of the game.

**A world's checkpoints.** A world's three names are on one line because they change together, so no reader sees one without the others. A name
it does not have is 64 zeros, left out at the line's end; a line of one name is a whole one, as records had before there were more. A
line of any other form, one of a world that no world line has, or a second one of a world is refused (`REL17`), and so is the launch, since a world whose checkpoint is not known must not begin at genesis.

A checkpoint leaves the line only for one that continues it. `host.checkpoint` is given the checkpoint its run resumed from, and the stub holds
the rule, whatever the node does:

| The run resumed from | The line becomes |
|---|---|
| the newer | the new one, the newer, and what was aside |
| the older, the newer being the one refused at boot | the new one, the older, and the newer set aside |
| the older, and it came to the very checkpoint that was damaged | as it was: storing it mended it |
| genesis, and the world has no line | the new one |
| anything else | as it was: `REL34`, with the new one in the store alone |

A new checkpoint another copy wrote from the same parent was never refused at this boot. It keeps its place (`REL34`).
The place aside holds one, so a later one takes it. The one that leaves is looked at once more, and the log names it and says whether it was still
damaged or missing, or whole after all; the store still has it. Laws `stub/checkpoint-continues`,
`stub/checkpoint-unreadable`, and `stub/world-hundred`: a world resumed a hundred times with failures thrown in.
To start a world of a family for the first time, the stub draws
its nonce, computes the WorldId, and writes the line before it calls `run`. From then on a restart, a switch or a stub's
update finds the line and puts the same WorldId in the boot record (`spec/abi.md` §1). A world started from a
recording, or resumed from a replay's checkpoint by `--from`, has no world line: that record carries its WorldId. A `checkpoint` line is always a world line's. The selector keeps the lines as it finds them.

A replay is a way of running, not installed state, so it is an argument and never a line: `puck run <store> [<server>]
--play <family> <recording> [--switch <tick> <plan>]... [--from <checkpoint>]`, once per family. The stub checks the recording in the store
(its name, its tag, commands only, `spec/input.md` §2), takes the WorldId it carries, and puts the recording, that
WorldId and the scheduled switches in that family's boot world (`spec/abi.md` §1) in place of the record's; it writes no
world line, so the next plain run is the installed world again. A switch is the authority's decision and not a
command, so a replay that includes a hot update names it with `--switch`, ticks ascending; every plan it names must be in
the store, or the run is refused before it starts. Every machine that replays the same arguments switches at the same tick,
so their hashes agree across the update, provided each scheduled plan is prepared by its tick: a replay does not yet wait
for a late preparation, which is refused `NOD15` and leaves the old plan running on that machine alone (open). `--record` keeps what the seats of the worlds that are not played do, as recordings
(`spec/input.md` §2). A replay that ends says its checkpoint in the log and keeps no line; `--from`
names it, and the replay resumes after its tick with the recording's next tick, the switches it names at or before that
tick behind it. The checkpoint must be in the store, whole, of the recording's world, with its plan and snapshot in the
store, or the run is refused before it starts.

**A record another program reads.** The record is replaced while scanners, backups and tools may have it open. Linux
replaces a file under any reader. On Windows it depends on how the reader opened it (measured on build 26300, NTFS, 20
times each, the same every time):

| The replacement | Nobody reads | A reader that shares deletion | A reader that does not |
|---|---|---|---|
| `MoveFileExW`, `MOVEFILE_REPLACE_EXISTING` | replaced | error 5 | error 5 |
| `FileRenameInfoEx`, replace | replaced | error 5 | error 5 |
| `FileRenameInfoEx`, replace and POSIX semantics | replaced | replaced | error 32 |
| `ReplaceFileW` | replaced | replaced | error 32 |

So the store renames with POSIX semantics and then flushes the file: the reader goes on reading the old bytes, and the
next one to open the name gets the new. `ReplaceFileW` does no more and needs the old file to exist. (`MoveFileEx`
remains for a file system without those semantics.) Under a reader that does not share deletion nothing works until it
lets go, so a writer tries again every 10 ms for up to half a second and then refuses with `REL23`, the old record whole.
Every record and every staged stub is written this way. A reader waits as long for a file another program has open to itself: the
record, a stub or an object it holds is neither missing nor damaged (law `stub/held-reads`).

The half second comes from the time a closing program has. Windows ends it 5 s after a console's close, logoff or shutdown
event (`SPI_GETHUNGAPPTIMEOUT` and `SPI_GETWAITTOKILLTIMEOUT`, 5,000 ms by default:
[HandlerRoutine, Timeouts](https://learn.microsoft.com/en-us/windows/console/handlerroutine#timeouts)), and a window may delay
`WM_ENDSESSION` as long
([Shutdown changes for Windows Vista](https://learn.microsoft.com/en-us/windows/win32/shutdown/shutdown-changes-for-windows-vista)).
In that time a quit may wait for a promotion's try under way, write four worlds' checkpoint lines and try the promotion
once more: six waits on the destination alone may take 3 s. Contention on the writer lock can cost another half second per write,
so shutdown can still cut these tries short. A user may set the system's times shorter.

**Two copies on one store.** Whoever changes the record reads it, makes the new one and replaces it only while it is still the one it
read, byte for byte; else another copy of the game has replaced it, and it begins again from that one (`Cas.replace_install`, laws
`stub/copies-record` and `stub/copies-checkpoint`). `<store>/lock`, a file the system releases when its holder ends, keeps two copies from doing
that at once. A writer waits at most half a second to acquire it. A timeout or a refused lock costs this write
(REL23), including any progress since the last saved checkpoint. The earlier record stands. The next write tries for the lock again.
A slow holder can resume after any delay. An unlocked comparison and rename would let it erase a successful intervening checkpoint
(law `stub/slow-writer`). Even the first install checks for an existing record under this lock. Repeating that install may finish
placing the program but never resets a world or checkpoint (law `stub/reinstall-keeps-lines`).

The acquisition order is `open` (shared after cleanup), then `trial` (selector only, nonblocking), then `lock` for one record change.
The selector releases `lock` before waiting for a child. The child needs no `trial` lock. A second selector can run the active release
while the first waits, even if the trial hangs. Without a shared `open` the process only reads the store, and tries for it again at each write. Without `trial` the
selector leaves a pending trial alone (law `stub/unavailable-locks`). This requires a filesystem that enforces the locks it grants.

A file system that has no locks says so: on Linux `flock` answers `ENOLCK`, `ENOSYS` or `EOPNOTSUPP`. Every lock then counts as held, and
each program says so once. Refusing would lose every session played there and every update, and what it would prevent is rare: two
copies at once from such a disk may lose one's change of the record or try a stub twice. A world is guarded by its line all the
same, which takes no checkpoint that does not continue it (`REL34`). Any other refusal of a lock still costs the write (law `stub/no-flock`).

An update compares the active stub, manifest, trial and tried head again after downloading. A change to the selected stub sends the
child back to the selector (exit 2). The selector passes the expected stub hash with `--selected` so the child checks it against
the record it launches. For a release on the same stub, the update writes new world identities with the release, so a full disk just
after that rename cannot strand it (laws `stub/promoted-during-download` and `stub/new-world-full`).

**One world, one process.** A world runs in one process of a machine at a time, as the lease (`spec/input.md` §4) lets one holder sequence
it among machines. The stub holds `<store>/worlds/<WorldId>` for each installed world it gives the node, for as long as the process lives, and
the system releases it however that ends. Of a world another process holds, after half a second's wait for them all, it says `another copy
of the game is running it, so it does not start here`, and the node is not given it. The checkpoint line is read only once the world is held,
so a copy that takes over from one that has just ended resumes after what that one kept (law `stub/copies-ended`). When every world the launch
would run is held elsewhere the stub ends with exit code 3; a trial that ends so has run nothing, and the selector gives it its one attempt
back (law `stub/copies-one-world`). A replay keeps no checkpoint and holds nothing (law `stub/copies-replay`). Where the file cannot be made the
world runs and the log says so.

The acknowledgement of a trial touches no file on the node's thread: `host.ready` only starts a thread of the stub's, the
promoter, which makes it. Each try that fails says `REL23`; the promoter rests 0.5 s after the first and
twice as long after each next, up to 8 s, until the node ends, and the stub tries a last time once it has returned. One lock
covers each reading and replacement of the record by the promoter, `host.checkpoint` and that last try. Only a program that
holds the record through all of that, or a crash before a try succeeds, leaves the stub a trial, which the next launch
rolls back; the log says so. A try that succeeds says `promoted the trial stub {sha256}`.

With no arguments the selector uses its own directory as the store, and the stub the record's server, so a
shortcut that carries no launch options starts the game; `selector setup <dir> <server> <channel> <digest>` is a
player's whole install: it places the selector in `<dir>` and runs the first install there, the record naming the server.

Stubs live in immutable directories `stubs/<hash>/puck.exe` (Windows) or `stubs/<hash>/puck` (Linux). The selector
checks the SHA-256 of the stub it launches against the record. One that is missing or damaged it places again from the store's object
of that name, fetched from the channel when the object is missing or damaged too; where neither gives the active stub it says so and
launches `previous`, and with no stub whole it refuses (law `stub/damaged-stub`). With a trial and `attempts 0`, it verifies or repairs the program and writes `attempts 1`,
then launches the trial with `--trial`, which writes `attempts 2` before anything else; a trial that reaches a healthy running node acknowledges by rewriting the record
(`active` = trial, `previous` = the old active, `trial` zero, `attempts 0`, `manifest` and `sequence` from the `tried` line, which
goes): healthy is the node's judgment, given by
`host.ready` (`spec/abi.md` §5, entry 27) once its worlds have started and each has completed a tick (but for lost ones, below), and a crash after
it is the node's or a plan's, not the stub's, so it is not rolled back. Otherwise (the trial exits, crashes or never
acknowledges, or `attempts` was already 2) the selector clears the trial and launches `active`. Where it cannot write the record (a full
disk, a program that holds it) it says `REL23` and launches `active` as the record stands: a trial not yet made waits for a launch that can write (law `stub/selector-held`).
When the OS reports that the child could not start, the selector names its path, restores attempts 0 if it can and runs the active stub
(law `stub/trial-not-started`). A close-on-exec pipe on Linux separates exec failure from a real exit 127 (`stub/trial-exit`). An `attempts 1` that a launch finds is a start
cut short before the stub began, as by a power cut: the trial is started once more, marked `attempts 2`, so one that stops every launch before it
begins stops two (law `stub/trial-interrupted`). The selector holds `<store>/trial`, a file the system releases when its
holder ends, for as long as a trial runs: a second copy of the game that meets it launches `active` and leaves the record alone
(law `stub/copies-trial`). No step leaves the
machine without a launchable stub (the attack on C 11's two renames).

**A world whose saves are lost does not count against a trial.** Neither its checkpoint nor the one before it is there whole, by hash: the
checkpoint or its snapshot is missing, or its bytes do not hash to its name. No release could read it, so it says nothing of this one, and
its player would otherwise get no new stub until they mend or drop the world. Where every world is such a one, the node is healthy once it has run
for five seconds after the last of them was given up. Any other reason counts as before: a save that is whole and refused, a plan that does
not load, a file that is held. One weakness is accepted: a stub that damages whole files, or misreads them as damaged, would be promoted
by this. A trial writes checkpoints under new names and never over a whole object, and it reads its manifest, node plan and images by the same
code and hash before any world, so such a fault would have to spare those; telling it apart needs a memory of what each world did under the
installed release, a new entry of the HostTable and a new field in the record that three programs read. (Laws `node/trial-lost-saves` and
`stub/trial-lost-saves`.)

**A stub and its release go together.** A node plan may need what only its release's stub has, so `manifest` and `sequence` stay the
release the active stub runs while another is tried, and `tried` names the one on trial, which the stub run with `--trial` launches. A
rollback clears the trial and leaves the line: the active stub goes on with its own release, and a head of that name is not tried again
(one attempt, for a release that hangs would hold every launch). The verified head on `tried` becomes the starting point for §3's parent walk and sequence check.
This keeps two old failed releases from alternating forever. A delayed downloader checks the line again before staging
(laws `stub/tried-sequence` and `stub/trial-during-download`). After an attempt interrupted once it began, even a good release can be
skipped until the publisher issues a successor, which may reuse that stub. Its record has no such line unless it stages a trial. A trial asks the channel for nothing, so a head that moves while it starts waits
for the next launch, and no stub updates while another copy's trial runs (laws `stub/trial-rollback-release` and
`stub/trial-head-moves`). A trial that stands because its program could not be placed or started holds back its own release only: an update
that can hold `<store>/trial` looks past it, and the next head takes its place in the record (law `stub/trial-never-starts`).

## 5. The stub's own update

A node that accepts a head whose `stub <platform>` differs from its own: fetches and verifies the new stub; calls
`host.stage_stub`, which writes `stubs/<hash>/` and the record's `trial` and `tried` lines (open: `host.stage_stub` answers failure today;
the stub stages and exits before launching the node); persists its worlds' checkpoints; and returns 2
from `run`. The stub exits, the selector starts the trial, and the trial joins through the join path (checkpoint and the
inputs since, `spec/input.md` §4): a stub update is a restart, the one update that is not hot, and the old stub stays
`previous` for recovery. The stub's PE32+ is written by P3's PE writer and its ELF64 by P2's ELF writer
(`bootstrap/Executables`, one `ExecutableImage` for both); the PE writer's **subsystem is a parameter**:
2 (Windows GUI) for `stub win`, 3 (console) for tools, and 10 (EFI application) for a `stub efi` later.

The stub and the selector of a release are linked with the release's identity (`spec/executables.md` §3): its product and
company, and a version, `puckc link --platform windows --subsystem gui --product Puck --company ByteTerrace --version 0.0.0.0`.

Nobody types a release's version: `puck-channel release` stamps it into the Windows stub. It is `0.0.{sequence >> 16}.{sequence &
65535}`, which keeps every sequence to 4294967295 apart and in order, and its text is `sequence {n}, parent {16 hex}`, the
start of the parent manifest's name: the manifest names the stub by its hash, so the stub cannot name that manifest. The
stamp replaces `.rsrc`, the file's last section, and the PE writer lays the file out again, so the result is byte for byte what `puckc link` writes with that `--version` and
`--version-text`. A stub that differs from the parent release's in its version alone is not a new stub: the release keeps the
parent's, with the version of the release that first shipped it, for otherwise every release would restart every player.
The tool asks this again for each new head it finds (`spec/channel.md` §3).

The root a stub trusts is a link-time module: a release stub links `src/stub/root.puck` (the owner generates it from the root key and it is not in the
repository until then), the owner's public key that
`puck-channel root` prints, and the laws link the public test root in `src/stub/test-root/`, outside a release link's
sources. The publishing tool, `puck-channel release`, takes puckc's products (the stubs, the node plans per platform and the world
plans), computes the closure from the plans (`bootstrap/Formats/Closure.cs`), signs the manifest with the publisher's key
and publishes it; it refuses a stub that carries the test root's key (the Vectors' key below), whatever files its link
was given (`REL22`), and a Windows stub with no identity (`REL24`), before anything is signed. A release carries no selector (below),
so the tool checks and stamps none; one that carries a selector will hold it to the same rules.

**Signing the Windows programs.** Windows judges a program by its Authenticode signature, so a release's are signed.
`puck-channel release` stamps the stub, signs the stamped file, asks Windows whether it trusts the result, and only then
composes the manifest, for the manifest names the stub by the hash of its signed bytes. A new head that changes the stamp
is signed again. A release with a Windows stub says either `signing={settings file}` or `unsigned`; the second is for a channel
no player uses, and is refused when the stub changed and the parent's is signed (`REL30`). The selector, which no release carries, is signed in
place by `puck-channel sign program {settings file} {program}...`.

The settings name SignTool and one signer (`bootstrap/Channel/signing/` has an example). The signer is
[Artifact Signing](https://learn.microsoft.com/en-us/azure/artifact-signing/overview), through the call
[Microsoft documents](https://learn.microsoft.com/en-us/azure/artifact-signing/how-to-signing-integrations): `signtool sign /v /fd SHA256
/tr {timestamp} /td SHA256 /dlib {library} /dmdf {metadata} {file}`, where the metadata names the region's endpoint, the account and the
certificate profile. A `thumbprint` names a certificate in the publisher's own store instead, and a `certificate` a file, which only
the laws use: each makes its own, and Windows must find that signature whole and its root unknown. Artifact Signing's certificates
[last three days](https://learn.microsoft.com/en-us/azure/artifact-signing/concept-certificate-management), so a signature holds only
by its RFC 3161 time stamp, from `http://timestamp.acs.microsoft.com`. [SignTool](https://learn.microsoft.com/en-us/windows/win32/seccrypto/signtool)
ends with 2 where it warns, as it does when the time stamp fails; anything but 0 is refused (`REL28`). These services are the publisher's
tools: no player's machine asks them anything.

A signature adds the attribute certificate table after the last section and its entry, directory 4, whose address is a place in the file
([PE format](https://learn.microsoft.com/en-us/windows/win32/debug/pe-format#the-attribute-certificate-table-image-only)), and the
signer writes the header's `CheckSum`. The identity reader and the comparison with the parent's stub skip those three and nothing
else (`bootstrap/Executables/PeSignature.cs`): the table must be whole certificates from the end of the program to the end of the file.
Two signatures of one file differ, so an unchanged stub is the parent's signed file, never signed again, unless
the parent's is unsigned or Windows no longer trusts it.

**Who checks a signature**, each with
[WinVerifyTrust](https://learn.microsoft.com/en-us/windows/win32/api/wintrust/nf-wintrust-winverifytrust) and Windows' own policy for a file:

| Where | When | What it asks |
|---|---|---|
| `puck-channel` | after it signs, and before it keeps a parent's signed stub | trusted, the chain's revocation included (`REL27`) |
| The stub | before it stages a new stub (above) | the rule below |
| The selector | at the first install, before it runs the stub it fetched (§2) | the rule below |

**The rule:** a program with no signature asks nothing of the next. A signed one asks that Windows trust the next, or say of it exactly
what it says of the running one. So the policy is what was shipped and not a setting, a development build needs no certificate, and a Windows
that lacks the signer's root still updates. The manifest's own signature decides what may run (§3); this check adds that a
publisher's mistake does not put a program Windows distrusts in place of one it trusts. It uses no network: revocation is not asked and only
what Windows has cached is used. A refusal (`REL27`) leaves the record and the installed release as they were. It is asked when a stub
arrives and not at each launch. Linux programs have no such signature, and nothing is asked.

**Open:** replacing the selector itself in band (it changes only with a trusted install in v1). The test that settles
it: a selector update staged as a trial selector that the old selector launches once and that rewrites a second record.

## Refusals

| Code | Text |
|---|---|
| `REL01` | `{kind} line {n} is '{line}' but must be '{expected}'; write the {kind} as spec/release.md shows` |
| `REL02` | `{kind} ends without its {field} line; add it` |
| `REL03` | `'{text}' is not 64 lowercase hex digits; write the SHA-256 as 64 characters 0-9a-f`, for a nonce `'{text}' is not 32 lowercase hex digits; write the world's 16-byte nonce as 32 characters 0-9a-f`, for a key or signature `'{text}' is not {n} lowercase hex digits ({bytes} bytes of {scheme}); write it as hex` |
| `REL04` | `'{text}' is not a decimal without leading zeros; write the number plainly` |
| `REL05` | `channel name '{name}' is not 1 to 32 of a-z, 0-9 and -; rename the channel` |
| `REL06` | `{lines} are not sorted or repeat '{key}'; sort them and list each once` |
| `REL07` | `the manifest's {line} lines name an unknown platform '{platform}'; v1 has win and linux` |
| `REL08` | `sequence 1 must have parent 64 zeros, and a later sequence a non-zero parent; fix the parent` |
| `REL09` | `the text has a CR, a tab, trailing space or non-ASCII byte at line {n}; write LF-terminated ASCII` |
| `REL11` | `certificate {hash} is signed by root {root}..., not this stub's root; sign it with the owner's root` |
| `REL12` | `certificate {hash} may sign {channels}, not '{channel}'; issue a certificate for the channel` |
| `REL13` | `certificate {hash} expired at {not-after}; issue a new certificate` |
| `REL14` | `the {kind}'s signature does not verify under the {scheme} key {key}; it was altered or signed by another key, so fetch it again` |
| `REL15` | `head {sequence} does not reach the last verified manifest {last} through its parents; the channel forked, so refuse it and report` |
| `REL16` | `head {sequence} is not after the last verified {last}; a channel never goes back, so refuse it` |
| `REL17` | `install record line {n} is '{line}' but must be '{expected}'; write the record as spec/release.md §4 shows`, for a record that is not as it was written `the install record is damaged: its last line must be 'record' and the SHA-256 of the lines before it`, with what to do, and for one past its bounds `the install record is over 53312 bytes, has a line over 270 bytes or more than 250 lines, or a line that is none of a record's; write the record as spec/release.md §4 shows` |
| `REL18` | `{line} names the scheme '{got}', but v1 uses '{expected}' there; write the scheme spec/release.md names` |
| `REL19` | `the P-384 signature has high S. Fetch the canonical signed bytes` |
| `REL20` | `the P-384 signature needs r and s in [1, n - 1]` |
| `REL21` | `the key must be an uncompressed point on P-384` |
| `REL22` | `stub {platform} carries the public test root, which trusts anyone who reads spec/release.md; link it with the owner's root, src/stub/root.puck` |
| `REL23` | `the install record could not be replaced ({operation} {path}: OS error {n}); {what follows}`, or `{operation} {path}: {why}` for a record past its bounds (§4), where error 32 or 5 on Windows means another program holds it open: close that program |
| `REL24` | `stub {platform} does not say what it is: it has no manifest and version as puckc writes them; link it with --product, --company and --version` |
| `REL25` | `sequence {n} is past 4294967295, the last a Windows version holds; start a new channel` |
| `REL26` | `the channel does not give the last release's stub {platform} {hash} (it answered {status}), so whether this one changed is unknown; restore it, then release again` |
| `REL27` | the release tool: `{program}'s signature is not trusted by this Windows (0x{status}: {why}); sign it with a certificate players' Windows trusts`; the stub: `the new stub's signature is not as good as this one's; running the installed release (verify {path}: Windows says 0x{status} of its signature)`; the selector: `the stub's signature is not as good as the selector's (verify …)` |
| `REL28` | `{program} was not signed: {why}`, with what SignTool said |
| `REL29` | `the signing settings {path}: {why}` |
| `REL30` | `stub win is not signed and the last release's is, so every player's stub would refuse it; give signing=<signing settings>` |
| `REL31` | `head {hash} is of channel '{got}', not '{asked}'; the server answers for another channel, so refuse it and report` |
| `REL32` | `the manifest lists {n} worlds, and one launch takes {most}; release fewer` |
| `REL33` | the stub: the install record has 120 worlds and the release a new family; nothing is changed |
| `REL34` | `the install record keeps a checkpoint that this run did not resume from, so its line stays; checkpoint {hash} of world {id} is in the store alone` |
| `REL35` | `the play could not be saved now ({operation} {path}: OS error {n}); it goes on, and is saved again in a minute` |

## Vectors

[`release/`](vectors/README.md#release): manifests, a certificate, install records and the refusals. Each signed text's `.expect` gives its signing input's SHA-256. The **public test scalars** are
`SHA-384(tag("puck.test.root.ecdsa"))`, `SHA-384(tag("puck.test.signer.ecdsa"))` and
`SHA-384(tag("puck.test.node.ecdsa"))`. Anyone can sign with these keys. Use them only in tests.
Regeneration keeps a valid signature when its input is unchanged so names stay stable.

The `p384/` laws run the [refusal table](vectors/README.md#ecdsa-p384-sha384) against the signed files, checking the original before each change, and the `std/`
[laws](vectors/README.md#std) check the language's own SHA-384 and verifier. The CLI uses the same wire format.
