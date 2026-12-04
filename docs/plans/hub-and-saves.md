# The hub, player saves and the player menu

This memo designs the release's shape from the player's side: where a session
starts, what a player keeps, how a character moves between worlds, and how
the Menu button reaches the menu. It answers the [fourteen gaps](#the-fourteen-gaps) between what Puck persists
today and what the release needs, under
[the owner's rulings](../decisions/play.md#the-game): the release launches from
a hub, one menu opens on the Menu button and pauses a world whose players are
all local (the world's pause policy decides), a character claims and a world
clamps, and
exit to menu goes to the hub world. It is design
only; a builder re-reads every citation before building from it, since
`file:line` references describe today's tree.

The owner asked that the design reason abstractly, never from the one world at
hand. So each section states the general shape (any release, any world, any
number of players and hosts), and the build order says what the debug world,
the proving ground, shows of each step.

## The shape in one page

- **A player save is the account, and the account is a directory of worlds
  the player owns.** The model already says so ("account: the set of worlds
  you own", [terms](../architecture/worlds.md#terms)). There is no save file
  beside it and no account document above it. It holds identities (characters)
  and the durable images of places the player owns.
- **A character is a minimal owned world**, seeded from the standard's identity
  template rather than from whatever world is running.
- **A character claims, a world clamps.** The identity claims an avatar (its
  looks, kits and body registers) and motion rates. The world it enters admits
  them through an authored admit policy, as it already clamps rates against a
  kit's envelope.
- **The hub is the release package's entry world**, bound to the reserved
  destination `hub` that every session can resolve locally. Booting is a
  travel into `hub` from nowhere, and exit to menu is a travel to it.
- **Travel is one transfer.** A player-safe verb addresses only the pressing
  seat, the world it stands in and a destination that world offers, and it
  queues the same transfer a painting or `world.transfer` does.
- **One menu.** The keyboard's Escape, I and the pad's Menu button open it for
  the pressing seat, as ordinary rows of the standard's menu overlay
  (`worlds/standard/menu.puck`); nothing is reserved to the host. While a seat
  is engaged at a machine, a tap of the pad's Menu button is the machine's Start
  and a hold of about a second opens the menu. The standard authors its entries
  and look; the engine composes Exit to hub and Exit to desktop into every
  menu, so no world can keep a player from leaving. Apart from closing the
  window, Exit to desktop is the only door to quitting.
- **Pause is a world policy, derived and never latched.** A world authors
  `none`, `local` or `shared`; a world with the policy in force holds every
  instance this host runs while a seat's menu is open, and the hold lifts the
  frame the condition fails. Local and co-op play pause by default, a persistent
  world never does, and an instance it federates to may allow it.
- **Durable images make places last.** A persisted world's durable identity
  is its resolved scope key and its referenced document, never a door's name
  or a process-local instance name. The desktop host writes one image per
  identity at a location that is a pure function of it, restores it onto the
  current source through one door, and keeps what still fits when the source
  changed ([durable images](#durable-images)). A machine's battery RAM lives
  in the image of the world that owns the machine, and machine cores stop
  doing file I/O.

## Invariants

Each invariant names the one place that enforces it and where its guarantee
stops. Where nothing enforces one yet, the build step that adds it is named.

| # | Invariant | Enforced by | Where the guarantee stops |
|---|---|---|---|
| I1 | An identity document holds only what the identity template authors plus what the player and admitted worlds write to it; no host world's sections. | `WorldOwnedWorlds.Seed` takes its template from the document the hosting world's `seatDefaults.identityTemplate` names, or an empty document when it names none (`WorldOwnedWorlds.LoadTemplate`); the host world is not in scope where an identity is seeded (built). | An author can still write a large template. |
| I2 | One account store per host process; every authority in it reads and writes identities through that one object. | `WorldInstanceHost` takes the boot row's catalog at `AdmitBoot` and hands it to every row it starts, so no second catalog path exists to open (built). Across processes, the desktop catalog holds `account.lock` exclusively (`WorldOwnedWorlds` with `exclusive`): a second process opens the account read-only, saves nothing and says so (built). | Two machines offline on one cloud account each write their own copy; the existing stale-writer refusal of `WorldOwnedWorldSync` refuses the second push, and the player chooses. |
| I3 | An identity is embodied by at most one seat at a time. | One claim door on the account (the roster's identity assignment calls it, and so does an arrival). Across hosts, the identity's title and custody records follow [the custody protocol](companion-redesign.md#1-vocabulary), whose rule is the engine's for any owned traveller (H14). | Until H14, a partition between hosts is not covered: a remote custodian unreachable holds the character until it answers. Across hostile homes, one seat per identity holds only where a settlement domain keeps the active seat as its own right ([the decision](../decisions/worlds-and-federation.md#bodies-move-under-custody-and-the-active-seat-is-the-domains-right)). |
| I4 | A foreign document writes an identity only through the identity's own grants, only in its own package's namespace, and never a home-scoped class. | One authorisation, `WorldIdentityWriter.Admits`, which every identity write passes: `WorldIdentity.TrySetFact` and each `WorldIdentityStage` mutator take the writer, so no fact or record write exists without one. A rule's host builds the writer from the executing document's package (`WorldPackageManifest.IdentityNamespaceOf`); the compiler qualifies a rule's bare fact with that namespace, so a rule never names the namespace it writes; the console writes as `WorldIdentityWriter.Home`. `WorldIdentity.TryAdopt` adopts no home-scoped name from what a body carried home (built for facts and records; `Decide`'s grant door stands beside it for durable slots). | Reads are not namespaced: any world the projection reaches sees every fact the identity carries, as today. Across machines the rule binds a package to an authority only once write-back is signed ([remote home adoption](records-and-pools.md#remote-home-adoption)). |
| I5 | A binding moves only the seat that pressed it, out of the world it stands in, to a destination that world offers or to `hub`. | `player.travel` resolves its one argument against the current authority's `destinations` rows marked as offered, plus the reserved `hub`; it takes no source, traveller or path (H3). | A world may still move its own inhabitants anywhere its own rules and portals reach; that is the world's authority (invariant 6 of [the model](../architecture/worlds.md#invariants)). |
| I6 | Nothing a document authors ends the host process. | `quit` stays `CommandBindability.Unbindable`, and `CommandRegistry.CheckAuthored` keeps authored commands to bindable verbs; the only other way to quit is the menu's Exit to desktop, an entry the engine composes and only a local seat's own press chooses (H5). | Closing the window remains the host's. |
| I7 | The menu opens from the seat's own press. | The menu key is an ordinary binding of the standard's menu overlay and opening it is a mode switch on the seat's input owner; a hold of the pad's Menu button at a machine opens it through a rule over the `start` channel, so no host plane stands between the press and the menu (gap 11). | A world that rebinds every source that opens the menu removes its own way to it; the engine's Exit entries stop at the menu. A platform overlay that swallows the input first (a guide menu) is outside Puck. While a passthrough source holds the keyboard its Escape is the source's, and the reserved Control+Alt+Escape (`SourceFocus`) returns the keyboard first; while a seat's console is open, Escape closes the console (`ConsoleInputSink`). |
| I8 | Every menu offers Exit to hub and Exit to desktop. | The one door that opens a seat's menu composes both after the authored entries; the validator refuses an authored entry under their reserved ids; a world that authors no menu gets one holding Resume and both, in the neutral theme (H5). | Readability is not enforced: a world's skin styles these entries with the rest of its menu. Their place is fixed (last), so a player who cannot read them still reaches them. |
| I9 | A world holds only while its pause policy says it may, and a hold never outlives the open menu or that condition. | Not built: one derived value per frame in `WorldInstanceHost`, a second hold reason beside the operator's `WorldInstance.IsPaused`, held exactly while a seat's menu is open and the world's policy admits the pause (gap 10); no latched flag (H6). | A solo player's own in-process services that count wall time (none in simulation) are not held. |
| I10 | A hold never changes simulation state. | The hold acts only on each instance's accumulator, through the lever `world.rate pause` already uses (`WorldInstanceHost.TryPause`); ticks are counted in steps, so a held span inserts none (H6). | Presentation clocks are held by policy, not by this invariant. |
| I11 | A durable image is written only by the authority that runs the world, at the one location its durable identity names, independent of activation order, of the door it was reached through and of the filesystem's case rules. | The row carries its `WorldDurableIdentity` (scope key, referenced document identity), assigned once at `TryStartCore` or `AdmitBoot`; the store derives the path from the identity's content hash alone and refuses an image whose header names another identity (H7a). | A crash loses the world state since the last cadence image; identity writes are immediate and are not lost. |
| I15 | Restoring an image never replaces the current source's definition: the row runs the document its source composes, and the image supplies state. | The image's embedded documents reach no install path: `RestoreContinuation` takes the row's live definition and compilation and verifies the continuation key before it applies anything (H7b); H7e removes the embedded documents from the codec, so nothing can install them. | A source whose edit changes the compiled layout drops the exact continuation to durable rows; the durable rows are what survives any source change. |
| I16 | A restore that cannot apply leaves the row as its source built it, sets the image aside and starts the row through the same door every activation uses. | One private ladder, `RestoreImage` on `WorldInstanceHost`, whose only callers are `TryStartCore` and `AdmitBoot`; its tiers cannot half-apply because the restore core is two-phase, preparing everything that can refuse before it applies anything (H7b). | A refusal the core throws after its apply point is a defect the fault-injection law catches, never a silent half-restore. |
| I17 | Saved state reaches a changed source only through the arena's own admission door, row by row, never by coercion. | `StateArena.TryValidateLoad` and `TryLoad` decide every carried row; a row the current catalog does not declare, or whose declaration refuses a carried cell, is dropped and named (H7c). | A row the source still declares with an unchanged declaration keeps its saved cells, including over an author's re-tuned default value; `world.image.discard` is the author's reset. |
| I12 | Battery RAM enters a machine only at power-on, as a configuration input pinned in the image a run starts from; machine cores do no file I/O. | `MachineCreationRequest` carries the battery image as bytes in place of `SavePath`, so a core has no path to open (H8). | `.sav` import from a real cartridge is an operator verb, outside simulation. |
| I13 | A visitor's claimed avatar enters a world only through that world's admit policy, installed by a taped mutation at arrival. | `WorldAvatarInstall.Install` is the one door: the `InstallAvatar` mutation composes through it, and `WorldRecipientMutations.AuthorityOnly` refuses that kind to every recipient, so only the authority installs. It names every row under the module's content hash and installs a marker selector for every decision, so the same claim installed twice adds one set; installed rows select only bodies whose identity claims the module (`WorldRowSelector.Avatar`). A committed arrival submits it through the taped door with the module the host resolves from its `WorldAvatarModuleTable`, and a seat's claim (`identity.avatar`, the taped `ClaimAvatar` command) derives it (built). | A claim whose module no world on the destination's host exports or claimed is substituted: fetching a module from another host is H10's remainder. Taste is not checked: a look within every envelope can still be unwelcome; moderation is a platform policy outside this memo. |
| I14 | The account is an identity's only truth: restoring a world's image, seeking its history or replaying it never writes or rolls back a character. | `WorldAuthorityCheckpoint` has no owned-world section, so no image holds a character to restore; a restore rebinds a local home seat to the identity the account holds now. A replay or history shadow reads a detached copy of the account (`WorldOwnedWorlds.CreateReplayCopy`) that saves nothing (built). A rule's record write credits an award id, a function of the authority, tick and commit order, recorded in the same durable save, so a world re-running ticks behind the account credits it once (`WorldOwnedWorlds.TryCommit`). | A world's own rows that mirror a fact (a gate opened by it) rewind with the world, as any world state does. |

## The fourteen gaps

Each gap gives the design, what it rejects, which part is engine mechanism and
which is authored standard data, and what determinism and multiplayer
authority require of it.

### 1. A minimal identity template

**Design.** The standard authors `worlds/standard/identity.puck`: a world
fragment holding the identity section's defaults (the facts row and capacity,
the two rate rows with no claim, the record pools declared empty, the HUD
defaults with no panels) and the visitor policy of gap 6, and nothing else: no
placements, views, rules or screens. The player defaults name it as the
identity template, so every world that imports the standard inherits it, and a
release that wants another template overrides it by id. Built:
`seatDefaults.identityTemplate` names `worlds/standard/identity.puck`
(`worlds/standard/character.puck`), `WorldOwnedWorlds.Seed` reads it, and a
character's size is what the template authors plus what is written to it.

An identity's preferences (bindings, the seat look) name the standard's input
vocabulary, not one world's rows, and travel into worlds that may not declare
every channel. A preference row naming something a world lacks is inert there
and reported by `identity.show`, never a refusal: the identity is valid
everywhere, and each world applies what it can. Rebinds made for one world's
own channels are stored on the identity under that world's package namespace.

**Rejected.** Copying the host world and stripping sections is a denylist that
leaks each section added later, and `Seed`'s own comment shows the copy was
kept only because the template's camera programs read its state rows. A
template built in C# is a second implementation of an authored design. An
identity as a record outside the world model would lose the grants door,
durability, sync and the projection machinery that already work.

**Engine and standard.** Engine: `Seed` and the template reference, and the
inert-preference rule. Standard: the template itself.

**Determinism.** Seeding is account work outside every simulation. An identity
enters a simulation only when a seat binds it or a body arrives with its
projection, and the replay snapshot already pins the bound identity's rates
(`WorldReplaySnapshot.cs:1341`, `:1382`).

**Authority.** The host holding the account is the only writer of the seeded
document.

### 2. A first identity in the release shape

**Design.** The release shape seats no unsaved stand-in. An account with no
identity mints one from the template on first launch, named by default and
claiming the release's first offered avatar, and the session's first arrival
is at the hub's character place (gap 3), where the player renames and dresses
it. After that, a joining seat is `Pending` and its stick cycles the account's
identities, as the picker already does (`PlayerRoster.cs:662-680`,
`:1219-1250`), preselecting by the identity's controller memory rows. The
stand-in projection in `PlayerRoster.RehydrateProfiles` is deleted: every seated
identity is an owned document, so every save door has somewhere to land. A
world that authors `playerDefaults.identities` (a test cast) still seeds them.

**Rejected.** Keeping the stand-in until the player creates someone keeps two
kinds of seated identity, one of which every save door refuses (`identity.fact.set`
answers that the stand-in "is not an owned world here"). Holding the player out of the world until a
character exists is a shell before the hub, which the owner ruled out.

**Engine and standard.** Engine: mint on an empty account, delete the stand-in.
Standard: the template, the default name and the default avatar offer.

**Determinism.** Minting is account work; the seat binds the minted identity
like any other.

**Authority.** Local only. A remote peer arrives with an identity from its own
account; an anonymous seat still refuses a `user`-scoped destination by name
([scope](../architecture/worlds.md#durability-scope-and-generation)).

### 3. Character creation as a player action

**Design.** Three bindable verbs, each acting only on the pressing seat and its
account:
- `identity.new` mints a character from the template, under an account
  capacity the hub's player defaults author. The id is generated; the name
  starts at the default.
- `identity.avatar <avatar>` sets the seat's identity's avatar claim to one of
  the avatars the current world offers (an authored offer list, gap 4).
- `identity.rename <name>` renames the seat's own identity.

Selection uses what exists: `player.identity` (bindable,
`PlayerCommandModule.cs:252`) and the pending picker.

The character place is the debug world's avatar studio, the lawn pavilion
([composition](debug-world-composition.md)) that is already a photo area. A
plinth makes a new character, a pedestal per offered avatar dresses the
current one, and standing in the picker's ring returns the seat to `Pending`
so the stick cycles the account's characters in full colour. Each is wired by
mechanisms the debug world already uses: a rule sets a body register while the
body stands in a reach box (the lift's call plates, `worlds/gallery/building/lifts.puck`),
an input-mode family selects on that register, and a binding overlay keyed on
it declares the context button as the verb, with static text. No world rule
calls an account verb: the seat's own press does, under its own principal.

**Rejected.** Making `identity.create` bindable would let a binding name a
document id and a colour of its choosing. A rule effect that creates or
selects characters would let a world choose who a player is without the
player's press. A creation screen outside the world is the shell the owner
ruled out.

**Engine and standard.** Engine: the three verbs. Standard: the offer list's
shape and the walker offer. Debug world: the pavilion's plinth, pedestals and
ring, and the Moth offer.

**Determinism.** The verbs are taped seat commands. Their account effect is
outside simulation; their simulation effect is a seat binding a different
identity or an avatar install (gap 4), each taped.

**Authority.** Local seats only: a remote peer's or an addon's command cannot
create or rename on this host's account.

Text entry needs the UI plan's grapheme-safe fields (its step 4). Until then a
new character keeps its default name, and the console's `identity.rename`
renames it.

### 4. A character claims a look and a kit; a world clamps

**Design.** The identity gains an avatar claim: one avatar module named by
content identity (its package's content hash and the module's export), which
carries the looks, kits, assignment and body registers the module exports, as
the walker and the Moth do (`worlds/standard/walker.puck`,
`worlds/gallery/avatars/moth/contract.puck`, both through the standard player
module's `seatDefaults.avatars`). The existing rate claims stay; they refine the
claimed kit and are clamped by its envelope in `ResolveMoveSpeed`, as now.

A body wears an installed module's rows exactly while its identity claims the
module: the install puts the module's selectors ahead of the world's own,
guarded by the module's key (`WorldRowSelector.Avatar`), with a marker
selector giving the born kit and look to a wearer whose registers name no
case. So a hundred visitors with one avatar share one set of rows, and a
body whose identity claims nothing, or another module, is never selected by
them. A module whose looks read rows it does not carry (a world state row its
rules write, a dynamics row) fails the destination's validator and is
substituted, never refused.

Each world authors an admit policy over claimed avatars, evaluated in order:
- `accept` installs the claimed rows under the world's envelopes (speed, jump,
  collider extent, and cost: the look's bake work and bytes from creation
  stats);
- `restyle` keeps the kit and replaces or re-materials the look by an authored
  rule (a painterly world recolours every visitor);
- `substitute` gives the visitor the world's own avatar.

A world never refuses a player for the avatar: a policy that admits nothing
substitutes. The standard authors `accept` with envelopes sized to its walker,
so a world importing the standard takes characters as they are, the same
choice it makes for companions
([accept by policy](../decisions/companions.md#a-world-may-accept-visiting-drivers-by-policy)).

At arrival the policy is a pure function of the claim, the policy and the
destination's own measurement of the claim's cost. The result is installed by
a taped mutation that adds the module's rows to the world's kit and look
tables, namespaced by content hash, deduplicated so a hundred visitors with one
avatar add one set, and the arriving body is assigned the installed kit. The
body registers the assignment selects by (the Moth's `suit`) already cross
with the body (`WorldBodyTransferState`). Meshes for the look bake at the
destination from the creation by content identity: derived products, cached,
never carried.

**Rejected.** The visited world choosing everything (today) contradicts the
ruling. Carrying only a colour is too weak to be a look. Carrying baked meshes
makes a derived product the truth. Carrying a driver's code is refused for the
reason [companions](../decisions/companions.md#code-never-crosses-the-destination-decides-what-runs)
gives; motion programs and creations are data and travel.

**Engine and standard.** Engine: the claim field, the admit evaluation, the
install mutation and the cost measurement. Standard: the policy vocabulary's
default (`accept`), the envelopes and the walker. Debug world: the Moth.

**Determinism.** The install is taped, and the arrival record pins the resolved
avatar's content hash, so a replay reads the installed rows from its tape or
checkpoint and never the account. Clamps are fixed-point (`FixedMotionScalarEnvelope.Clamp`).
Look choice is presentation; the kit is simulation and enters at one boundary.

**Authority.** The destination decides, from what it can verify (the cap-trust
rule): it measures the creation's cost itself rather than trusting a claimed
figure.

### 5. The account catalog every launched world reads

**Design.** The state root's `owned-worlds` directory is the account, opened
once per process by one `WorldOwnedWorlds` that the boot row and every
instance share (built): a local seat crossing between rows lands bound to the
owned identity itself (`WorldTransferEscrow.ArrivingProfile`), so a character's
facts written in the garden are in the same document the hub reads, without an
adoption on return. Adoption (`WorldOwnedWorlds.TryAdopt`) remains for a body
coming home from another host. A second process on the same root takes the
account read-only and says so. A world's checkpoint embeds no owned document, so
restoring the garden's image or seeking its history cannot roll back a character
the hub also reads (I14).
The catalog is derived by enumerating the directory, as now; it keeps no index
file to drift from it. Cloud sync (`storage.push`, `storage.pull`) becomes
automatic: pull at launch, push after quit's final write (H15), keeping its
stale-writer refusal.

**Rejected.** Per-instance catalogs with copies made on transfer keep two
copies of one character, and copies drift. An account document above the
worlds contradicts the model, which has no tier above them. A server-side
account service would break offline play.

**Engine and standard.** Engine only: storage is mechanism.

**Determinism.** The catalog never enters a simulation directly. A world sees
an identity's projection at bind or arrival, and a hub that shows the
account's characters or places receives them as a taped submission (gaps 3 and
14).

**Authority.** The host holding the account holds every identity's title. A
world on another host is a custodian whose writes are submissions admitted by
`Decide`; adopting them on a remote return is the deferred half of
[joining](../architecture/worlds.md#joining-authority-and-admission), built in
H14.

### 6. What a player save holds beyond the identity

**Design.** The desktop host assigns `WorldInstanceHost.DurableImages`
(unassigned anywhere in `src/` today). One writer places each image by the
world's durable identity, under a root its scope key chooses:
- `user`: under the account, beside the identity's document, since the
  identity is the user ([scope](../architecture/worlds.md#durability-scope-and-generation));
- `global` and `group`: under the state root's image store, the host's;
- `ephemeral`: no image.

Images are written when a row stops (the existing stop path,
`WorldInstanceHost.AdvanceStop`), when the session quits, and on the
engine-time cadence the silo already uses
(`WorldAuthorityCheckpointCadenceCounter`), so a crash loses at most one
cadence. Activating a persisted destination restores its image onto the row
its current source built. The identity, the location, what an image holds,
the restore and the writes are designed in [durable images](#durable-images),
which a builder reads before H7. The hub is resolved the same way (gap 9), so
its persistence is whatever its manifest declares.

So a player save is the account directory: the identities and the images of
the player's own places. On a desktop the player is also the host, and the
host's images of global worlds sit beside it. Nothing here rewrites a source:
`world.save` (`WorldMutationCommandModule`) stays the author's save.

A character's progress in a world lives on the character, in that world's
package namespace. The template's visitor policy lets each package write only
durable slots and facts it qualifies with its own namespace, as an aliased
import already qualifies a state row's name; one authorisation on `Decide` and
on `WorldOwnedWorlds.TrySetFact` (the door rule effects and `identity.fact.set`
share, which never consults `Decide`) checks the namespace against the
executing document's package and refuses a class the template marks
home-scoped (H9; [the decision](../decisions/worlds-and-federation.md#what-a-visited-world-may-write)).
Worlds of one package (rulepush's
overworld and levels, `experimental/worlds/rulepush/rulepush.puck:47`) share
one namespace, which is what lets an overworld gate read its levels' wins.

The checkpoint today carries the whole compiled definition
(`WorldServerCheckpoint.DefinitionJson`) and its undo base, which the source
re-derives. An image carries what cannot be derived: the source's content
identity, the journal's mutations, the continuation and the durable rows.
Measurement M1 settled that the format change is needed and in which step
([what an image holds](#what-an-image-holds)).

**Rejected.** A separate "save game" snapshot of chosen rows is a second
persistence mechanism beside the checkpoint. Persisting through `world.save`
rewrites sources and refuses on the debug world today. Persisting only the
identity (today) loses every player-owned place.

**Engine and standard.** Engine: the writer, its locations, the cadence and
restore, and the namespace check. Standard: the visitor policy in the identity
template, and each world's durability declarations.

**Determinism.** An image is a checkpoint, and a restore is the existing
restore. A replay of a session that began from an image starts from it as its
keyframe, named by content hash.

**Authority.** Only the authority writes a world's image. A `user`-scoped place
on someone else's host is persisted by that host, keyed by your platform user
id; it is not on your machine.

### 7. Machine save RAM

**Design.** A machine's battery RAM is part of the machine's state, and the
checkpoint already captures machine cores (`WorldPersistence.TryCaptureCheckpoint`,
`IWorldMachineCheckpointHost`), so it persists in the image of the world that
owns the machine (gap 6): the whole core in the image's exact continuation,
and the battery alone in its durable layer, keyed by machine name, so a save
outlives an edit to the world around the cabinet
([batteries](#batteries-h8)). Each machine row authors a persistence mode,
with the default in the standard's cabinet module:
- `resume` restores the whole machine from the image (a save state);
- `battery` restores the image, then power-cycles the machine keeping only its
  battery RAM and persistent clock, as a real cartridge does;
- `none` starts fresh on every activation.

`MachineCreationRequest.SavePath` (`MachineCreationRequest.cs:22-27`) becomes
the battery image as bytes in, and the host reads the core's external RAM at
capture. The cores' own file I/O (`HumbleGamingBrickCore.FlushSave` and
`LoadBatterySave`, over `BatterySaveFile`, and whatever the
other three engines that take `savePath` do with it) is deleted, and with it
the wall-clock stamp `FlushSave` writes and the load already ignores. Operator
verbs import and export a `.sav` for a real cartridge, unbindable.

Who owns a save follows who owns the world: an arcade cabinet in a global
world is the host's, and a console in the player's own place is the player's.
A handheld the character carries between worlds is an identity record; its
RAM rides with the record, a follow-up once records carry machine state.

**Rejected.** Setting `SavePath` to a file per machine adds a second store
beside images, keeps file I/O and a wall clock inside a deterministic core,
and tears on a crash mid-flush. A per-player save for every machine is wrong
for a shared cabinet, which has one RAM.

**Engine and standard.** Engine: the modes, the byte-carrying request, the
capture. Standard: the cabinet module's default mode.

**Determinism.** The battery image enters at power-on as a configuration input
(the core already names it one, `HumbleGamingBrickCore.cs:277-279`), pinned by
the checkpoint the run starts from.

**Authority.** The world's authority steps the machine and writes the image;
replicas never write.

### 8. A player-reachable leave and quit

**Design.** `player.travel <destination>` is bindable. Its traveller is the
pressing seat's body and its source is the instance that body stands in; it
takes neither as an argument. Its destination is a name the source world
offers or `hub`. It queues the same transfer `world.transfer` queues
(`WorldInstanceCommandModule.cs:360-362`), so Drive over the body, reservation
before detach, admission, companions and crossings all apply unchanged, and
each refusal is named.

A world offers a destination by marking its `destinations` row as offered to
players. The hub may mark rows as offered session-wide: every world the
session launched then lists them in its menu, unless that world clamps
session offers, so the release claims swapping and each world clamps it.

Quitting stays with the host. No bindable verb quits: the menu's Exit to
desktop, an entry the engine composes into every menu (gap 12), stops every row
(writing their images) and then exits. So a visited world that binds every
control cannot quit anyone's game, and no world can hide the way out.

The gates are the ones every bindable command passes: the vocabulary gate, the
pressing seat's principal, Drive over its own body and the destination's
admission.

**Rejected.** Making `world.transfer` bindable would let a binding move any
body from any instance to any path. Making `quit` bindable would let a world
document end the host process (I6). Leaving only by doors fails the ruling,
which puts exit in the menu.

**Engine and standard.** Engine: the verb, the offer marks and the clamp.
Standard: the menu's own items. Each world: what it offers.

**Determinism.** `player.travel` is a taped seat command, and transfer
handshakes are already checkpointed host state. Quitting is outside
simulation.

**Authority.** The source authority departs the body and the destination
admits it. If the source is on another host and unreachable, exit to hub is
the player's own recall under the custody protocol
([recall and release](companion-redesign.md#55-recall-and-release)): the
identity re-embodies at the hub from its last committed image at a new epoch,
the player is told what was lost, and the stale embodiment retires when its
custodian next hears from home (H14).

### 9. What "the menu" is: the hub

**Design.** The package manifest's entry world is the hub, bound to the
reserved destination `hub`. It resolves like any destination, with the
durability and scope the manifest declares, and always locally: the hub's
document ships in the release package, so no network is needed to reach it. A
shared online hub (the silo's instance owned by the platform's public-content
identity, [play decisions](../decisions/play.md#the-game)) is a `global`
destination the local hub offers, not the session's `hub`. Booting is a travel
into `hub` from nowhere, so the boot row is a resolved instance and boot and
exit share one path. `--entry` (`src/Puck.World/Program.cs:72-75`) stays an author's tool for
booting another world of a composition.

In the debug world, the debug world is the hub: its lobby is the arrival, the
painting wing is the first world list (the garden and night paintings), and
the studio pavilion is the character place.

**Rejected.** A shell outside every world, which the owner ruled out. Binding
`hub` to the online instance, which makes exit depend on a network. A menu room
in every world, one copy per world.

**Engine and standard.** Engine: the reserved name and boot as travel. The
release: its hub document.

**Determinism.** The hub is an ordinary world, and arrivals in it are taped.

**Authority.** The local host is the authority of the hub `hub` names.

### 10. Pause is a world policy

**The ruling** ([play decisions](../decisions/play.md#the-game)): local and
co-op play pause by default; a world authors a policy of `none`, `local` or
`shared`; a persistent world (the MMO) never pauses, and a world it federates to
may allow pausing, so an instance's run can be less stressful.

**Design.** The policy is an authored member of the world's `simulation`
section with a neutral engine default of `none`; the standard and the world
choose (the debug world authors `local`; an instance that lets any player pause
for everyone authors `shared`, with whatever limits it authors as rules over its
own state). The engine adds no menu concept: the policy names the state row
whose nonzero cell for a local seat's body asks for a pause (the standard's
`menuOpen`), so any author's pause trigger works the same way.

`Local` holds when, across every instance this host runs, no network peer is
admitted (`world.peers`), no traveller has arrived from another host, the seat's
world is locally authoritative, and no external participant (an MCP Participant)
is embodied. It is computed each frame from the population, never latched.
Companions and other authored bodies do not count: they are not players
([companions](../decisions/companions.md#the-owners-rulings)).

- `none`: the request never holds anything.
- `local`: a seat's request holds every instance this host runs while `Local`
  holds, solo or couch co-op alike.
- `shared`: a request from any player in the world holds it for everyone, a
  session shared over a network included; the author's rules decide who may
  request it and for how long.

The hold is derived: every instance this host runs holds its accumulator
exactly while a request stands and the policy admits it. It uses the lever
`world.rate pause` arms (`WorldInstanceHost.TryPause`, `WorldInstance.IsPaused`)
as a second hold reason beside the operator's, under one stated rule: an
instance steps when no reason holds it. Presentation clocks (`world.timeline`)
and audio follow the hold. If a peer connects while the request stands under
`local`, the hold lifts that frame; admission never waits on a pause.

Where the policy does not admit the pause, the menu opens while the world runs.
Opening it releases the seat's held input, so the body stands idle rather than
walking on a held stick ([switching releases
input](../decisions/input-channels.md#switching-releases-input)).

**What exists and what is built.** `WorldInstanceHost.TryPause` and `TryResume`
are the lever, an operator verb (`world.rate pause|resume`) that refuses a
rate-0 world; `WorldSimulationDefaults` (`rateHz`, `stepsAt`) is the section the
policy joins. Nothing else exists: no policy member, no request row, no `Local`
derivation, no derived hold and no presentation-clock hold. The build is the
schema member and its validator and `puck schema --bootstrap` products, the
`Local` derivation, the per-frame hold in `WorldInstanceHost`, and the debug
world authoring `local` with its `menuOpen` row. It spans the schema, server and
presentation projects, so it is its own step (H6), and until it lands the menu
never pauses a world.

**Rejected.** Pausing only the seat's own instance leaves the rest of the
session (the hub behind a painting, a companion's world) running in a session
that is supposed to be paused. A flag set on open goes stale when a peer joins.
Stopping the tick thread stops network and loading work the host still owes.
Naming the menu in the engine makes a second implementation of what a policy row
expresses.

**Engine and standard.** Engine: the policy member with its `none` default,
`Local`, the hold and its refusal in a shared session. Standard: the request row
(`menuOpen`) and the `local` choice. Each world: its policy.

**Determinism.** A hold inserts no step, so state at every tick is unchanged.
The tape already records the boot row's pause and resume as ordered rate-lever
events (`WorldRateCommandModule`); the menu hold rides the same event, and H6
checks the state hash with and without a pause.

**Authority.** The hold is refused under `local` whenever a person on another
host shares any world this host runs, so no one's world stops for someone
else's menu.

### 11. Menu routing

**Design.** The menu is an ordinary binding of the standard, not a host
reservation. The standard's `menuPlay` overlay (`worlds/standard/menu.puck`)
binds the pad's Menu button (`gamepad.start`), the keyboard's Escape
(`keyboard.escape`) and I to the `menu` channel on the resting page, and the View
page's West (LT+X) beside them. A press opens the menu for the pressing seat and
the next closes it, as `cancel` does. An author overrides or replaces these rows
by id like any other binding, so no always-active plane answers them, no `menu`
verb exists and `BindingProfile.Compile` refuses neither source.

An engaged machine reads the pad's Menu button as its own Start, and the owner's
ruling ([play decisions](../decisions/play.md#the-game)) is that a tap is Start
and a hold of about a second opens the menu. The overlay binds the button to
both `menu` and `start`; the seat's input mode offers `start` at a machine and
`menu` elsewhere. The hold is a rule of `menuPlay` over the `start` channel: a
press arms a due tick (`schedule menuHoldDue in hold`), and a seat still holding
`start` when it passes toggles the menu through the same writes the menu key
makes. The menu family stays offered at a machine, so its pages take the seat's
controls and `cancel` closes it. Reading the held level, never a per-seat input
history, keeps the rule one sweep over `$players`.

What the rule cannot do is withhold Start from the machine during a hold: the
machine reads `start` on the press. Sending Start on a tap's release and nothing
on a hold needs the input layer to decide before the seat submits, and a
held-for-time term the pattern matcher does not have (a pattern stage is
satisfied only by an event) running on the seat's own host: the matcher runs in
the authority today (`WorldInputOwner`, `WorldRuleHost`). That engine step
remains (H4b); the tap-versus-hold decision it makes is two input patterns in
one consumption group, ticks and never a wall clock.

The standard's `start` row keeps Enter and the overlay re-binds the pad button
to it. The tabletop's cancel row keeps Escape because a seated seat's mode
offers `cancel`, not `menu`.

View (Select) stays bindable. An unmapped pad's first touch, Menu included,
joins it to the roster as any first touch does (`PlayerRoster`).

**Rejected.** Reserving Menu and Escape to a host plane with a compile refusal:
the owner ruled that the journal is the menu, so the reservation protected a
second menu that no longer exists. The pad's guide button: the platform overlays
(Steam, Game Bar) take it first.

**Engine and standard.** Engine: nothing today; H4b adds the layer that
withholds a hold's Start. Standard: the overlay's rows, the hold rule, the
channels (`worlds/standard/inputs.puck`) and the families.

**Determinism.** Binding resolution stays input-side; the hold is a deadline
cell the rules own, replayed with the tape.

**Authority.** Per local seat.

### 12. The menu

**Design.** There is one menu, and it is the standard's data: its entries
(Resume, the swap entries a world refines by id, settings later) and its look,
styled by the skin, refined by id or replaced by any author. The engine
composes two entries into every menu after the authored ones: Exit to hub
(`player.travel hub` for the opening seat) and Exit to desktop (stop every row,
writing its image, then exit). The validator refuses an authored entry under
their reserved ids. A world that authors no menu gets one holding Resume and
those two, drawn in the neutral theme (`WorldThemeSection.Default`). The menu
is the surface the UI decisions call the host menu
([UI decisions](../decisions/ui.md#drawing-screens-and-mods)): the Mods
surface, settings recovery and focus recovery that decision lists are later
engine entries of this same menu, never a second one.

Opening the menu takes its seat's input focus through the release the seat
console already uses (`IInputFocus`), so the game sees every held input
released: the body stands idle, a drag in progress cancels, and the `menu` verb
stays answerable as a focus-exempt command, as `console` is.

**Rejected.** A host-owned escape beneath an authored menu is two menus for
one job, which the owner ruled overcomplicated. Letting the authored menu carry
its own exit entries lets a world omit them.

**Engine and standard.** Engine: the composition, the two entries, the neutral
fallback and the focus release. Standard: everything else.

**Determinism.** Outside simulation; Exit to hub is `player.travel hub`, taped
like a bound press.

**Authority.** The menu acts only for the local seat that opened it.

### 13. The UI tree, and the interim

**Interim.** The standard authors the menu's entries as a document row (a
label and a bindable command each) for its pages. The
engine draws the menu through its bespoke overlay path, as the console and
toasts draw, from the theme's tokens, with the composed entries last. Its
navigation keys are the engine's until the tree, as the console's editing keys
are.

**On the tree.** Once the UI plan's steps 3 and 4 land (the tree, runtime
collections, focus and pad navigation, [the UI plan](ui.md)), the menu becomes
a tree document whose swap list is a runtime collection of offered
destinations, mounted under a host root that no world or mod namespace
reaches, so the composed entries stay where no author can remove them. The
bespoke overlay draw is deleted in that change.

### 14. Hub attachment and player-driven hubs

**Design.** Everything the hub launches is a destination row in the hub, from
three sources:
- the release's worlds, authored in the hub document;
- the account's owned places, which reach the hub as destination rows through
  a taped mutation at arrival and on change (the account enters a simulation
  only so);
- other players' hubs, reference rows naming a federated address, from an
  invite now and from the finder later.

A player hub is a world the player owns, built from a standard `hub` module (a
gallery whose frames are portal compositions, display plus transfer,
[portal composition](../architecture/worlds.md#portal-composition)), edited in
build mode, and hosted by its owner's host as a listen server (`host.listen`)
or by the silo. Visiting another player's hub is a transfer like any other;
its offers are its owner's, and exit to hub still returns you to your own
session's hub. A gate in a hub reads the visitor's facts, as the rulepush
overworld's does (`experimental/worlds/rulepush/hub.puck:63-70`), and the
[port inventory](port-experimental.md#2-seamless-topology-and-carried-identity) already names the
debug world's first such gate: the night field awards a fact and a hall door
opens on it.

**Rejected.** A world list drawn outside the world contradicts the ruling that
it is a place in the hub. An engine list of release worlds bakes a design into
code. A player hub as a different kind of thing from a world needs a second
hosting path.

**Engine and standard.** Engine: owned places as taped destination rows,
federated references. Standard: the `hub` module. Debug world: its painting
wing as the release list.

**Determinism.** Destination rows enter as taped mutations; remote visits are
federated transfers with taped departures and arrivals.

**Authority.** The owner's host is the authority of the owner's hub. Visiting
grants no Mutate; building in someone else's hub is a grant its owner issues.

## Durable images

This section decides what a durable image is, where it lives, what it holds,
how it is restored onto a source that may have changed, and when it is
written. It replaces the image half of gap 6, settles measurement M1 and
expands H7 into the steps at the end. The first build keyed images by instance
name and installed the image's own definition; its review found five highs,
answered one by one [below](#the-first-builds-review-answered). A builder
reads this section and the code it names, and builds the steps without
re-deciding anything here.

### The decision in one page

- **A persisted world's durable identity is `WorldDurableIdentity(scopeKey,
  document)`**: the resolved scope key (`WorldSessionResolver.GlobalScopeKey`,
  `user:<id>` or `group:<id>`) and the referenced document's canonical
  identity, the same string the host already threads into the resolver
  (`WorldInstanceHost.CanonicalDocumentIdentity`). A door's name is the source
  document's name for the door, not the world's identity: two doors to one
  document in one scope reach one world, whether it is running (adoption) or
  not (one image). Durability is implied; an ephemeral or raw-started row has
  no durable identity.
- **The image's location is a pure function of the identity**: the store root
  the scope kind chooses, then a directory named by the content hash of the
  identity's key (`sha256-64`, sixteen lowercase hex digits). No author-spelled
  name reaches the filesystem, so case folding cannot collide two worlds, and
  the header inside the image repeats the identity, so a read refuses an image
  that names another world.
- **An image holds a header, a continuation and durable rows**, never a
  definition to install. The continuation is the authority checkpoint, exact
  against the source and the build it was captured under. The durable rows
  are the arena's own section form, the shape `world.save` folds and a boot
  seeds from, and they are what survives a changed source.
- **Restore is one ladder behind one door.** The row is built from its
  current source; then the exact continuation applies when its key matches,
  else the durable rows apply through the arena's admission door, else
  nothing. Every refusal sets the image aside and continues down; nothing
  half-applies, because the restore core prepares everything that can refuse
  before it applies anything.
- **Images are written** when a stop is accepted and when it completes, at
  quit for every row whose final image has not landed, and on the engine-time
  cadence. Only the authority writes.
- **The boot row carries its identity from `AdmitBoot`** and keeps no image
  until H3 makes boot a travel into `hub` and the manifest declares the entry
  world's durability.

### Identity and location

The row's `Durable` property on `WorldInstance` is its `WorldDurableIdentity`,
or `null` for a row no persisted destination reaches. `TryStartCore` assigns it
from the resolution that starts the row, `AdmitBoot` assigns the boot row's
(the boot document's identity, `GlobalScopeKey`), and nothing reassigns it.
The identity's key is netstring-composed, as `WorldSessionResolver.MintInstanceName`
composes an instance name, so two identities never spell one key.

The row's identity, not the resolver's cache, is what the store and the host
read:

- **Adoption generalizes "return means home".** The origin scan
  (`WorldInstanceHost.TryFindRunningInstanceByOrigin`) matches a running row by
  document path alone, so a global door and a user-scoped door to one document
  adopt each other's row today. It becomes a lookup by durable identity over
  each row's `Durable` identity: a persisted resolution whose identity a running row
  already carries adopts that row (`WorldSessionResolver.TryAdopt` installs the
  door's cache entry as now), and otherwise starts one. The resolver keeps its
  per-door cache and generations; the host keeps the one map from identity to
  row.
- **Retirement touches the resolver only.** `Retire` still calls
  `NotifyInstanceRetired` for the door's cache; the store never asks the
  resolver whether a row keeps an image, so a failed activation that retires
  and restarts under the same identity keeps writing.
- **The seed ladder's instance rung is the identity's key** for a persisted
  row (`WorldDefinitionLoader.TryLoadFileForAdmission`'s `instanceIdentity`),
  so the document's draws are a function of (document, durable identity, draw
  history) and the same world drawn through the boot row and through a minted
  row is one document.

Store roots, by scope kind:

- `global` and `group`: `<state root>/images/<hash>/`, the host's.
- `user`: `<account>/<identity-id>.images/<hash>/`, beside the identity's own
  `<identity-id>.world.json` in the account directory (`WorldDocumentName.For`;
  the suffix is within `SafeName.MaxSuffixLength`), outside the catalog's
  `*.world.json` glob, so an identity's places travel, sync and are disposed
  with it. The disposal and quarantine paths of `WorldOwnedWorlds` move the
  images directory with the document (H7a).
- `ephemeral`: no store.

Each directory holds `image`, published through the one durable-publication
primitive, `AtomicFile.WriteAllBytesDurably` in `Puck.Confinement`: the bytes
are staged beside the destination, flushed to stable storage and renamed over
it with a durable rename, and a directory the write created is flushed too. A
crash at any point leaves the previous image or the new one, never a torn one,
and an image the host has acknowledged is on the disk. A bare `File.Move` is
not that: it omits the write-through the rename needs
([the launcher's durable publication](../reference/install-record.md#durable-publication-u04-u05)
gives the ordering and the reason), so the image store builds no second file
publication. Each directory also holds at most one `image.refused`, the last
image a restore set aside, kept as evidence and overwritten by the next
set-aside through the same primitive.
`world.instance.status` echoes a row's identity, hash and path, and
`world.image.discard <instance>` sets a row's image aside by hand, so an
author who wants a clean start has a door that is not deleting files.

The document identity in the key is the canonical absolute path the resolver
already uses. It is deliberately machine-local during development: two
worktrees sharing the per-user state root keep separate images of their own
gardens. Account sync (H15) maps the package root when it pushes and pulls,
and the header carries the components it needs for that.

### What an image holds

The file is one envelope, versioned by `WorldAuthorityCheckpointCodec.SupportedVersion`
as the checkpoint is, with three parts:

- **The header**: the durable identity; the source hash, which is the chain
  content hash the loader computes for the composed source
  (`TryLoadFileForAdmission`'s `contentHash`, which `TryStartCore` discards
  today); the continuation key; the authority identity the row ran under; the
  completed tick and engine ticks; whether an explicit stop was in progress;
  and the row counts, so a listing needs no decode.
- **The continuation**: the `WorldAuthorityCheckpoint` the codec encodes,
  with the row's host slice (`WorldInstanceHost.CaptureRow`) and without the
  owned-worlds section (I14; H2 lands first). In H7a to H7d the embedded
  `DefinitionJson` and `BaseDefinitionJson` remain in the bytes as witnesses
  of what the continuation was captured against, and no restore path installs
  them (I15); H7e removes them from the codec for every consumer.
- **The durable rows**: a `WorldStateSection` made by the fold `world.save`
  already uses (`WorldSessionCapture.CaptureState`: `StateArena.ToRows`,
  `ToPools`, `ToPairPools`), with every cell's clock cleared so a timed cell
  restarts at the activation it is loaded into rather than at a tick of the
  run that wrote it, plus each machine's battery image keyed by machine name
  ([batteries](#batteries-h8)).

The continuation key is (source hash, the module version id of the assembly
that owns the checkpoint codec, the machine catalog fingerprint). Under the
SDK's deterministic compilation the module version id is a pure function of
the build's inputs, so "the same build" needs no list of which engine changes
alter a compiled layout; a rebuilt engine drops to the durable rows, which is
the loss a development loop can afford, and a shipped build matches itself
run after run.

**Measurement M1, settled.** A probe over the lane's Release assemblies (a
scratch project, not committed; its method, command and output are in the
commit message that lands this section) booted each world
in-process, stepped it 120 ticks, captured and encoded its checkpoint, and
measured the parts by encoding the same checkpoint with a part emptied:

| World | Image | Embedded definition | Undo base identical | Arena section | Population entries | Addon bytes |
|---|---|---|---|---|---|---|
| `experimental/debug-world/garden.puck` (prior art) | 886,298 | 353,491 | yes | 14,115 | 32 | 0 |
| `experimental/debug-world/night.puck` (prior art) | 323,333 | 310,314 | yes | 10,186 | 0 | 0 |
| `worlds/debug/debug.puck` | 35,106,108 | 13,017,151 | no (a second 13 MB) | 706,342 | 557 | 1,360,199 |

The derived documents are 40% of the garden's image, 96% of the night's and
74% of the debug world's, which is also the boot row's cadence write once H3
makes it a persisted row. The probe also showed that the live definition's
compact bytes equal the loaded source's for the garden and the night field
but not for the debug world, with an empty journal in every case: the live
document is rewritten by state-derived projections outside the journal
(`WorldDocument.InstallPlacementProjection`, `WorldServer.BindArenaDocument`,
`WorldServer.MachineOperation`'s candidate definition), so the live bytes are
not a derivable pin and the continuation key pins the source and the build
instead. Capture time is a timing question for the lead's quiet window; it
does not decide the format.

The durable-row carrier was checked the same way. The garden's 131 stored
cells across 25 rows, the night field's 110 across 15 and the debug world's
14,025 across 469 all loaded into a fresh server of their own source through
`StateArena.TryLoad` with zero cell, cursor or phase differences, clocks
stripped or kept. Loaded into a fresh garden, the night field's 15 rows (the
standard's shared rows) were all admitted, and the debug world's 469 rows
were partitioned by the same door into 15 kept and 454 dropped, each dropped
row named by the arena's own refusal ("row 'solitaireKlondikeCards' is not a
document row this arena's catalog declares"). A whole-list load refuses on
the first such row, which is why the ladder admits row by row.

### The restore ladder

`RestoreImage(row)` on `WorldInstanceHost` is one private method with two callers,
`TryStartCore` after `Admit` and `AdmitBoot`, over a row its source has just
built and nothing has stepped. Its tiers, in order:

0. **Read.** No image: the row starts clean. An image that does not decode,
   whose header names another identity, or whose envelope version is not the
   codec's: set aside, clean start, one narrated line naming the reason.
1. **Exact continuation**, when the header's continuation key equals the
   row's (the source hash the load just computed, this build, this catalog).
   The journal's mutations re-apply in order through
   `WorldPersistence.TryApplyJournalTailMutation`, the door the silo's tail
   recovery already uses; a refusal names the entry and falls to tier 2. Then
   `RestoreContinuation(checkpoint)` restores every section over the row's
   live definition and compilation, with the source's definition as the undo
   base, and `RestoreRow` installs the host slice. The deal memos are reset
   (`WorldTick.ResetPlacementDeals`) so the first sweep re-derives every
   projection from the restored rows, and `EndUnobservedSessions` lets this
   activation's screens observe afresh. The row resumes the authority
   identity the header names, as the silo's activation does
   (`WorldPersistence.FromCheckpoint` with no override), so its forwarding and
   in-doubt records still name their authority and its incarnations stay
   unique through the restored population generations.
2. **Durable rows**, when tier 1 does not apply or refused. Each row of the
   section is offered alone to `StateArena.TryValidateLoad`; the admitted set
   loads once through `TryLoad`, and every dropped row is narrated with the
   arena's reason. Batteries apply by machine name ([H8](#batteries-h8)). The
   journal, population, escrow, grants and host slice do not apply: they are
   keyed by body index, kit index and generation, which a changed source does
   not preserve. Custody the image holds (titles abroad, in-doubt transfers,
   forwarding records) is narrated as lost, by incarnation and custodian; the
   custody protocol's recall is the recovery
   ([recall and release](companion-redesign.md#55-recall-and-release), H14).
   The row takes a fresh `LifetimeAuthority` name, since the earlier lifetime's
   incarnations may still be abroad.
3. **Clean.** Nothing applies; the row runs its source.

Every refusal inside tier 1 or 2 sets the image aside and continues to the
next tier through the same code path; there is no second fallback door and no
recursion into `TryStartCore`. The one exception filter lists the refusals
the restore doors document, `InvalidDataException` included, because
`WorldDefinitionSerialization.DeserializeForAdmission` wraps admission
refusals in it and it is an `IOException`, which the first build's filter
missed. Addon attachment and machine restore sit inside the same tier, so
their refusals take the same path.

What makes a refused tier harmless is the restore core. Today
`WorldPersistence.RestoreCheckpointCore` validates most sections before it
mutates and still throws after `AdoptDefinition` for a retained-turn, replay
scope or search refusal, which would leave a live row half-restored. H7b
splits it into a prepare phase that returns every refusal by name and an
apply phase that cannot fail, the shape `StateArena.TryLoad` already has
("every refusal is decided before one byte moves"). A history seek
(`WorldHistory.Seek`) inherits the same atomicity.

### Writes

- **Stop**: unchanged in shape. The accepted stop writes an image whose host
  slice says `Stopping`, so a restart resumes the stop; the final image is
  written once the row is frozen for retirement, and `AdvanceStop` marks the
  row's final image as landed immediately before `Retire`. That mark has one
  writer.
- **Quit**: every row that keeps an image and whose final image has not
  landed writes, frozen or not. A frozen row whose final write failed
  transiently therefore gets its final image at quit instead of being skipped
  for being retired.
- **Cadence**: each row that keeps an image counts its own steps on a
  `WorldAuthorityCheckpointCadenceCounter`, as the silo's rows do; an armed
  request is honoured at the next boundary and stays armed across a refusal,
  which narrates once per distinct reason.
- A write captures under the authority gate: `TryCaptureCheckpoint` for the
  continuation, the `world.save` fold for the rows, the battery export for
  each machine; then encodes and moves the file into place. The boot row's
  write path is the same method; only the identity's `KeepsImage` flag gates it until H3.

### User scope

A `user`-scoped image belongs to the identity named in its scope key and
lives beside that identity's document, so the account directory is the
player's whole save: characters and their places. Two characters hold two
images of one `user`-scoped destination because their identities differ in
the key. A second process on the same account takes it read-only (I2) and
writes no image under it.

### Batteries (H8)

The machine host captures each named machine's battery bytes beside its
runtime image, and the durable rows carry them keyed by machine name, engine
identity and content hash of the cartridge. `MachineCreationRequest` takes
the battery as bytes in place of `SavePath`; `HumbleGamingBrickCore.LoadBatterySave`
and `FlushSave` and their counterparts in the other engines go, with the wall
clock `FlushSave` stamps. The modes of gap 7 then read: `resume` applies the
whole core from the exact continuation when tier 1 applies and the battery
alone otherwise; `battery` applies the battery alone in either tier and
power-cycles; `none` applies nothing. A battery whose machine name, engine or
cartridge hash no longer matches is dropped and narrated like a row.

### Rejected

- **Keying by instance name** (the first build): the name depends on which
  door minted it and on adoption, and it is an author's spelling, so a
  case-folding filesystem collides two of them.
- **Keying by destination name**: two doors to one document would be two
  worlds while stopped and one while running, since adoption already resolves
  by document.
- **Installing the image's definition**: a retargeted destination or an
  edited source is silently replaced by the saved document, and a derived
  product becomes the truth ([decision](../decisions/engine-design.md#a-derived-product-is-a-cache-never-the-truth)).
- **Pinning the live definition's bytes** for exactness: measured not
  reproducible from the source and journal (projections rewrite the live
  document outside the journal).
- **A layout key enumerating the compiled shapes** (arena descriptors, kit
  order, field regions, machine inventory) in place of the build identity: a
  list every layout-affecting change must remember to extend, which is an
  invariant kept by convention ([hazards](../development/hazards.md#an-invariant-kept-by-convention)).
- **Rebasing the index-keyed sections** (population by kit index and slot,
  escrow and forwarding by body index) onto a changed source: they have no
  stable identities to rebase by, and a wrong rebase seats a body in the
  wrong kit silently.
- **Carrying cells with their clocks** across a source change: a clock names
  a tick of the run that wrote it, and a fresh activation starts at zero.
- **A separate save-game format**: a second persistence mechanism beside the
  checkpoint and the arena's section form.

### The first build's review, answered

The adversarial review of the first build (kept in the lead's scratch as
`durability-review.md`) raised seven findings. Each is closed by a named
mechanism above; the deal-gate finding is outside this design and stays in
the open items.

1. *Distinct destinations overwrite one image on Windows.* The directory is
   the identity's content hash in lowercase hex, never an author-spelled
   name, and the header repeats the identity for the read to check (H7a).
2. *Adoption makes the durable path depend on activation order; the boot
   instance is skipped.* The location is a function of the row's `Durable` identity,
   assigned once and carried by the row whichever door reached it; the boot
   row carries its identity from `AdmitBoot` and the same write path, gated
   by a declared durability rather than by its name (H7a, H3).
3. *An image is not bound to its source.* The continuation applies only under
   a key of the source's content hash and the build; the row always runs the
   document its source composes; a changed source keeps the durable rows
   through the arena's own door, row by row, with every drop named (H7b,
   H7c).
4. *The deal gate admits a solid variant the load validator refuses.* Not an
   image defect; it stays filed beside the deal gate in the open items.
5. *Reactivating a stopped forwarding row rejects its image and drops
   persistence.* Tier 1 resumes the authority identity the header names, so
   the forwarding records' `SourceAuthority` matches; the store reads the
   row's identity, not the resolver's cache, so retiring a failed activation
   cannot stop later writes (H7a, H7b).
6. *Some restore refusals bypass set-aside and clean fallback.* One ladder
   with one filter that includes `InvalidDataException`, and a two-phase
   restore core, so every refusal lands in the same place and leaves the row
   as its source built it (H7b).
7. *Quit skips a frozen row whose final image failed.* Quit writes every row
   whose final image has not landed; the mark has one writer, set immediately
   before `Retire` (H7d).

### Steps

Each step lands with the mechanical check named, headless, on a fresh
`--state-dir` unless the check is about reusing one. H2 precedes H7a (the
owned-worlds section leaves the checkpoint first).

| Step | Delivers | Check |
|---|---|---|
| H7a | `WorldDurableIdentity`, the row's `Durable` identity, adoption by identity, the seed rung, the store (`IWorldImageStore`, the directory store, header, set-aside, `world.image.discard`), the status echo, the images directory moving with an identity | A test document authoring persisted global `room` and `ROOM` to two documents writes two image directories on Windows; a law over the host starts the garden's document as `manual`, resolves persisted `garden` (adopted), quits, and on a second host resolves `garden` first: `world.instance.status` names the same hash both times; a global and a user-scoped door to one document start two rows; the same document loaded under two instance names of one identity hashes to one definition |
| H7b | The two-phase restore core; `RestoreImage` with tiers 0, 1 and 3; `RestoreContinuation` over the live definition with the source as base; authority resume; journal re-application; deal-memo reset | A fault-injection law makes each named refusal fire (decode, header, admission `InvalidDataException`, `RestoreCheckpointCore` prepare, `RestoreRow`, addon attachment): the row's state hash equals a clean boot's and `image.refused` exists; the garden set at tick N, quit, relaunched on the same root and travelled to reads N; a stopped forwarding row reactivates with its record intact and `KeepsImage` still true; a world with dealt children lists the same placements after a restore as before quit |
| H7c | Tier 2: the rows fold at capture, row-by-row admission, clock stripping, loss narration | The garden's source gains a placement between two runs on one root: the row set in run one reads back in run two and the narration names zero dropped rows; a unit law loads the debug document's rows into a garden arena and reports 15 kept and 454 dropped by name; a cell with a clock restarts at the activation tick |
| H7d | Cadence per row; quit writes for unlanded final images | A World killed after its first cadence image restores the garden at that cadence tick; a store fault refuses a frozen row's final image, the fault is removed, and quit lands it (`ImageWrites` shows the final write) |
| H7e | The embedded documents leave the checkpoint codec; the tape, the history, the silo and the release transition each supply their definition | `puck test --reproduce` over a recorded tape; a history seek across a live edit; the silo's activation law; the release metadata transition law; the garden's image is under 540,000 bytes (532,809 measured without the documents) |
| H8 | Batteries in the durable rows; `MachineCreationRequest` takes bytes; the cores' file I/O deleted; the three modes | As in the build order: a committed homebrew cartridge with battery RAM on a debug-world device writes its RAM; after quit and reboot it reads it back in `battery` and resumes in `resume`; a search finds no file I/O in the four engines' hosting; `puck test --reproduce` over a run that starts from saved RAM; an edited source around the cabinet keeps the battery |

A World a tool or a scenario starts passes its own `--state-dir`
(`WorldTestBatch`, `WorldLaunch`'s state directory, the live World's start), so
no image crosses from one lane's build to another's, and every check above
that reuses a root says so.

## The identity store

The notes, inventory, quest chains and marks rest on one per-character store:
the record pools the identity's own document declares, at any capacity, written
by a world's rules and kept by the account
([owned identity records](../reference/state/worlds.md#owned-identity-records)).

- **Invariant.** An identity's records change only through `WorldIdentity.Apply`
  of a stage whose every write passed `WorldIdentityWriter.Admits` for the
  writing package. Enforced by the types: `WorldIdentityStage`'s mutators and
  `WorldIdentity.TrySetFact` take the writer, so no write exists without one,
  and the rule host builds that writer from the executing document's package.
  The guarantee stops at engine code in the process, which may write as
  `WorldIdentityWriter.Home`, as the console does.
- **Travel class.** A pool is `Home` (notes, tags, arrangement) unless
  `identity.travel` names it `Crossing` (marks, items, quest progress); only
  crossing pools enter a projection.
- **Stable keys.** A player-made entry is a pool instance named by slot and
  generation, never a generated row key, so the arena's append-only key table
  does not grow with what players write.
- **Atomic with the firing.** A rule's write lands in a stage the firing's
  journal rewinds (`WorldRuleHost`'s stage journal participant) and installs
  once the firing commits, with an award id in the same durable save.
- **Rejected.** Mirroring identity pools into each world's arena per body: it
  multiplies every pool by the body capacity and couples a character's store to
  one world's layout. Deferred delivered arms: a claim's slot must be visible to
  the next effect in the same firing.

## What is the player's and what is the world's

| State | Owner | Lives in | Crosses a seam |
|---|---|---|---|
| Name, colour, avatar claim, rate claims | the character | the identity | yes, in the projection |
| Bindings, HUD panel, seat look, chat, controller memory | the character | the identity | no; stays home |
| Facts and durable slots a package writes | the character, in that package's namespace | the identity | facts and selected records, as today |
| Records (notes, inventory, quests, marks) | the character | the identity | its crossing pools; its home pools stay |
| A `user`-scoped place's state, its machines' RAM included | the character | an image under the account | no; it stays where its authority runs |
| A global world's state, its machines' RAM included | the world's host | an image in the host's store | no |
| Body pose, momentum, registers | the world embodying it | the world | yes, as in-flight state |
| An ephemeral world's state | nobody | memory only | no |

## Build order

Each step lands on a working branch with the mechanical check named, and shows
its result in the debug world. "Interim" means the step works before the UI
plan's tree; "tree" means it waits for the UI plan's steps 3 and 4.

| Step | Delivers | Gaps | Check | Shown in the debug world | UI |
|---|---|---|---|---|---|
| H2 | What remains of H1 and H2 (the template, one account per process, the first character minted from the template, images without owned documents and the read-only second process are built): delete the roster's stand-in for a world whose account holds no character, which needs `PlayerRoster`'s empty-catalog paths (`FirstUnusedProfile`) to answer no profile | 2 | A test world naming no template and no seeds seats with no stand-in and `world.players` lists no `seat1` | none | none |
| H3 | `player.travel`, offered destinations, the reserved `hub`, boot as travel | 8, 9 | Headless: a bound `player.travel garden` refuses until the row is offered, then lands; `player.travel hub` from the garden lands in the boot world; an authored command naming `quit` still refuses at `CheckAuthored` | Leaving the garden without walking back through its frame | interim |
| H4 | The menu key on the standard's resting page: `menuPlay`'s `openSources` (I, Escape, the pad's Menu button), `startSources` and the hold rule | 11 | Headless: `player.signal` of `gamepad.start` and of `keyboard.escape` on the resting page each open the seat's menu and a second press closes it; engaged at a device, a tap of the pad's Menu button reaches the emulated Start, and a hold of about a second opens the menu | The menu from anywhere, a seated machine included | built |
| H4b | The input layer withholds a hold's Start from a machine and sends a tap's on release: the held-for-time pattern term and the matcher on the seat's own host | 11 | Engaged at a device, a hold of about a second opens the menu and sends the machine no Start; a tap reaches the emulated Start | A hold is not a Start | none |
| H5 | The menu: the standard's entries, the composed Exit to hub and Exit to desktop, the neutral fallback, the focus release and the interim overlay draw | 12, 13 | A world authoring no menu and a test world authoring an empty one each list Resume, Exit to hub and Exit to desktop (`menu` read-back); an entry under a reserved id is refused by name; opening the menu while walking leaves the body idle; from a seated board, Exit to hub lands in the boot world; Exit to desktop exits after the rows' final images (`[quit: exiting]`) | Exit to the hub from a seated board game | interim |
| H6 | The pause policy: the `simulation` member (`none`, `local`, `shared`; default `none`), its request row, `Local`, the derived hold and its presentation-clock follow; the debug world authors `local` with `menuOpen` | 10 | Under `local`, the menu open holds every instance (`world.instance.status`), also on a couch with `player.join 2`; a second World joined over `host.listen` never holds under `local` and holds under `shared`; `none` never holds; a scenario with a mid-run menu pause gives the same state hash as without (`puck test --reproduce`) | The debug world freezes behind the menu alone or on a couch, never with a remote player | none |
| H7 | Durable images on the desktop, in five steps H7a to H7e ([durable images](#steps)): identity and store, the restore ladder over a two-phase restore core, durable rows across a changed source, cadence and quit, the embedded documents out of the codec; and a durable crossing log on any desktop that is a destination (`WorldServer.InstallCrossingLog`, which only the silo calls today), persisting allocated ids, authority incarnation, arrivals, departures, terminal outcomes and consumed epochs and acknowledging only after the durable write, with a qualified generation identity once a host both restores images and spawns resolver instances (the MMO round's step 7, [the decision](../decisions/worlds-and-federation.md#epochs-survive-restart)) | 6 | The checks of each step, and together: set a row in the garden, quit, reboot on the same root, travel to the garden: the row is restored; edit the garden's source between the runs and it still is; two characters hold two images of a `user`-scoped test place; an ephemeral row writes none; killed after a cadence image, the garden restores to it. The log: cross the garden seam and restart after each durable step, retrying the same operation: one terminal outcome per operation, a monotonic epoch, no duplicate credit; commit a traveller into a desktop destination, kill it, resend the same reservation and commit: refused as consumed | The garden as you left it, through an edit | none |
| H8 | Battery RAM in images; machine modes; cores without file I/O ([batteries](#batteries-h8)) | 7 | A committed homebrew cartridge with battery RAM on a debug-world device writes its RAM; after quit and reboot it reads it back in `battery` and resumes in `resume`; a search finds no file I/O in the four engines' hosting; `puck test --reproduce` over a run that starts from saved RAM; an edited source around the cabinet keeps the battery | A handheld game's save surviving a restart | none |
| H9 | What remains of the write door (package namespaces and home-scoped names for facts and records are built: `WorldIdentityWriter`, the compiler's qualification, identity pools of any capacity with travel classes, the four record effects, and the rule reads of an identity's records, versioned by its revision: `IdentityRecordOperand`, [the reads](../reference/state/worlds.md#owned-identity-records)): a package declaring identity pools of its own, minted onto a character under `<package>$<pool>` on first claim; the debug world's first fact-gated door | 6 | Rules authored first (neither `night.puck` nor `garden.puck` authors a `rules` or `state` block today) and a second package: the night field's rule writes its namespaced fact and the hall door opens on return; a rule in a world of the second package writing a debug-package fact is refused by name at compile, and its own-namespace fact is admitted (the night field and the garden are one package, so they share a namespace) | The port row's fact-gated door | none |
| H10 | What remains of the avatar claim and the arrival install (built: the claim on the identity and its projection, `WorldIdentity.Avatar`; a world's exported avatars, `seatDefaults.avatars`, which the standard player module writes for every avatar it seats; the admit policy, `seatDefaults.admit`, whose standard default is in `worlds/standard/character.puck`; the install, `WorldAvatarInstall` and the `InstallAvatar` mutation; avatar-guarded selectors; the claim's setter, `identity.avatar`, as the taped `ClaimAvatar` command; the arrival install from the host's `WorldAvatarModuleTable`; the avatar lab, `worlds/debug/labs/avatars.puck`, whose visit admits the home's walker): fetching a claimed module from another host (the key is a `ContentPin`, which `ContentResolver.TryRead` fetches by, but a destination has no fetch channel to an arrival's source or home: the federation fetch reads from the upstream a replica follows), the jump and cost envelopes, and the Moth's per-body rows as the module's own (open item 16) | 4 | A character claiming the Moth arrives in the garden (standard `accept`) as the Moth; a test world with `substitute` seats its walker; a claimed speed above the envelope reads clamped in `identity.show`'s `moveEffective`; the garden visit's replay reproduces with the account directory removed | The Moth as a character's own avatar, carried by claim | none |
| H11 | The character place: `identity.new`, `identity.avatar`, `identity.rename`, the pavilion's plinth, pedestals and picker ring | 2, 3 | Headless: pose at the plinth and press the context button, and `identity.list` grows; at a pedestal the claim changes (`identity.show`); in the ring the stick cycles and `world.players` shows the confirmed choice | Making and choosing characters in the studio pavilion | interim (names wait for text fields) |
| H12 | The world list from three sources; the standard `hub` module; player hubs | 14 | An owned place appears as a frame in the painting wing; a hub built from the module is entered by seat 2 in process and by a second World over `host.listen` | The painting wing as the release's world list | none |
| H13 | The menu on the UI tree, under the host root; the bespoke overlay draw deleted | 12, 13 | `world.ui` reads per-seat menu nodes with the composed entries under the host root; the drive verbs navigate to Exit to hub; in split screen one seat's menu covers only its own view | The menu as the standard's styled surface | tree |
| H14 | A character's title and custody across hosts; exit to hub as recall | 3, 8 | The custody model gains the identity title first, as the protocol's rule requires; then two Worlds on loopback, partitioned: exit to hub re-embodies at the hub and the stale copy retires on reconnect | Leaving a lost remote world without losing the character | none |
| H15 | Automatic account sync | 5 | Two state roots on one test container: progress made on one appears on the other after quit and launch; a stale push is refused by name | none | none |
| H16 | What remains of the durable award commit (built in process: award ids recorded in the identity's `identity$awards` row in the same durable save as the write they credit, `Decide` and `TryCommit` answering a resubmitted award from it, receipts that say `Applied`, `Durable` or `Uncertain` (`WorldWriteDurability`), and every document save written through `AtomicFile.WriteAllBytesDurably`): a `Pending` receipt for a write submitted to a home on another host; a settled class waits for the settlement door and goes there, with home holding the receipt | 6 | Travel to the garden, let a rule award a fact, inject a save refusal, kill the process before return, relaunch: the receipt named the award uncertain, not accepted, and the relaunch resolves it one way; without the fault the fact is present, and a replayed submission returns the prior award id with the count at one. In process only; across machines it is [remote home adoption](records-and-pools.md#remote-home-adoption) | Progress earned in the garden survives a crash | none |
| H17 | Identity recomposition, per-row admission and the conversion surface (step 6): the stored identity recomposed against the current standard identity template on load, the image ladder's row-by-row admission applied to identities in place of setting the whole file aside into `unloadable/`, and an authored conversion keyed by the template version that runs before admission drops the rows it reads; a refund of a settled class is a settlement operation keyed by (identity, conversion id) | 1, 6 | A character whose template carries a tunable value, quit, edit the value, relaunch: `identity.state <id> <row>` reads the new value and the identity file's bytes are unchanged; an identity holding a row the template no longer declares loads with that row dropped by name and `unloadable/` empty; the garden renames a row and ships a conversion: the new row holds the mapped value, the narration names the conversion, a second relaunch applies nothing, and `puck test --reproduce` agrees | A character that survives the author retuning it | none |

H1 is built, and what remains of H2 precedes H11. H3 precedes H4, H5 and
H11, and H4 precedes H5. H7a to H7d land in order; H7e follows H7d, and H8 follows H7c. H10
precedes H11. H13 waits for the UI plan's steps 3 and 4, and H14 for the
custody protocol's step 7 ([build plan](companion-redesign.md#9-build-plan)).
H9, H16 and H17 come from [the MMO round's order of work](mmo-foundations/synthesis.md#6-the-order-of-work)
and go ahead of H7, because every write-back check needs the door and
write-through closes the larger visible loss with a smaller change than the
log: H9 follows H2, H16 follows H9, and H17 follows H1 and admits rows
through the arena's own door (`StateArena.TryValidateLoad`), the one H7c uses
for images; H16's settled classes and H17's refunds wait for
[the settlement door](open-items.md#settlement-trust-roles-and-revocation).

## Questions for other lanes

These need more than a bounded prototype or measurement, so they go to other
lanes before the steps that need them:
- **P1**, before H11: a prototype of the reach-box register, the input-mode
  family on it and the overlay keyed on that family, showing that a static
  context-button command fires only inside the box and releases on leaving.
- **P2**, before H10: the cold bake time of a visiting avatar's look at its
  first arrival, which decides whether the admit policy's cost envelope must
  also bound bake time and whether the first arrival waits on a background
  bake.

## Owner calls

None remain open. The owner ruled local co-op, the first character and the
one menu ([play decisions](../decisions/play.md#the-game)). The MMO
foundations round decided the last two:

- **Saved state over an edited source.** A saved row carries over an edit that
  keeps its declaration, and a row whose meaning changed takes an authored
  conversion (H17); whether a world resets at an edit is its author's choice
  ([the decision](../decisions/worlds-and-federation.md#player-state-across-author-edits)).
- **Custody an inexact image holds.** The row starts from its durable rows and
  narrates the loss by name, never asserts custody from the image, asks the
  title authority for current rights, and starts with the affected value doors
  frozen until it has them; refusing the activation is the stopgap
  ([the decision](../decisions/worlds-and-federation.md#an-unreachable-title-authority-a-crash-and-an-inexact-image)).

## Review dispositions

Fable's review findings are answered here, one by one, when the review lands.
The durability review of the first image build is answered in
[the first build's review, answered](#the-first-builds-review-answered).

---

[Plans](README.md) · [Play decisions](../decisions/play.md#the-game)
