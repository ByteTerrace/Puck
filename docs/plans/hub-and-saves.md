# Hub, characters, menu and saves

A player launches into a release's entry hub world, creates/picks characters backed by `owned-worlds`, opens one standard-authored menu (with engine-composed Exit to hub and Exit to desktop), and keeps world images and machine battery RAM across restarts and source edits.

## Invariants

Each invariant names the one place that enforces it and where its guarantee
stops. An enforcer named without a build step is in the code; where nothing
enforces one yet, the build step that adds it is named.

| # | Invariant | Enforced by | Where the guarantee stops |
|---|---|---|---|
| I1 | An identity document holds only what the identity template authors plus what the player and admitted worlds write to it; no host world's sections. | `WorldOwnedWorlds.Seed` takes its template from the document the hosting world's `seatDefaults.identityTemplate` names, or an empty document when it names none (`WorldOwnedWorlds.LoadTemplate`); the host world is not in scope where an identity is seeded. | An author can still write a large template. |
| I2 | One account store per host process; every authority in it reads and writes identities through that one object. | `WorldInstanceHost` takes the boot row's catalog at `AdmitBoot` and hands it to every row it starts, so no second catalog path exists to open. Across processes, the desktop catalog holds `account.lock` exclusively (`WorldOwnedWorlds` with `exclusive`): a second process opens the account read-only, saves nothing and says so. | Two machines offline on one cloud account each write their own copy; the existing stale-writer refusal of `WorldOwnedWorldSync` refuses the second push, and the player chooses. |
| I3 | An identity is embodied by at most one seat at a time. | One claim door on the account (the roster's identity assignment calls it, and so does an arrival). Across hosts, the identity's title and custody records follow [the custody protocol](companion-redesign.md#1-vocabulary), whose rule is the engine's for any owned traveller (H14). | Until H14, a partition between hosts is not covered: a remote custodian unreachable holds the character until it answers. Across hostile homes, one seat per identity holds only where a settlement domain keeps the active seat as its own right ([the decision](../decisions/worlds-and-federation.md#bodies-move-under-custody-and-the-active-seat-is-the-domains-right)). |
| I4 | A foreign document writes an identity only through the identity's own grants, only in its own package's namespace, and never a home-scoped class. | One authorisation, `WorldIdentityWriter.Admits`, which every identity write passes: `WorldIdentity.TrySetFact` and each `WorldIdentityStage` mutator take the writer, so no fact or record write exists without one. A rule's host builds the writer from the executing document's package (`WorldPackageManifest.IdentityNamespaceOf`); the compiler qualifies a rule's bare fact with that namespace, so a rule never names the namespace it writes; the console writes as `WorldIdentityWriter.Home`. `WorldIdentity.TryAdopt` adopts no home-scoped name from what a body carried home (built for facts and records; `Decide`'s grant door stands beside it for durable slots). | Reads are not namespaced: any world the projection reaches sees every fact the identity carries, as today. Across machines the rule binds a package to an authority only once write-back is signed ([remote home adoption](state-and-language.md#s7--records-and-pools)). |
| I5 | A binding moves only the seat that pressed it, out of the world it stands in, to a destination that world offers or to `hub`. | `player.travel` resolves its one argument against the current authority's `destinations` rows marked as offered, plus the reserved `hub`; it takes no source, traveller or path (H3). | A world may still move its own inhabitants anywhere its own rules and portals reach; that is the world's authority (invariant 6 of [the model](../architecture/worlds.md#invariants)). |
| I6 | Nothing a document authors ends the host process. | `quit` stays `CommandBindability.Unbindable`, and `CommandRegistry.CheckAuthored` keeps authored commands to bindable verbs; the only other way to quit is the menu's Exit to desktop, an entry the engine composes and only a local seat's own press chooses (H5). | Closing the window remains the host's. |
| I7 | The menu opens from the seat's own press. | The menu key is an ordinary binding of the standard's menu overlay and opening it is a mode switch on the seat's input owner; a hold of the pad's Menu button at a machine opens it through a rule over the `start` channel, so no host plane stands between the press and the menu ([H4b](#withholding-a-holds-start-h4b)). | A world that rebinds every source that opens the menu removes its own way to it; the engine's Exit entries stop at the menu. A platform overlay that swallows the input first (a guide menu) is outside Puck. While a passthrough source holds the keyboard its Escape is the source's, and the reserved Control+Alt+Escape (`SourceFocus`) returns the keyboard first; while a seat's console is open, Escape closes the console (`ConsoleInputSink`). |
| I8 | Every menu offers Exit to hub and Exit to desktop. | The one door that opens a seat's menu composes both after the authored entries; the validator refuses an authored entry under their reserved ids; a world that authors no menu gets one holding Resume and both, in the neutral theme (H5). | Readability is not enforced: a world's skin styles these entries with the rest of its menu. Their place is fixed (last), so a player who cannot read them still reaches them. |
| I9 | A world holds only while its pause policy says it may, and a hold never outlives the open menu or that condition. | Not built: one derived value per frame in `WorldInstanceHost`, a second hold reason beside the operator's `WorldInstance.IsPaused`, held exactly while a seat's menu is open and the world's policy admits the pause ([the pause policy](#the-pause-policy-h6)); no latched flag (H6). | A solo player's own in-process services that count wall time (none in simulation) are not held. |
| I10 | A hold never changes simulation state. | The hold acts only on each instance's accumulator, through the lever `world.rate pause` already uses (`WorldInstanceHost.TryPause`); ticks are counted in steps, so a held span inserts none (H6). | Presentation clocks are held by policy, not by this invariant. |
| I11 | A durable image is written only by the authority that runs the world, at the one location its durable identity names, independent of activation order, of the door it was reached through and of the filesystem's case rules. | The row carries its `WorldDurableIdentity` (scope key, referenced document identity), assigned once at `TryStartCore` or `AdmitBoot`; the store derives the path from the identity's content hash alone and refuses an image whose header names another identity (H7a). | A crash loses the world state since the last cadence image; identity writes are immediate and are not lost. |
| I15 | Restoring an image never replaces the current source's definition: the row runs the document its source composes, and the image supplies state. | The image's embedded documents reach no install path: `RestoreContinuation` takes the row's live definition and compilation and verifies the continuation key before it applies anything (H7b); H7e removes the embedded documents from the codec, so nothing can install them. | A source whose edit changes the compiled layout drops the exact continuation to durable rows; the durable rows are what survives any source change. |
| I16 | A restore that cannot apply leaves the row as its source built it, sets the image aside and starts the row through the same door every activation uses. | One private ladder, `RestoreImage` on `WorldInstanceHost`, whose only callers are `TryStartCore` and `AdmitBoot`; its tiers cannot half-apply because the restore core is two-phase, preparing everything that can refuse before it applies anything (H7b). | A refusal the core throws after its apply point is a defect the fault-injection law catches, never a silent half-restore. |
| I17 | Saved state reaches a changed source only through the arena's own admission door, row by row, never by coercion. | `StateArena.TryValidateLoad` and `TryLoad` decide every carried row; a row the current catalog does not declare, or whose declaration refuses a carried cell, is dropped and named (H7c). | A row the source still declares with an unchanged declaration keeps its saved cells, including over an author's re-tuned default value; `world.image.discard` is the author's reset. |
| I12 | Battery RAM enters a machine only at power-on, as a configuration input pinned in the image a run starts from; machine cores do no file I/O. | `MachineCreationRequest` carries the battery image as bytes in place of `SavePath`, so a core has no path to open (H8). | `.sav` import from a real cartridge is an operator verb, outside simulation. |
| I13 | A visitor's claimed avatar enters a world only through that world's admit policy, installed by a taped mutation at arrival. | `WorldAvatarInstall.Install` is the one door: the `InstallAvatar` mutation composes through it, and `WorldRecipientMutations.AuthorityOnly` refuses that kind to every recipient, so only the authority installs. It names every row under the module's content hash and installs a marker selector for every decision, so the same claim installed twice adds one set; installed rows select only bodies whose identity claims the module (`WorldRowSelector.Avatar`). A committed arrival submits it through the taped door with the module the host resolves from its `WorldAvatarModuleTable`, and a seat's claim (`identity.avatar`, the taped `ClaimAvatar` command) derives it. | A claim whose module no world on the destination's host exports or claimed is substituted: fetching a module from another host is H10's remainder. Taste is not checked: a look within every envelope can still be unwelcome; moderation is a platform policy outside this memo. |
| I14 | The account is an identity's only truth: restoring a world's image, seeking its history or replaying it never writes or rolls back a character. | `WorldAuthorityCheckpoint` has no owned-world section, so no image holds a character to restore; a restore rebinds a local home seat to the identity the account holds now. A replay or history shadow reads a detached copy of the account (`WorldOwnedWorlds.CreateReplayCopy`) that saves nothing. A rule's record write credits an award id, a function of the authority, tick and commit order, recorded in the same durable save, so a world re-running ticks behind the account credits it once (`WorldOwnedWorlds.TryCommit`). | A world's own rows that mirror a fact (a gate opened by it) rewind with the world, as any world state does. |

## Build order

| Step | Delivers | Check |
|---|---|---|
| **H2 remainder** | Delete roster stand-in when an account holds no character (`PlayerRoster.FirstUnusedProfile` returns none). | World with no template/seeds seats no stand-in; `world.players` omits `seat1`. |
| **H3** | Bindable `player.travel <destination\|hub>`, offered destinations (with session-wide hub offers and world clamp), reserved `hub` destination, boot as travel into manifest entry world. | `player.travel garden` refuses until offered then lands; `player.travel hub` returns to boot world; authored `quit` still refuses. |
| **H4b** | Held-for-time pattern term on seat host so holding Menu opens the menu without sending `start` to an engaged machine (tap sends `start` on release). | Hold ~1 s opens menu with zero Start input; tap reaches emulated Start. |
| **H5** | Standard menu entries + engine-composed Exit to hub & Exit to desktop (reserved ids refused in authored docs), neutral fallback theme, `IInputFocus` release on open, interim overlay draw. | Empty/omitted menu lists Resume, Exit to hub, Exit to desktop; opening releases held movement; Exit to desktop writes final images then exits. |
| **H6** | World pause policy on `simulation` (`none` default, `local`, `shared`) reading authored request row (`menuOpen`), derived `Local` predicate (no peers/travellers/MCP participants across all host instances), derived hold alongside `world.rate pause` with presentation clocks/audio following. | Under `local`, solo and couch co-op freeze every instance; remote peer lifts pause immediately; state hash matches with and without pause (`--reproduce`). |
| **H7a–H7e, H8** | Desktop durable images and machine batteries, each step with its check in [the durable images' steps](#steps); beside them, a desktop crossing log for destination hosts (`WorldServer.InstallCrossingLog`). | As in [the steps](#steps); the desktop crossing log survives a restart with monotonic epochs. |
| **H9 remainder** | Package-declared identity pools minted as `<package>$<pool>` on first claim; first fact-gated door in `worlds/debug` (night field writes fact, hall door opens). | Cross-package fact write refused at compile; own-package write opens hall door. |
| **H10 remainder** | Fetch claimed avatar modules from remote host by `ContentPin`, enforce jump and creation-cost envelopes (run **P2** cold-bake timing probe first), move the default character's per-body rows into its avatar module. | A claim of the default character arrives in garden under `accept`; `substitute` seats walker; clamped speed reads in `identity.show`; replay reproduces without account dir. |
| **H11** | Character place in studio pavilion: `identity.new`, `identity.rename`, plinth, pedestals, picker ring (run **P1** reach-box register + input-mode family prototype first). | Pose at plinth grows `identity.list`; pedestal updates claim; ring cycles active character. |
| **H12** | World list from three sources (release rows, taped owned-place rows, federated hub invites), standard `hub` module, player-owned hubs over `host.listen`. | Owned place appears in painting wing; player hub entered locally and over `host.listen`. |
| **H13** | Move menu onto [UI overhaul](ui.md) steps 3–4 tree under protected host root; delete interim overlay draw. | `world.ui` reads per-seat menu nodes; split-screen menu covers only opening seat's view. |
| **H14** | Character title and custody across hosts; Exit to hub from unreachable remote authority acts as recall (after [companion-redesign](companion-redesign.md) step 7). | Partitioned loopback Worlds: Exit to hub re-embodies at hub; stale copy retires on reconnect. |
| **H15** | Automatic account cloud sync (`storage.pull` at launch, `storage.push` after quit final write, mapping package roots, keeping stale-writer refusal). | Two roots on one container sync across quit/launch; stale push refuses. |
| **H16 remainder** | `Pending` receipts for cross-host writes to home; settled classes route through [settlement door](open-items.md#settlement-trust-roles-and-revocation). | Cross-host award matches [S7](state-and-language.md#s7--records-and-pools) remote home adoption. |
| **H17** | Recompose stored identities against current template on load, apply row-by-row admission (replacing `unloadable/` quarantine), and add version-keyed authored conversions (refunds via settlement door). | Retuned template applies on reload; removed row drops by name; conversion migrates renamed row once and reproduces. |

## The pause policy (H6)

The owner's ruling is in [play decisions](../decisions/play.md#the-game): local
and co-op play pause by default; a world authors a policy of `none`, `local`
or `shared`; a persistent world never pauses, and a world it federates to may
allow pausing.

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

**What the build adds.** `WorldInstanceHost.TryPause` and `TryResume` are the
lever, an operator verb (`world.rate pause|resume`) that refuses a rate-0
world. The build is the policy member in the `simulation` section with its
validator and `puck schema --bootstrap` products, the `Local` derivation, the
per-frame hold in `WorldInstanceHost`, the presentation-clock hold, and the
debug world authoring `local` with its `menuOpen` row. Until it lands the menu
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

## Withholding a hold's Start (H4b)

The standard's `menuPlay` overlay binds the pad's Menu button to both `menu`
and `start`, and a rule over the `start` channel opens the menu after a hold
([play decisions](../decisions/play.md#the-game)). What the rule cannot do is
withhold Start from the machine during a hold: the machine reads `start` on the
press. Sending Start on a tap's release and nothing on a hold needs the input
layer to decide before the seat submits, and a held-for-time term the pattern
matcher does not have (a pattern stage is satisfied only by an event) running
on the seat's own host: the matcher runs in the authority today
(`WorldInputOwner`, `WorldRuleHost`). That engine step is H4b; the
tap-versus-hold decision it makes is two input patterns in one consumption
group, counted in ticks and never by a wall clock.

## Durable images

This section decides what a durable image is, where it lives, what it holds,
how it is restored onto a source that may have changed, and when it is
written. It settles measurement M1 and
expands H7 into the steps at the end. The first build keyed images by instance
name and installed the image's own definition; its review found five highs,
answered one by one when it landed. A builder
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
   ([recall and release](companion-redesign.md#9-build-plan), H14).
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
clock `FlushSave` stamps.

Each machine row authors a persistence mode, with the default in the
standard's cabinet module: `resume` restores the whole machine from the image
(a save state); `battery` restores the image, then power-cycles the machine
keeping only its battery RAM and persistent clock, as a real cartridge does;
`none` starts fresh on every activation. Over the restore ladder they read:
`resume` applies the whole core from the exact continuation when tier 1
applies and the battery alone otherwise; `battery` applies the battery alone in
either tier and power-cycles; `none` applies nothing. A battery whose machine
name, engine or cartridge hash no longer matches is dropped and narrated like a
row. Operator verbs import and export a `.sav` for a real cartridge,
unbindable.

Who owns a save follows who owns the world: an arcade cabinet in a global
world is the host's, and a console in the player's own place is the player's.
A handheld the character carries between worlds is an identity record; its
RAM rides with the record, a follow-up once records carry machine state.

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
| H7e | The embedded documents leave the checkpoint codec; the tape, the history, the silo and the release transition each supply their definition (a silo checkpoint today re-uploads the whole document every cadence, twice once base and live differ; the silo's supply is in [runtime and delivery](runtime-and-delivery.md#deployment-launcher-and-ci)) | `puck test --reproduce` over a recorded tape; a history seek across a live edit; the silo's activation law; the release metadata transition law; the garden's image is under 540,000 bytes (532,809 measured without the documents) |
| H8 | Batteries in the durable rows; `MachineCreationRequest` takes bytes; the cores' file I/O deleted; the three modes | As in the build order: a committed homebrew cartridge with battery RAM on a debug-world device writes its RAM; after quit and reboot it reads it back in `battery` and resumes in `resume`; a search finds no file I/O in the four engines' hosting; `puck test --reproduce` over a run that starts from saved RAM; an edited source around the cabinet keeps the battery |

A World a tool or a scenario starts passes its own `--state-dir`
(`WorldTestBatch`, `WorldLaunch`'s state directory, the live World's start), so
no image crosses from one lane's build to another's, and every check above
that reuses a root says so.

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

---

[Plans](README.md) · [Play decisions](../decisions/play.md#the-game) · [Companion custody](companion-redesign.md)
