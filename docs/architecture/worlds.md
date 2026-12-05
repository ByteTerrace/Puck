# Worlds and federation

This manual describes how Puck represents worlds, validates their documents, runs
authoritative simulation, transfers state, and presents snapshots. Federation,
presence, and scale follow six invariants and a small set of relationships.
The platform supplies transport security and identity-key issuance. Each identity
receives signing and sealing P-256 key pairs during onboarding; key identifiers
include the issuer, subject, algorithm, and SHA-256 public-key hash. An identity
without keys cannot carry a claim, and an unverifiable claim is refused.

## The idea in plain terms

Most online games are run by one operator from one database. Zones, characters
and items are records in that operator's system, the rules that move things
between them are that operator's code, and everyone trusts that operator.

Puck has no such centre. It has one kind of thing, a world, and builds
everything else from it:

- A zone, a dungeon, a card table and a lobby are each a world.
- A character is a world: a small document that holds its name, look, progress
  and possessions. The host that holds the player's account runs it; today that
  is the Puck process the player launches. In the settled design, a scarce
  possession (currency, a tradeable item) is a record its issuer keeps, and the
  character holds a reference to it and the receipts for every move.
- A hub, the place a player starts from and returns to, is a world. Its screens
  show other worlds the player has joined.
- What other games call a server is a world that many players join and whose
  authority they accept.
- An emulated console on a screen runs a game inside a world that the world
  displays.

Every world is the same kind of document, compiled and simulated the same way.
Each world chooses three things for itself:

1. **Where it runs.** Its authority can be a studio's server, a cloud silo, a
   friend's machine or the player's own. Exactly one authority simulates a given
   body at a time.
2. **Who may do what in it.** Admission and grants decide who joins and what each
   visitor may change.
3. **Whose word it accepts.** A world decides which other worlds' signed claims
   it honours.

Words this page uses in a plain sense:

- **Authority**: the one running process whose copy of a world is the truth. It
  steps the simulation; everyone else receives what it sends.
- **Body**: a presence a world simulates, such as a player's avatar, a companion
  or a creature. Seeing a world needs no body; acting in it does.
- **Admission and grants**: a world's rules for who may join and what each
  visitor may change.
- **Claim**: a statement one world signs ("this character cleared our dungeon")
  that any other world can verify came from it unaltered. Attestation is the
  signing mechanism; the keys come from the platform at onboarding
  ([signed attestation](#signed-attestation)).
- **Title**: whose a thing is. **Custody**: which world is holding or simulating
  it right now. A crossing moves custody, never title. Today title and custody
  cover companions; players and items cross without them.
- **Epoch**: a counter that rises at every handoff, so a holder that missed a
  handoff is recognisably out of date and its actions on the thing are refused.
- **Escrow**: holding a thing on behalf of both sides until both have recorded
  the transfer, so it is never in two places or none; after a crash the protocol
  settles on exactly one holder.

Things pass between worlds in a few defined ways. A player can join a world (see
it), take a body in it (be in it), carry a claim from one world into another (a
signed statement that one world says they earned something), and write progress
back to their character (a submission the character's world accepts or refuses).
Portals show one world inside another and are where bodies cross.

Because each world can be run by a different party, a thing that moves between
worlds can move between parties that do not trust each other. Escrow, title and
custody, and attestation are the engine's answers to that. When a companion
follows its player into a zone that someone else runs, the companion's home keeps
its title and the zone holds custody under a numbered epoch, so nothing a host
merely asserts moves it
([the custody protocol](../plans/companion-redesign.md)). A crash
or a lost connection cannot duplicate or lose it where the authority keeps a
durable crossing log, as a silo does; a desktop process keeps its crossings only
while it runs.

A worked example of the intent. A player clears a dungeon that a studio runs and
earns a sword. The dungeon vouches for the sword with a claim it signs. The
player then walks into a friend's world, which a friend's machine runs. The
friend's world verifies the dungeon's signature and applies its own policy: it
may show the sword, let it be wielded with its stats clamped to the friend's
rules, or ignore it. The studio decides what it vouches for; the friend decides
what that is worth in their world. Where something must stay unique or
tradeable, such as currency or a stake at a card table, the world that issued it
keeps the record itself and escrow and custody move it, so a copy gains nothing.
That issuer is a settlement world the player does not host, with one door per
trust community that alone creates units and signs a receipt for every move,
which both sides keep. A dealer, a referee or a witness is a role such a world
vouches, never a property a world claims about itself
([the decisions](../decisions/worlds-and-federation.md)).

What exists today falls short of that intent in ways that matter to anyone
designing across worlds:

- What a visited world writes onto a traveller is adopted at home unsigned when
  both run in one process, and not adopted at all across machines; signed
  provenance for carried state does not exist yet.
- No settlement door exists: currency and items are facts on the character's
  own document.
- A character's world runs on the player's own host, so everything on it is the
  player's own assertion until another world vouches for it.
- An authority sees all of its own state: a host sees every hand at a table it
  runs. Disclosure limits what other worlds receive, never what the host sees.
- When bodies under two authorities act on each other, only physical contact has
  a settlement rule; the rest of player-to-player interaction is unbuilt.

Which kinds of value use which form, and how these gaps close, are settled in
[the decision register](../decisions/worlds-and-federation.md), which the
MMO foundations design round produced.

| A single-operator game | Puck |
|---|---|
| One operator runs every zone | Each world chooses where its authority runs |
| A character is a record in the operator's database | A character is a world of its own, with its own durable state |
| An item is a database row the operator trusts | An item is either a record an authoritative world keeps or a claim another world signed; the receiving world decides what counts |
| Moving between zones is the operator's internal code | Moving between worlds is a transfer between authorities, guarded by escrow and custody |
| A minigame is a separate screen | A game inside the game is another world, displayed or entered through a portal |

This lets a character, its look and its progress travel between worlds run by
different people, lets anyone host a world others join, and makes a game within a
game ordinary. The cost is that every crossing between authorities needs a
protocol, and trust is declared per world instead of assumed. The sections below
give the precise relationships and invariants.

## Engine flow and boundaries

The engine has a one-way flow with explicit ownership at each boundary:

1. **Document.** A versioned `puck.world.definition.v1` document is the durable input.
   The [world data guide](../../src/Puck.World/README.md#the-world-as-data)
   and [schema guide](../../src/Puck.World.Schema/README.md#puckworlddefinitionv1the-world-definition)
   describe its fields and serialization.
2. **Validation.** `WorldDefinitionValidator` checks the complete composed
   candidate document before it can become live. Builders consume a valid
   document and do not repeat semantic validation.
3. **Simulation.** The authoritative server advances the document state in
   fixed ticks, accepts ordered submissions, and owns each body authority.
   See the [server tick](../../src/Puck.World.Server/README.md#the-tick-worldservercs)
   and [simulation authority](../../src/Puck.World.Server/README.md#simulation-authority)
   sections.
4. **Snapshots and replay.** The server publishes ordered snapshots and the
   protocol carries submissions, revisions, and replay data. The [protocol
   guide](../../src/Puck.World.Protocol/README.md) and [deterministic replay
   guide](../../src/Puck.World.Server/README.md#deterministic-replay-worldreplaytapecs-worldreplaytapedrivecs-worldreplaysnapshotcs)
   own those wire and tape details.
5. **Presentation.** A client consumes delivered snapshots, binds cameras and
   surfaces, and submits input; it does not become a second authority. The
   [client guide](../../src/Puck.World.Client/README.md#the-entity-view)
   covers the projection boundary, while [SDF rendering](../../src/Puck.SdfVm/README.md#the-render-pipeline)
   and [graphics options](../../src/Puck.World/README.md#graphics-options)
   own renderer details.

The document boundary owns durable intent, validation owns semantic admission,
the server owns accepted simulation state, snapshots own transportable observations, and
presentation owns timing and visual choices. A layer may consume the previous
layer output through its contract, but it does not reach around that contract
to mutate another layer state.

## Paths a document names

Every relative path a world document authors resolves beside that document,
through one resolver (`WorldDocumentPaths`): a `basis` or `imports` entry, a
`references` row, the music, table, tune and patch rows' `source`, an addon's
`modulePath`, a `views.graphs` row's `source`, a probe's `track`, a machine's
configured content, `host.icon`, and a `schedule` instance's `document`. An
absolute path is honored as written. A document and its files therefore move
together: an [asset package](#asset-packages) boots from wherever it lies, a
compiled package keeps the package's layout, a staged composition or test world re-expresses its paths from
its source directory to the staging directory, and `world.save` to another
directory re-expresses them from the loaded document's directory to the
target's. `puck compile --output` to another directory re-expresses a compiled
document's paths from its source's directory to where it lands. Inside a
`.puck` source, a module's relative file path, written plainly or as
`asset "…"`, resolves beside the module that writes it, whichever source uses
the module, and the compiled document names the file from its own directory.

A loaded definition carries its directory as `WorldDefinition.DocumentDirectory`:
the file's directory for a document read from disk, the source's directory for
a compiled `.puck` world, and the recorded document's directory for a replay
re-drive. It is not document content, so it never enters a hash, a pin, or a
compiled world's key. A document with no directory (standard input, an
in-memory build, a hosted or peer-delivered document) resolves only absolute
paths: validation refuses a relative asset row by name, and mounting refuses a
relative addon module by name. When a basis or an import in another directory
is merged, its file paths are re-expressed relative to the document that merges
it, so each path still names the file its author meant; that covers asset rows,
addon modules, graph sources, probe tracks, text fonts, and the
window icon. Document names (`references`, `schedule` instances) stay as
written: worlds staged together reach each other by name. A `captures`
directory the document names also resolves beside it. A `schedule` names no
output directory at all: `--schedule-dir` both arms it and says where it writes.

Files the engine ships (fonts, shaders, probe kinds, the default recording)
resolve beside the executable through `PuckPaths.Shipped`. The engine ships no
world. Neither resolver falls back to the other.

## Asset packages

A world reaches the engine as an asset package: a folder holding its documents
and every file they name, with a `manifest.json` at its root. The debug world is
the package `worlds/debug/`:

```text
worlds/debug/
  manifest.json
  debug.puck  garden.puck  quality.puck  skies.puck  shapes.puck  ...
  avatars/moth/suits.puck
  fonts/  tunes/  cartridges/<target>/  pipelines/
```

The manifest (`puck.asset-package.v1`) holds exactly four strings:

```json
{
  "schema": "puck.asset-package.v1",
  "id": "debug",
  "name": "Puck Debug World",
  "entry": "debug"
}
```

`entry` is a document name, never a file: in the source tree it resolves to the
entry's `.puck` source beside the manifest, and in a compiled package to its
`.world.json` document. The manifest lists no files; the folder is the payload,
and a world's basis and imports are its source's own business.
`WorldPackageManifest` is the one reader, and it refuses an unknown member, a
missing or non-string member, another schema, an entry spelled as a file or
leaving the package, and an entry that names no document beside the manifest.

`Puck.World --world <folder>` (or `--world <folder>/manifest.json`) boots the
entry, printing a `[world] package:` line before the `[world] definition:` line.
`--world` also takes a `.puck` source or a `.world.json` document, and a boot
without `--world` refuses and names what it needs: the engine has no default
world and names no repository path
([decision](../decisions/runtime-and-delivery.md#asset-packages)).

`puck compile --tree <package> --output <out>` writes a bootable copy of a
package: each world source's documents and compiled worlds, every other file of
the package (its manifest, fonts, tunes, cartridges and their sources, pipeline
sources), and the shader package store at the output's root.
A world source is selected by its `schema:` line, never by its folder or suffix,
so a cartridge source inside a package is copied rather than compiled as a
world; a cartridge module (`cartridges/shared/`) declares the cartridge schema
for the same reason, since a source naming none is a world module library. `puck world prepare <package>`, `puck official build --worlds <package>`
and `puck world host build` take the same folder.

## Compiled worlds

A compiled world stores what a boot derives from a document, so a later boot of
the same document can take it instead of deriving it again. It is a cache with a
strong key, never a source of truth: the document stays the durable input, and a
boot that finds no compiled world derives everything and runs the same world.

Before that lookup, `WorldCompileSession` can answer the composed document itself.
Its composition entry holds the merged JSON, the original chain bytes used for
the source hash, and every file, absence and directory listing read through
`CompileInputs` in `Puck.Assets`. The resolved path, catalog fingerprint, source
kind and compiler identity identify the entry; every recorded input must still
hold before it can answer. An edit to the source, a basis or an import causes a
miss. The same cache holds `.puck` compilations, with distinct keys for document
compilation and the test lowering requested by `puck test`. Boot compilation
omits test lowering. Both entry kinds stream their bytes and checksum into the
atomic file writer.

**The file.** A compiled world is a [chunk container](../reference/assets.md#chunk-containers)
with the magic `PWLD` and format version 2, named `<name>.puckb` after its
document (`moth.puck` maps to `moth.puckb`, and `puck.world.json` to `puck.puckb`). Its header
holds, in order, five keys. A boot whose engine build, catalog fingerprint or
instance identity differs ignores the whole file; otherwise it takes the file
when its source hash names the bytes the boot composed, and else when its
definition hash names the boot's parsed definition:

| Key | Holds |
|---|---|
| Engine build | The `sha256-64` pin over the registered chunk producers' normalized call graph and layouts (`CompiledWorldChunks.Code`, the shared `CodeClosure` walker), including applied updates to types the closure reads. Unrelated code in the same assembly preserves it. |
| Catalog fingerprint | The composition fingerprint of the machine catalog the document composed under. |
| Definition hash | The 64-bit content hash of the composed, undrawn definition's canonical JSON (`WorldDefinitionSerialization.Serialize`), the same `sha256-64` pin every other door computes over a definition. A `.puck` source and the document it compiles to key one compiled world. |
| Instance identity | The instance the definition's draws were seeded for; the desktop boot and `puck compile` use `boot`. |
| Source hash | The 64-bit content hash of the composed document bytes the definition was parsed from, or absent when the writer had none (a `.world.json` boot). Equal bytes parse to an equal definition at one engine build, so a `.puck` boot holding them reads its drawn definition from `DEFN` without parsing the authored one. |

Each chunk is one registered derivation's product, and each code appears once.
A chunk records the content hash of every input it read beyond the definition,
and a boot keeps a stored chunk only while every input still reads as recorded
and no chunk it depends on was derived afresh. A derivation has no version of
its own: the header's engine build moves with any change to code it runs. Otherwise the boot derives that chunk
and keeps the rest. Nothing is repaired or adapted.

| Code | Holds | Inputs |
|---|---|---|
| `DEFN` | The drawn, resolved definition as compact canonical JSON: the composed definition after its first-fill draws and the state references they fill, before host overrides, which every boot applies. Loading it parses the JSON in place of drawing again. | None |
| `ASST` | For every music, table, tune, and patch row, in order of family then name: the family, row name, authored source, and the source file's 64-bit content hash, or its absence. | Each distinct asset source, by its authored spelling, read beside the document ([paths a document names](#paths-a-document-names)) |
| `CURV` | Each drawn curve's exact compiled coefficients, stations and arc tables, in document order. `CompiledCurvatureSpline` reads and writes the binary form and refuses a foreign magic. Loading seeds the shared curve cache before admission. | None; it reads `DEFN` |

`CompiledWorldChunks` lists the derivations in the order they derive and load,
`DEFN` first; a later package registers its chunk with `With`, and the
container and header do not change. Live and per-device products are never
stored: GPU objects, machine instances, mounted addons, adjacency projections
and neighbour solids, and the live scene program.

**Where compiled worlds come from.** `puck compile` writes one beside each world
document it writes, and a `.world.json` path given to it contributes its compiled
world alone. The engine's build compiles no world: a release publish runs
`puck compile --tree <package> --output <out>` over an
[asset package](#asset-packages), which writes each compiled world beside its
document, copies every other file of the package, and writes the
[package store](../reference/shaders.md#the-builds-package-store), `packages/`,
at the root of its output, holding the compiled shader package of every source
its worlds' `views.graphs` rows name. A boot reads the store beside the document
it boots, so a released world compiles no shader on the player's device. A
module fragment, which does not parse and draw as a world on its own, has no
compiled world. A boot looks beside its document first and then in the
per-user `compiled-worlds` cache, which every boot on the device shares whatever
its [state root](../../src/Puck.World/README.md), takes the first compiled world
whose header is its own, and, when it derived any chunk, writes the whole
compiled world into that cache, named by the `sha256-64` hex of
the document's full path; it never writes beside the document. A file that
cannot be read or written costs a derivation and nothing else. The boot prints
one `[world] compiled world:` line after its `[world] definition:` line, naming
where it read the compiled world, the chunks it kept and derived, and where it
wrote one.

**What a boot counts.** The `world.boot` work source counts
`world.boot.compiled-hits`, one per boot whose drawn definition came from a
`DEFN` chunk, and `world.boot.chunk-derivations`, one per chunk derived afresh.
Both depend on what a boot finds on disk, so both are pacing-class. Each
composition count, document read, source compile/cache count and curve compile
is also pacing-class because persisted images can answer that work. Every
deterministic-class count reads the same whether or not a boot finds a compiled
world: a boot that parses its authored document counts that parse and not its
`DEFN` load, and a boot keyed by its composed bytes, which parses only `DEFN`,
counts that load as its one `world.boot.parses`. `puck counters` relies on that,
because its two backend legs share one per-user cache and only the first can
miss it.

A boot from a compiled world still validates the definition and compiles its
rules. A `.puck` boot whose composed bytes the compiled world names parses only
the drawn definition; a `.world.json` boot, or a compiled world keyed by another
spelling of the same definition, parses and serializes the authored document to
compute the definition hash. A held composition saves the merge, `DEFN` saves
the parse and the draw, and `CURV` saves the spline derivations. The hosted
asynchronous load and the replay drive draw without a compiled world. The work
still open, and the chunks that follow, are in
[the runtime and delivery plan](../plans/runtime-and-delivery.md#compiled-worlds).

## World relationships

The world model represents zones, player identities, alternate characters,
hubs, and games using the same document model. Ownership, joining, and movement
between them are relationships expressed through document fields, capabilities,
and submissions. The terms below explain how those relationships fit together.

| Relationship | What it means | Where it lives |
|---|---|---|
| **Ownership** | you hold authority over a document | identity, derived from the hosting platform's stable per-user id |
| **Joining** | you have the document, a snapshot, and the stream; you can see it | session admission |
| **Embodiment** | you have a *body* in it—strictly separate from joining | population entry |
| **Reference** | a world names another definition/address without asserting reachability | document row |
| **Destination** | a world selects a scoped identity/generation over one reference | document row |
| **Attestation** | a world signs a claim another world carries | issuer-signed slot |
| **Transfer** | a body moves from one world's authority to another's | submission |
| **Display** | a surface shows what a camera produces, in this world or a joined one | placement facet |

Frames use a producer and consumer relationship: a camera produces an image,
and a placement with a display facet consumes it. The pairing is document data.
A display facet is an optional property of a placement, alongside properties
such as solidity and emission; it does not introduce a separate content type.

Displaying another world's live view requires joining that world and rendering
its delivered state. Crossing into it acquires a body, a separate operation from
joining. A participant who has joined without acquiring a body can observe the
world without a separate spectator mode.

The authority decides what an observer receives through grants. It can provide
a full replica, a redacted projection, or rendered frames when state cannot be
shared. These are different fidelities of the same observation relationship.

## Terms

Client and server describe roles relative to a world. A host can be the authority
for an identity world while following four other worlds at the same time. The
role therefore belongs to a world relationship, rather than permanently to a
machine.

| Term | Means |
|---|---|
| **World** | a document and the simulation it defines—instantiated when something needs to run it, and durable when nothing does |
| **Instance** | a running copy of a world's simulation on some machine |
| **Authority** | the one instance of a world whose results define the accepted state |
| **Replica** | any other instance of it, ticking the same inputs, whose results are not |
| **Host** | the machine or process running instances |
| **Participant** | someone joined to a world; *embodied* if they hold a body in it |

An authority and a replica run the same simulation code and recorded inputs.
Only the authority decides the accepted state. Determinism allows that shared
execution model to support command-streamed screens, prediction, spectators,
and another engine presenting the simulation.

Common networking terms remain useful, with the following qualifications:

| You would say | Here it is | Where the analogy breaks |
|---|---|---|
| server | a host running an authority others accept | any world can be one, and nothing marks it as such |
| dedicated server | a host whose authorities have no embodied participant | otherwise identical to any other host |
| listen / player-hosted server | a host that is both an authority and embodied | the ordinary case, not a lesser one |
| client | a host running replicas, usually embodied | a replica runs the *same* simulation, not a thin viewer |
| zone, shard, realm | a world |—|
| dungeon instance | another world booted from the same document | needs no instancing system |
| character, alt | a world you own |—|
| account | the set of worlds you own | there is no tier above them |
| spectator | a participant joined but not embodied | not a mode |
| item, inventory | durable slots on a world you own; a scarce item is a record its issuer keeps, which your world references | the engine never learns what an item is |

The following terms describe the simulation and its document:

| Word | Means |
|---|---|
| **tick** | one fixed simulation step; everything deterministic is counted in ticks, never seconds |
| **taped** | recorded on the replay tape, so the same inputs reproduce the same state exactly |
| **submission** | a tick-stamped request into a world—intent, a command, a document change |
| **slot** | a named value on a body or a world; *durable* ones persist for a participant |
| **placement** | an instance of authored geometry positioned in a world |
| **facet** | an optional property a placement carries—solid, emitting, a region, a display |
| **grant** | permission for a principal to act on a subject; deny by default |
| **domain** | an issuing authority—*is* its root key's fingerprint, never a name |

## Invariants

The model requires the following six invariants.

1. **Exactly one world simulates a given body at a time.** Authority is never shared, never
   overlapped, never negotiated mid-tick.
2. **Foreign and nondeterministic state enters at one boundary**, tick-stamped and taped—never a
   mid-tick read of another document, of storage, or of a clock.
3. **The engine ships mechanisms; the game supplies names.** No `health`, no `lootTable`, no `quest`,
   no `aggro` in the schema. A level is a durable counter someone called a level.
4. **Never two mechanisms for one decision.** Two sources for one value compose by a stated rule.
5. **Meaning is bilateral.** The engine never adjudicates trust. It carries proof and enforces
   capabilities; whether a claim *counts* is the receiving world's policy.
6. **A world authorises its own inhabitants; the grant table gates outsiders.** An entity driven by
   an authored intent program has no principal, so entity-to-entity effects are authorised by what
   the world's own programs declare. Grants keep gating peers, addons and the console. Neither
   mechanism reaches into the other's half.

```mermaid
graph LR
  subgraph Owned["worlds you own"]
    ID["identity<br/><i>durable slots</i>"]
    ALT["alternate character"]
    HUB["hub<br/><i>screens = joined worlds</i>"]
  end
  subgraph Foreign["worlds you visit"]
    Z1["zone"]
    Z2["adjacent zone"]
    SRV["a shared world<br/><i>what you would call a server</i>"]
  end
  ID -->|reference| HUB
  ID -->|reference| ALT
  HUB -->|join + render| Z1
  HUB -->|join + render| SRV
  HUB ==>|body transfer| SRV
  Z1 <-->|ghosts + handoff| Z2
  SRV -->|signed claim| ID
  Z1 -->|write-back submission| ID
  classDef own fill:#1f6feb22,stroke:#1f6feb
  classDef vis fill:#8957e522,stroke:#8957e5
  class ID,ALT,HUB own
  class Z1,Z2,SRV vis
```

## Portal composition

Portal is a game-facing name, not an engine primitive:

```text
destination selection
+ joined-world display (optional)
+ embodiment transfer (optional)
+ trigger, geometry and presentation
= portal
```

Display without transfer is a television, spectator surface or scrying view. Transfer without
display is a blind transition, respawn or concealed doorway. Destination resolution without either
serves matchmaking and scripts. A conventional visible portal composes both consumers over one
resolution. Camera and surface remain producer and consumer; traveler selection remains a transfer
concern. Neither belongs in destination selection.

The same composition supports a display-only surface, a scripted transition,
matchmaking, or a visible portal. A visible portal resolves its destination once
and lets its display and transfer consumers address that same resolved session.

## Adjacency and crossing

Portals describe authored transitions between worlds. Continuous topology is authored independently,
through reciprocal `adjacencies` rows: each names a global persisted destination, the neighbour's
counterpart row, and an invisible rectangular boundary, and the validator fetches the neighbour
document and refuses by name an unreachable destination, a missing reverse edge, mismatched extents,
or a non-reciprocal frame. When two edge neighbours independently converge on the same fourth
authority, the compiler derives that corner peer and validation proves both two-hop reciprocal paths
— observation and interaction interest, never a diagonal ownership edge.

Authors declare physical and interaction envelopes; they never guess a transport strip. The compiler
derives one symmetric overlap depth from both bodies' reach, interaction/targeting reach, and two
slower-side delivery periods of closing speed, rounding outward—so weapon reach reaches topology
at author time rather than in production.

Ownership changes at the far side of a derived deadband, never at the authored plane, so an arrival
starts that far inside its new writer and the reciprocal pair closes. The deadband is derived from
whichever envelope the boundary's own geometry closes against—a wall against two body reaches plus
contact skin, a floor or ceiling against one authority step of the fastest vertical travel a kit's
holds admit, gravity over a step or a hold's terminal speed, plus contact skin. Those derived minima
cannot be reduced by a document. An adjacency may declare a non-negative `hysteresis` to widen its
deadband; both reciprocal rows must agree, and direct and corner projections widen their overlap
to cover it. The effective threshold is the larger of the authored value and the derived minimum.
The floor deadband grows as the authority rate falls, and at the default rate it is comparable
to a body's height, so a destination needs that much clear space past the plane. A body settling or
hovering under its holds never crosses back in one step, so it changes writer at most once; a body
descending on purpose clears the deadband in a few steps, with the neighbour's field serving its
contact meanwhile. Vertical motion no hold bounds, a full-lift row or a vertical-velocity effect,
can pass the deadband in one step, and then the body is handed over once, because the sweep tests
the whole step.

Crossing maps a traveler through the pair's isometry, a distance-preserving
transformation. The point where its swept segment intersects the boundary maps
to the corresponding point on the other side. This preserves off-center arrival
and continuous terrain without adding a separate crossing transform.

That isometry is a rotation about world up — the validator refuses a pair whose map is anything else
— and the turn it applies is `counterpartYaw - thisYaw - 180` degrees. Two faces pointing at each
other are 180 degrees apart and map as the identity, so a body arrives at the same world point,
keeping its heading and its velocity, and any other authored pair turns it by the remainder. A local
seat following the body turns its view by the same turn, its eased chase boom included, so it looks
along what the door's window showed. One rule does it for every jump the body takes: a crossing
within the seat's authority turns the view as it happens, and every other jump (a pose, or a new
route claim when a door, a seam or a spawn hands the body to another authority, here or in another
process) turns it by the turn the body was seen to take since the view last observed it
(`WorldSeatViewState.ObserveBody`). The seat rig's `jump` chooses between keeping that place, the
default, and recentring behind the body. Every traveler carries its accumulated arrival turn, the sum
of those turns reduced to `[-pi, pi]`, through each transfer. A
boundary's rectangle takes its right axis from its yaw whatever its pitch, so the formula holds
unchanged for a boundary lying flat: there the yaw no longer contributes to the outward direction
and becomes the rectangle's roll about the vertical, which means an untwisted floor seam authors its
two yaws 180 degrees apart exactly as a wall pair does — pitch -90 above facing down, pitch +90 and
the opposite yaw below facing up. A flat pair authored at one yaw on both sides is a seam with a
half turn in it, and a body dropped off the rim arrives on the far side of the plane's centre facing
backwards. `world.adjacencies` echoes the turn in force (`turn=`) beside the ownership threshold
(`threshold=`) so an author can read a twisted seam off the console rather than off a body.
The depth past the threshold carries through unchanged: a deliberate continuity property. A
portal door pair maps the same way: a door fires when a traveller's origin passes through its glass,
within its opening, and the traveller lands just as far through the counterpart's glass, walking out
of it ([decision](../decisions/engine-design.md#a-portal-is-a-plane-a-body-passes-through)). While a
traveller stands in an opening, contact with its world's geometry behind the glass is ignored, so a
door laid on the ground lets a body drop through it. A counterpart fires only for an origin passing in
through its front, and the arrival latches the traveller as already through any door it lands behind,
so walking out of the counterpart's glass fires nothing and a crossing never bounces; only turning
round and walking back into its front fires the way back. A pair standing in one world carries the
traveller in place, as continuous motion: its index and state stay, and its points and directions move
through the isometry. Scanning
is swept per actual step, so a high-speed body cannot tunnel through a face between samples, and a
body crossing several faces in one step resolves to exactly one winner. The neighbour arrives over
the session-mirror observation plane—wire-shaped delivered data, never a reach into a sibling
instance's live objects.

## References, destinations, and sessions

`WorldReference` is the authored naming/address layer. It asserts naming intent, not durable
identity, existence, reachability or authority; a document path is a local bootstrap locator, not a
remote address. The reference/resolver boundary answers which durable definition or authority is
meant without pretending path spelling is identity.

`WorldDestination` layers scoped selection over exactly one reference:

```text
WorldDestination
  name
  reference                 # names exactly one WorldReference
  durability                # ephemeral | persisted
  scope                     # user | group | global
  groupSelector             # required iff scope=group; $type union below
  starts                    # whether standing reads start it; default false
  generation policy         # target-resolved; never a source-host counter

WorldGroupSelector
  {$type: named,  group: <group-id>}
  {$type: tagged, tag: <tag>}
```

It never repeats `WorldReference.Document`. Several destinations may select one definition
differently: a fresh group dungeon, a persisted user workshop and a shared global zone can all point
at the same reference. Future group-selection forms widen `WorldGroupSelector` with another `$type`
arm rather than adding parallel optional fields. Destinations are boot-authored document data;
making them live-editable is a complete mutation-axis addition, never an accidental consequence of
the row existing.

A world's standing reads of a destination (a followed row, a sky view, a seam's neighbour) read it
only while something else runs it, and start it only when the row says `starts`; a traveller's
arrival and a window a world places start it regardless
([decision](../decisions/worlds-and-federation.md#who-a-follower-follows-and-what-a-read-starts)).

`ResolvedWorldSession` is target-issued runtime state, never authored:

```text
ResolvedWorldSession
  destination id
  durable world id
  current authority/session id and epoch
  unembodied session authority
  resolved scope key
  target-issued generation id
  destination presentation clock
```

Locality is absent from authored selection. A resolver may reach an in-process authority, start or
hydrate one locally, or connect to a remote authority. A durable world id is opaque, target-issued
and namespaced by the target authority domain. For a persisted world it remains stable across
suspend, hydration, restart and migration. A locator, process-local instance name and source-host
counter are resolution evidence at most; none is durable identity.

## Resolve once; consume with separate lifetimes

Display and crossing share one resolver-owned identity. They independently acquire it; a
transfer-only portal has no display object to own a session. Resolving an ephemeral destination once
for display and again for transfer could show dungeon A and enter dungeon B.

```text
Resolve(destination, verified claims) -> ResolvedWorldSession

ResolvedWorldSession.Observe(projection request) -> ObserveLease
ResolvedWorldSession.PrepareEntry(cohort)          -> EntryReservation
EntryReservation.Commit()                         -> embodied participants
```

The consumers do not share one disposable lease. An observation lease is reference-counted and
disposable. An entry reservation is transactional, survives display teardown, and supports abort
and target-clock timeout. Closing a view cannot cancel a transfer already preparing; a failed
transfer cannot leak an observation or population slot.

## Durability, scope, and generation

`ephemeral|persisted` describes world identity:

- **Ephemeral** creates a target-issued generation that is not recovered after its lifecycle ends.
- **Persisted** names durable simulation state that may unload, hydrate or move between hosts. It
  does not mean “retain this process object.”

`user|group|global` chooses the scoped identity/generation:

- **User** resolves locally to the entering seat's owned-identity world—the identity is the user. An
  anonymous seat refuses by name rather than minting an identity. Federated, the equivalent key is
  the authenticated platform user id.
- **Group / named** (`{$type:named, group:<group-id>}`) assigns the destination to exactly one
  authored group. Every traveler must prove membership in that group.
- **Group / tagged** (`{$type:tagged, tag:<tag>}`) selects the traveler's unique verified membership
  claim carrying the authored tag. Group rows/claims therefore gain a taggable member. Zero matching
  memberships and multiple matching memberships are distinct named refusals; the engine never picks
  one silently.
- **Global** selects the destination's shared key.

Scope is not permission. A global destination can remain private; a user destination can refuse its
user. Seat indices, peer indices and unqualified local group strings are not portable scope keys.
One entry reservation addresses one resolved scope key. A multi-user party entering a user-scoped
destination therefore receives a named scope-mismatch refusal. A named-group party proceeds only
when every member proves that named group. A tagged-group party proceeds only when each member's
unique tagged claim resolves to the same issuer-qualified group key. The engine does not silently
choose the triggering seat's user world or split one allegedly atomic cohort across worlds.

For an ephemeral destination, passive observation neither mints a new generation on every lookup nor
keeps a completed generation alive forever:

1. the target issues a candidate on first scoped resolution, minted only once its instance runs;
2. display and entry reservations address that candidate;
3. first committed entry claims it, and later entries in the scope join it;
4. target-authored completion/abandonment policy makes it terminal once no entry reservation or
   embodied participant remains;
5. observers may retain its terminal projection, while the next resolve receives a new generation.

An explicit reset ends a generation through the same target decision. Releasing an observation lease
alone never advances it.

## Authored per-world time

Each world declares its simulation rate in the document (`simulation.rateHz`); the compiler derives
every step-dependent value and refuses an invalid declaration. Rate is an integer hertz value. Zero
is valid and means a static world that does not advance. Every nonzero rate must divide
`FixedTickConversion.TicksPerSecond` (50400) exactly, so one simulation step is an integral number of
engine ticks. There is no conventional-rate enum or whitelist: 45 Hz and 90 Hz are required rates,
and every other positive divisor is equally expressible.

The divisibility rule stops at the engine-time boundary. A consumer whose own clock does not divide
evenly by the world rate carries its remainder across steps; it never constrains the authored rate to
make its own division convenient. Continuous audio stepping therefore uses a remainder-carry
accumulator (`AudioMixer.AdvanceStepFrames`) so 90 Hz emits the exact long-run 533, 533, 534, …
frame sequence rather than rounding or refusing the rate; the fixed 240 Hz
`AudioMixer.FramesPerSimStep` is exact only at that rate. The
same rule applies to every derived subsystem.

Authors express motion, acceleration, durations and other time quantities in seconds (`u/s`,
`u/s²`), never as per-tick values or raw tick counts. The compiler owns discretization against each
world's rate. Physics/interactivity floors and other compiler-derived bands bind only while a world
ticks; rate zero has no step and therefore no active per-step floor.

Pause/resume is a live authority/operator lever over the authored rate. `world.rate pause` makes the
effective rate zero without overwriting the declared rate; `world.rate resume` restores that exact
declared rate. This live pause is deliberately not persisted: it is an operational hold, and keeping
the declaration intact makes resume lossless. Durable stopped state uses the document mechanism by
writing `simulation.rateHz = 0`, so save/reload remains stopped. A nonzero document rate write is a
durable live rate change and atomically recompiles every rate-derived table before the new step width
takes effect.

Pause is never view-driven. Closing, hiding or throttling a portal view releases presentation work
but cannot pause an embodied destination. Only the destination authority/operator can pause it.

A world's document may let attention decide whether it steps. `simulation.stepsAt` names the least
attention (`WorldAttention`: `Unobserved`, `Glimpsed`, `Watched`, `Occupied`) the world steps at;
absent, it is `Unobserved` and the world steps on every tick. The host that runs the world reads its
attention once a host step from authority facts alone: who stands in it, which worlds hold a session
on it and how closely each of those is attended, how far each observing surface's attention reaches
(a session source's `attention`, distances from the surface to the nearest occupied body of the
declaring world), and whether an observer in another process is attached. No presentation enters the
reading. Below its bar the world lapses: it takes no step, and `WorldTick.Lapse` moves its tick
ordinal and engine tick over the ticks it banked, so its advancing rows, cycles, music clock and
deadlines read what they would have read had it stepped, while its bodies, rules and machines stand
where the last step left them. A document operation or an intent that reaches a lapsed world waits
for a step and owes the world one. A lapse is not a pause: the world's clocks keep the master
timeline's time, and it steps on its own schedule the moment its attention returns. The host writes
each lapse on the row's tape (`WorldReplayEntry.Lapse`), and a replay applies it, so a recorded world
lapses exactly as an unrecorded one does. A world with an adjacency and a world holding a transfer
never lapse. `world.rate` reads back each instance's attention, its bar, its
lapsed ticks and the body advances its population has run
([decision](../decisions/worlds-and-federation.md#simulation-follows-attention)).
`world.rate` reads back declared rate, effective rate, paused state, step width (or `stopped`), and
the compiler-derived admissible band/floors with their named constraints; derivation is queryable,
not only a validator refusal.

Every live world owns its scheduling accumulator, deadline, step ordinal and elapsed engine time.
Changing step width preserves monotonic step ordinal and elapsed engine time; it never recomputes an
ordinal as `elapsedTicks / stepTicks`. A rate-zero world remains resident and observable but receives
no simulation steps until its effective rate becomes nonzero.

At rate zero, reconnect parking uses an explicit state with no expiration. A parked body's
`ParkedRemainingTicks` is `null` when no simulation tick can expire it, `world.parked` reads that as
`remaining=never deadline=never`, and the reserved `$parked:` rule fact compares as positive
infinity: equal to another forever fact, greater than every finite value, and never less than or
equal to one. Copying a forever fact into a numeric state cell does not fire because there is no
representable value to store. No `int.MaxValue` or other finite sentinel participates in comparison,
copy, deadline or persistence arithmetic.

## Joining, authority, and admission

An operator holds `Operate/all` in that world. Console and the world’s own
program have it structurally; seats, live peers and live sessions acquire it
through the grant table, including role-qualified groups and ownership.
Remote holders must retain Replica entitlement. Addons cannot acquire it.

`WorldGrants.IsOperator` is the live predicate at reads, writes and command
dispatch. `WorldGrants` admits effective-authority transitions against the
actor’s authority before the transaction and the whole proposed graph. Only
an admitted transition can install grants or groups; batch prefixes are
checked too. Operator group membership, roles, ownership and any referenced
membership state are operator-owned. Ordinary seats keep explicitly budgeted
controls and own-body consent. Operate grants full world authority, while
Host commands still require the host console.

Admission templates may mint Operate only for one exact subject at Replica:
pinned SignsDirectly or exact OAuth. Vouches, either FederatedAuthority form,
wildcard domains or subjects, and lower tiers refuse. Runtime grants cannot
promote a lower-tier peer or launder an addon through a group.

`world.peer.disconnect <peer>` closes the generation’s command admission and
transport together. Revocation changes the recipient view immediately and
reseeds its existing delivery cursor at the ordered delivery boundary.

An unembodied joined session is the ordinary shape behind a portal display. The target chooses a full
replica, redacted state projection or frames. A body-indexed principal cannot represent that
participant, so a session has a principal of its own, written `session:<ordinal>:<epoch>`.
`WorldServer.TryAdmitSession` asks the world's own `admission` rows what a viewer observing from a
named authority is granted, through the same arrival verdict an authenticated authority receives. The
session takes no population entry and no body. It holds only the verdict's rows that name a subject,
such as `Mutate` over one placement row, and it acts through the ordinary grant door like any other
untrusted principal: its rows are metered and it cannot hold a wildcard.

A session's authority lives exactly as long as the session. `EndSession` revokes every row it holds
and retires its epoch, so a submission still naming it is refused as `world.session.stale`, and a
reused ordinal carries a later epoch. A rebuild ends every session. A session remembers which
`admission` row admitted it, so a live admission change ends only the sessions whose row is gone
or now discloses another tier, and a narrowed row takes only the grants it no longer mints. A checkpoint holds the live
sessions and each ordinal's last epoch. Restoring replaces that timeline's allocator exactly,
so replaying the same admission mints the same principal; epochs from the discarded future do not
leak into it. Admission, embodiment and ending ride the replay tape as server events, and a tape armed while
a session lives opens with that session as it stands, so a session's authorized mutation replays with
the same outcome.

Embodiment adds body authority without turning observation into a body. `TryEmbodySession` mints the
verdict's body-relative rows, such as `Drive` over the body, onto the same principal. The body is one
the population already allocated and no remote peer occupies. When a later generation takes that
body, through a peer admission or a seat join, the session's rows over it are revoked, so it never
drives the next occupant.

A session belongs to the world that admitted it. The peer and federated wires refuse any submission
that names a session principal (`SessionPrincipalRemote`), so a remote or federated session is not
admitted.

Crossing asks for embodiment. Successful target admission allocates a population entry and produces
concrete `Drive/body:<allocated-id>` authority. Do not add `Enter`: the capability vocabulary already expresses body admission.

A destination declaration grants nothing. Resolution is bilateral:

```text
source-authored destination
+ verified source/user/group claims
+ target-authored admission and disclosure policy
= materialized session capabilities
```

Verified claims are evidence normalized by the local or remote authentication boundary, never ids
asserted by a serialized request. Remote evidence carries issuer-qualified authority, document, user
and group identities plus audience, expiry, replay protection or channel binding, and membership
proof. The target reads its own durable policy before any participant authority exists.

Admission policy needs explicit algebra. Predicates within one selector are conjunctive;
alternatives are explicit alternatives. Acceptance derives the session's capabilities and resource
limits together: permitted durability/scope combinations, capacity, quotas, generation rate,
projection fidelity and backpressure. These are not fields forced into a per-tick grant budget and
not a second trust list that can disagree with grants.

Disclosure fidelity is authored on the `admission` row as one of three tiers, decided once at
admission and read by every remote egress: `frames` (pixels only, no document), `presentation`
(`puck.world.projection.v1` — the visitor's rendered and embodied-from state, with no member to
carry the logic or authority sections), or `replica` (the whole world document, the sanctioned
download). An absent tier resolves to `presentation`, so a world authored before the field existed
hands out no replica. A counterpart proves a border with a signed
attestation over the crossing rather than by handing over its world; assembling a derived corner from
several such proofs ranks a resolved document over a verified attestation over a plain one,
first-of-kind winning, so only the first two ever complete a corner. Snapshot delivery separately
carries a per-observer disclosure policy applied at the output hub's sink boundary, defaulting to
disclose-all.

A traveler crossing a seam discloses its identity projection and nothing else: its id, name and
color, the two motion rates, the record pools its `identity.travel` names crossing, and its facts
row. The rest of its owned document never travels: state rows, home record pools (the menu's
notes), binding layers, the private HUD panel, the seat look, grants and
controller history. The rule holds on every path a crossing takes: a reservation, a commit, a
commit retried after its source restarts, and a colocated crossing, which is the same interface
short-circuited. Every durable leaf a crossing writes records the projection alone: a crossing-log
record, a taped arrival, and a checkpoint's escrow, in-doubt and body rows. A destination that needs
another identity field discloses it by adding that field to the projection.

An identity with no written fact carries an empty facts row with its authored name and capacity,
so its first write abroad observes the same bound as a write at home.

A visitor's facts and records live on its travelling projection. A destination's `setIdentityFact`
or record write changes that copy, and the next crossing carries it on; a destination never saves
a visitor into its own owned-world catalog. A local seat coming home rebinds to the identity it left
with: the arrival lands at the seat whose incarnation this authority minted, carrying the id of an
identity this authority's catalog owns. That identity adopts the carried facts and records, and
only those, and is saved after every landing succeeds and the arrival record is durable. A rolled-back
arrival leaves the owned identity and its saved document unchanged. An id match alone is not enough,
since every catalog seeds identities from its template. Facts another world wrote are unsigned: provenance attestation for carried state
does not exist yet, so an owner adopts whatever a visited world wrote onto its traveler.
The settled design narrows this at one write door: a visited world writes only
in its own package's namespace and never a home-scoped class, and remote
adoption is built only as signed submissions
([what a visited world may write](../decisions/worlds-and-federation.md#what-a-visited-world-may-write)).
Remote round trips do not adopt: a remote incarnation claim is unauthenticated, and a federation
reservation has no field that could ask for a local seat, so it is always a peer admission. Remote
home adoption remains deferred. Checkpoint restore rebinds a local home seat to its restored owned
identity; a visitor with a colliding id keeps its travelling projection. Recovery applies a logged
departure's facts and records to the owned identity before live writes resume: they are the
authority's own state newer than its checkpoint. An in-doubt transfer already captured in a
checkpoint uses that checkpoint's catalog. An eventual abort reseats and saves the current owned
identity, so neither the departure's facts nor owner writes made while recovery waits are lost.

Replay verification saves no identity. A replay is a function of its tape: the tape records the
projection a home arrival's seat was bound to once its owned identity adopted what it carried, a
partial adoption included, and a re-driven home arrival binds exactly that projection, its facts and
records included, in a detached identity, and takes nothing from the live catalog. Travelers of one
arrival that come home under one owned identity bind that one identity live, so a later traveler's
adoption is what every one of them holds: the tape records each binding once every adoption has run,
and the re-drive binds them to one shared detached identity, so a write through one seat reaches the
others exactly as it did live. It reports on `replay.profile` where the owned identity as it
stands now differs from the taped projection, as a pinned seat's drifted rate is reported, so an
owner's edit since the recording is named without making the replay diverge. A live
`replay.drive` refuses a tape that lands travelers or sends them to another authority. It seats each profiled seat on such a detached
copy too, and when the drive ends or is cancelled every seat this authority's catalog owns rebinds to
the live catalog identity and the copy is discarded: a write the drive made never reaches the catalog,
the same differences are reported on `replay.profile`, and a write after the drive is saved again. A
seat the catalog does not own keeps what it carries. A drive that ends in a fork records the switch on the fork's own tape,
at the head of its first tick, so the fork's tape holds the identity the fork continues with.

A world names a cross-owner neighbour without reaching its storage directly — worlds are users, so one
owner's storage container is never reachable from another's. A cross-owner reference resolves through
an API counterpart resolver that fetches the named owner's published claim, verifies its chain against
the reading world's own admission entries, and binds the verified subject to the reference's named
owner before it can ever return a verified attestation.

## Observation and display

An observation feed provides:

- disposable subscriptions;
- a retained, non-consuming primer containing at least live definition/projection metadata and the
  current snapshot;
- ordered revisions plus authority/session epoch;
- per-sink exception isolation with detach-on-fault;
- bounded queues and backpressure;
- redaction and fidelity enforcement at every projection/read door, including queries;
- the destination presentation clock, read from each image's engine tick and the interval since the image before
  it, which a sampled stream delivers as the whole sampled interval rather than one tick's width
  (`WorldSessionMirror.PresentationSeconds`); an image at the tick already held, such as a paused world's edit, starts
  no interval and leaves the clock where it was. One rule decides that (`WorldSessionMirror.StartsInterval`), and every
  per-image endpoint reads it: such an image replaces the current pose, sampled size, net node and bound state value
  (the field cells and action state it carries included) in place and keeps the previous one, so a paused edit
  mid-interpolation moves a body or an eased value by the edit alone. The state mirror reads each image once, in one
  refresh under that decision (`WorldStateMirror.Advance`), so no bound value is shifted twice in one tick. The local view's
  frame clock stands at the same time as the poses (`WorldSessionMirror.PresentationTicksAt`), so a local view and a
  session view of one world read one clock. Everything of the world that moves over time in either view moves on it: the
  frame's time, a named camera's boom, the creations' animation and a surface text's effects, so all of it stops while
  the world is paused. What stands outside the world reads the host's own interval (the window layout's transitions, a
  seat camera's response to its player's look, the HUD), and a camera program that stands outside it says so with
  `clock: Wall`.

The in-process output hub delivers synchronously on the tick thread. Its snapshots borrow reused storage,
so each sink consumes or copies them before returning. The federation projection sink copies encoded records
into a per-subscription queue bounded at several seconds of deliveries (`WorldFederationProjectionSink.PendingDeliveryLimit`), so a link that stalls or bunches deliveries for a moment loses nothing.
When that queue fills, the subscriber is behind: it is sent nothing more, and nothing is composed for it, while
its wire drains. A snapshot alone cannot repair a missed definition revision or authority route, so the stream does
not skip ahead record by record. Once the queue has drained to `ResumeDeliveryLimit`, the next delivery cuts the
stream to a new generation and sends the whole disclosed document, whose record carries the cut, then the route
if one was missed and a primer snapshot, so a slow observer catches up on the stream it holds at the rate its link carries.
The queued records keep their order ahead of the cut. A subscriber whose wire has not drained within
`StalledDeliveryLimit` deliveries is stalled: it detaches with `world.observation.backpressure`, the stream ends
with a projection invalidation, and the peer reopens for a fresh primer. A retired authority route detaches with
`world.observation.invalidated`. A traveler that moves to another authority ends only the segment that served it,
with `world.observation.moved`: the authority that holds the recipient's connection keeps the stream open and
opens its next segment where the traveler stands, its own view or the other authority's relayed along the
committed route (`WorldTravelerProjection`). Every segment stamps from the stream's one lineage
(`WorldStreamLineage`), so the handoff reaches the recipient as one record of the stream it is bound to, the whole
document of the world the traveler now stands in, which carries the cut, then the route and a primer, and its ingress orders both authorities' records as one stream. A
composition its recipient's disclosure refuses
(`WorldDisclosureException`) with `world.observation.disclosure`. A record the receiver's cap for its kind
(`WorldFederationCodec.MaxResponseBytes`) would refuse detaches with `world.observation.oversize` instead of
being sent; a snapshot's cap is the federation frame ceiling, which a primer's cells and the rest of the
snapshot share. Any other failure to compose is a fault, and faulting sinks still detach independently.

Session queries cross the same disclosure decision as delivery. A `Frames` session reads no query result;
`Presentation` sessions can query only recipient-filtered state observations, whose projection is also used
for delivery. Authoritative readbacks require a `Replica` admission and disclose-all observer policy. A
session whose observation has ended has no query read door. Session state read views use the delivered tier's
definition projection and ask the query door's own decision before they mint one: Frames sessions, ended or
retired sessions and sessions without `observe all` are refused there too.

A session screen observes its destination as a session. When the screen binds,
`WorldServer.TryObserveAsSession` admits one against the destination's own `admission` rows for
the viewer's authority, and releasing the screen ends it. The screen's mirror starts knowing nothing
of the destination and is delivered what the admission's tier discloses: the definition at
`Replica`, a projection composed for the session at `Presentation`, nothing at `Frames`. Delivery
runs only while the session holds `observe all`, the one wildcard a session may hold; revoking it
stops the mirror, and granting it again catches the mirror up with the current disclosed definition
first. A destination that admits no viewer binds the screen dark and says why, and a destination
that ends the session, as a rebuild does, is asked to admit the screen again. A destination a
session screen shows therefore authors an admission row that grants `observe all` with a budget.

Below the replica tier, each recipient, a session screen or a federation observer, is fed by its own
`WorldProjectionFeed`. Its first delivery is the whole projection; after that it is sent only the
members of its projection that changed, as a delta that `WorldProjectionHold` merges over the projection
the recipient holds, and nothing when nothing changed. While the document's frame, the recipient's
audience and every row a document value references stand, a delivery is composed from the rows the
arena's journal names as moved and nothing else: each is read as the shared image its audience is
disclosed of it (`WorldDisclosureImages`), and the rows and cells that changed are written into the
delta directly, each replacing its row or cell by name. Any other change composes the projection whole
once and sends the document delta (`WorldDocumentBasis.Diff`, the delta a basis uses). A delta of values alone (the timeline, the observations, the provenance) reaches the
recipient as a state delivery rather than a new definition, and a session's state mirror reads it at the
tick it was stamped with, even when no body snapshot was sampled there; on the federation wire it travels
as a `ProjectionDelta` frame. A delta that changes which rows are observed, their order, or their cells'
keys installs a new definition instead, so bindings resolve their row ordinals again. A
peer's projection and deltas are read through `WorldJsonContext.Untrusted`, which refuses duplicate
members and nulls the model does not admit, and a delta that does not hydrate leaves the held
projection unchanged. Projections and deltas travel as compact canonical JSON
(`WorldProjection.SerializeCompact`), as does a replica's whole definition
(`WorldDefinitionSerialization.SerializeCompact`); the indented canonical forms are kept for what hashes, stores
or displays a document.

A projection's `prototypes` rows carry their local `id` and a full `sha256/` content pin.
The pin names the compact canonical creation document and mesh, independently of the prototype's
name in a world. State-backed values are disclosed and flattened before the body is hashed. The
recipient resolves each reference through `Puck.Assets.ContentAddressedStore`, shared under the
per-user `projections` directory across joins and worlds. Hosts can configure the shared content store
before its first use; feeds and recipients can also take an explicit store. A missing body is fetched through the
authenticated federation request lane; its bytes must match the pin before they enter the cache or
hydrate a projection. A rejoin sends no cached prototype bodies, and a changed prototype fetches only
its new body. The `world.projection.prototype-fetches` and `world.projection.prototype-bytes`
counters record those fetches separately from projection and delta bytes.
Those two counters, and compositions that include fetch authorization, are pacing-class because
the recipient cache survives runs; the laws count them against explicit cold and warm caches.

A content pin grants no access. Every fetch recomposes the recipient's current projection and
requires the requested pin to occur in it. Traveler fetches follow the existing committed forwarding
route, carrying its disclosure ceiling and hop bound, and each hop checks its current admission;
the final authority checks the traveler's Observe grant. A frames-tier request, an unknown pin or a
prototype no longer disclosed is refused. The content store has no unrestricted remote read door.
Only the projection's disclosed body crosses; owned identity documents stay at home.

A projection carries a timeline's tick clocks as authored, and each state clock a carried value keys on
as an anchored clock: an anchor of its phase (`WorldClockAnchor`: the engine tick, the phase as a `u64`
share of a turn, which for a Fixed row is its fractional bits exactly, and the row's base with the
polynomial its accumulation follows from there, in raw units over the engine ticks elapsed), never the
row it reads. The recipient predicts the phase from the anchor at the tick it presents, through the same
`WorldClockAnchor.Predict` the authority uses (the base plus the curve truncated toward zero, the
authority's own read), and `WorldClockAnchorLedger` sends a new anchor at exactly the authoritative ticks
that prediction misses the authority's own phase. An anchor carries a curve only over a span the
authority proves: a Fixed slot whose one trait is an advance, affine or nested on parent clocks
(`StateAdvance.By`), whose composed polynomial (`StateArena.TryReadClockCurve`) reads this tick and the
next exactly. An affine advance's curve has degree one; a nested one's is its rate's integral composed
with its parents' curves, and lasts until a parent crosses a piece of its rate's shape, where the
prediction misses and the next anchor carries the next piece. Every other movement, a cycle's staircase,
an eased row, a clamped row or a seek, carries no curve and re-anchors wherever the phase moves, so a sky
held still or moving along a proved span sends nothing.
A state clock is a reading of its row's slot, and a bindable bound to a state cell a reading of that
cell (of every cell of its row when it reads per body), so a recipient that may not read one refuses the
composition by name before any derived value is emitted, rather than presenting the value at its
fallback. A row a presented bindable binds that the recipient may read crosses as an observation of the
cells it may read, whether or not the row declares a policy, and moves with the row's deltas. An
observed row carries its declared envelope, and an observed cell holds its stored value beside the one
value-over-time trait that governs it and the clock that trait reads: an advance's base and epoch engine
tick, a cycle's phase, epoch tick and substep remainder, or an eased cell's target with the dynamics row
it eases by and its follower's epoch tick, position and velocity. A `.$target` read answers the stored
target. The recipient evaluates the trait with the engine's own fixed-point computation, over the
dynamics rows its projection carries, so a bound read presents what the authority presents at every
tick. Only a write or a jump of the authoritative state changes an observation, and each composes the
projection: every jump (a whole-document rebuild by `world.reset`, `world.load` or `world.reload`, an
undo, a replay drive, and a checkpoint restore) marks the definition for
the one delivery door (`WorldDocument.MarkDefinitionDeliveryPending`), and a restore, which completes
outside the tick, delivers at once. A history seek is one jump however it gets there: it withholds every
delivery of its span (its restore, a load-door install, each re-simulated tick's state and snapshot)
and then delivers the restored definition and the target tick's snapshot once. So the per-tick step sends anchors alone and nothing while a value
only moves as its trait says; the `world.projection` work
source counts every composition. A late view hydrates the exact current phase; while a
clock's row holds no number, an early view keeps predicting its last anchor and a late view seeds from
the phase the world loaded with, or zero clamped into the row's closed envelope. The last anchor per
recipient per clock is a counted row under the `world.projection` work source. It is the only anchor
kept: one replaced before a delivery reached the recipient is gone. A recipient therefore presents the
latest authoritative tick it was told about and predicts only forward from the anchor it holds. A frame
that interpolates toward the delivery that brought an anchor presents the anchor's own phase, and
`WorldClockAnchor.Predict` refuses a tick before its anchor by name. A held anchor ahead of the
authority's tick is stale: the authority was restored or sought behind it. The next composition or step
drops it, released like any other anchor row, and carries what a fresh recipient would hold at that
tick: the clock's own anchor, its seed while its row holds no number, or no anchor. A recipient therefore
never holds a frozen phase from a future the authority never presented. The anchor row is also released
when the recipient leaves or loses disclosure, when its projection stops carrying the clock, or when its
stream detaches, without waiting for the socket to drain.

A portal window renders its destination from its own disclosed mirror unless the destination's
authority proves that the window's session is handed the scene a whole reader is handed
(`WorldSceneProof`). The authority issues the proof as it composes each delivery to a `Replica`
session: it compares the content identity of the session's scene inputs
(`WorldRecipientView.SceneIdentity`: the disclosed document less its state rows, and for each row a
scene reads, `WorldSceneInputs` and the rows the placements read, whether the session reads it whole
and otherwise its image) with an operator's, and requires an observer disclosure that redacts no body.
A row no scene reads, such as a sealed inbox, never refuses sharing; a row the scene does read, such
as the card row the shedding table deals its faces from, does. The proof covers a range of the
authority's deliveries and closes at the first delivery that differs or when the session stops
observing, at a cut or when a checkpoint is restored. It holds from the last record the session's stream was handed
and from the record of the authority's own fan-out it was settled in, whose records are numbered as a spanned stream's
are (`WorldProofStart`), so a frame of either read before the change that made it true is refused even at the same
tick, and the next frame read after it is covered without another step. The window joins the scene the presentation keeps for
the destination's endpoint while the proof holds (`WorldInstanceHost.ShareOf`), and draws from it only on a
frame whose own stamp of the deliveries it was composed from the proof covers
(`WorldScreenBinder.FramesShared`), being paused otherwise; disclosure is never traded for the memory the shared residency saves, and
the window's input stays on the session either way. A frame is drawn only when a proof it is judged by names its stream and
generation (`WorldSceneShare.Names`). When the frame the presentation captured is covered and the one its tables still hold is
not, the window stays paused and the residency owes a preparation on every frame until a pack replaces the refused frame
(`SdfWorldResidency.RefusePackedFrame`), so a window that is the residency's only reader is not left paused.

A world presented from another authority's delivery learns what its screens observe from a relayed table
(`WorldSessionRelay`). A screen whose session is disclosed exactly what the stream is carries the ordinal of the table
record that opened the unbroken run over which its authority found it so (`WorldRelayedSession.Since`), and the proof the
presentation copies (`WorldRelayedSession.Proof`, made by the one maker of every proof, `WorldSceneShare.Issue`)
covers only images of that stream's generation read once that table was taken: a frame carries the ordinal of the latest record whose content its mirror had applied
(`WorldFrameDelivery.Revision`), so an image delivered before the run opened is refused even at the same tick, as a
paused world's edit delivers again at the tick it stands at. The authority relays the table ahead of every other record
of a tick, so the table that withholds a session reaches the reader before any content of the tick that ended the run,
and sends a snapshot after a table that opens a run whatever its cadence, so the run's first covered image follows at
once. A cut forgets the table sent, so no run goes on across generations, and the generation's table goes between the
record that opens it and the snapshot that completes it on every path that opens one, a restored checkpoint's primer
included.

A world's authority owns the sessions its screens and named infinity layers observe through.
`WorldInstanceHost` opens one for every screen or placement face whose source is a session and every
named sky view whose layer names a destination. A screen index and a layer name identify separate
observations, even when both resolve the same destination. An edit that changes the destination or
removes the observer closes its session; an edit of its rendering members keeps it. The host asks a
destination that ended a session to admit its observer again and stops a destination left with
neither an observer nor anyone in it, as it stops one whose admission it just refused. These
sessions follow the boot world's nesting depth, including worlds a traveller stands in and worlds
they observe through another session. A paused or stopped world keeps its sessions in step with its
definition and occupants, but forwards no input. An applied administrative edit
also broadcasts a snapshot at the unchanged tick, so Replica sessions receive
arena cell changes immediately while simulation is paused or stopped.
Presentation reads `ScreenSession` or
`InfinitySession` and renders that session's disclosed mirror. Only physical portal faces forward
input; an infinity layer opens no control route.

A click through a portal reaches the destination's rules as the session's input. A body engages the
portal face with `Control` over it, as it engages a machine screen, and the fold routes its
per-tick intent, the one its seat already submits and the tape already records, through the face:
while its pointer ray passes through the glass from the front, the ray is mapped through the door the
portal's counterpart names, in fixed point, and its channels are carried by name into the
destination's own. The forward travels the destination's own link, so the destination's tape
records it like any other input, and a destination that is not taking input (paused, stopped, held,
or driving its own tape) is sent nothing until it takes input again, a release it is owed included. The destination latches it on the session, never on a body,
and a rule reads it through `$pointer:any:<screen>:x|y|on` and
`$pointer:any:<screen>:press:<channel>`, which count a session only while it holds `Control` over
that screen. A press the destination has not yet stepped over is kept for one step's rules, with the
ray it was made along, so a press and release that both arrive between two destination steps still
reach them once, where the press was made. When the forward stops (a disengage, a lost `Control`
hold, a ray off the glass) one release clears what the session pointed and pressed. A tick a world
replays from its tape forwards nothing, its drive's last tick included: its destinations are not
replaying with it. A destination driving its own tape restores the sessions it recorded; when the
drive ends, each one no observer holds ends, so nothing its recorded viewer pressed stays held.

The windowed and offscreen render roots prepare delivery and the graph set, then the package's
frame capture runs the world's existing view composer before scheduling. That capture places each
SDF view using the same eased rect its camera projects, including fractional pixel extents, and places
shader panes from that composition.
Each occupant's allocation is the largest width and height its slots reach over the layout
transition in flight, from its starting rect to its ending one, when one of the two contains the
other, with padded departing cameras and the slot a view ordinal holds on either side of the
midpoint cut included (`WorldViewOutputRegions`).
An endpoint with no rendered slot reserves the whole-display spectator. Interrupted transitions
retain each occupant's largest reservation until the chain settles, so repeated interruptions never
shrink its allocation mid-ease. A settled layout requests each view and pane's own rect, subject to
the scheduler's quantization and shrink hysteresis, so the shipped split layout renders
each seat at half the display. Easing changes placement and the resolved grid inside the
render-scale ceiling without resizing a node; allocations grow as a transition starts and shrink
as it settles. An occupant that grows on one axis and shrinks on the other keeps its starting
extent through the ease, which `place` resamples its eased rect from, and allocates once, at its
settled rect, so every transition allocates at most once. Collapsed arriving slots keep a
finite camera while positive extents retain their fractional-pixel aspect. Frozen convergence
frames publish their retained placements on every prepared frame. Editor comparisons record their
viewports after that placement.

Both rendered hosts hold the completed simulation tick while a tick-scheduled capture is owed.
Repeated window resizes can delay frame production, but cannot advance the capture to a later tick
or leave it blocking the next scheduled capture. A pending capture presents bound state and body
poses at fraction one; its image, region tick and state hash describe the scheduled tick. The
swapchain follows the window's client extent while the world's logical frame extent stays fixed.
When a frame cannot be served, the existing
readiness-dependent hold budgets apply separately to each accepted request, produce a named refusal
and withdraw that request when exhausted; a run settles
anything still owed before disposal (`WorldCaptureHoldLawTests`).

A joined-world projection renders the destination from the destination's own delivered snapshots and
its own measured clock, never through the host's presentation clock—independently scheduled or
remote worlds do not share a presentation coordinate. It lights the destination under the
destination's own sky and lighting, its keys read on the destination's own clocks, and its sky clock
(star twinkle, cloud drift) is the destination's delivered engine tick. Its view renders at the
viewer's quality, giving up only what the viewer's nested-view table (its quality preset's or device
table's `nested`, else `render.nested`) says at the share of the display the view is presented at
(`WorldRenderSettings.NestedViewQuality`), at the viewer's render-scale ceiling or its row's below it,
and with no far bound. The same table names the irradiance-volume levels the destination measures
(`WorldRenderSettings.NestedIndirectLevels`), and the destination's background work draws on the
presentation's one budget by the share of the display's pixels the view covers
(`WorldRenderSettings.NestedDisplayShare`).

A projected destination draws its own screens wherever it is rendered, as the boot world does: a
portal inside it shows its own destination, whose portals show theirs, recursively, to the
presentation's nesting depth. The depth is the boot world's `views.nestingDepth`, 3 when the
document authors none, and it edits live (`world.row.set views nestingDepth <n>`); a value below 0
or past 8 is refused by name. A screen of the boot world, or
of a world a seat is presented in, is one level deep, and each screen seen through it one level
more. Each level renders from its own eye: a window fits to the camera of the view that renders the
world its glass stands in, which is the boot world's viewer, the first seat presented in a routed
world, or the window one level up, mapped through its own door. So two portals facing each other
end at the depth, each level looking through its own glass. A session screen at the depth shows its
session's `fallback` colour, black when the session authors none, through the `color` producer. That
is the one rule for every face past the depth: a flat colour the author chose costs nothing to show
and reads as the end of the recursion.

Every other screen of a world shown through a screen, or of a world a seat is presented in, shows
what it would show in the boot world, from that world's own sources, never the boot world's:

- A producer whose content is a pure function of its settings (a test pattern, a QR code, a colour)
  shows the one shared instance of that content.
- A machine shows its own world's machine. A machine source instance names the world instance whose
  host runs it, so two worlds' cabinets of one name are two images. That world's server prepares and
  steps its machines on its own ticks, whether or not any seat stands in it. A session whose delivery
  withholds the machine declaration opens no reader for it, even when a disclosed screen names it;
  that screen shows nothing and casts no machine light.
- A camera view shows a view of that world through its own camera row, posed by its own mirror (a
  placement anchor, or an active body's interpolated pose; any other anchor reads the world origin).
  Each level films its world's cameras under its own name (`session$24$camera$<camera>`,
  `routed$<digest>$camera$<camera>`) into the residency that level's world renders through, after
  that residency's own views. A camera view reads its world's other camera views at their previous
  frame, so cameras filming each other's screens never wait on each other within a frame.
- Text draws through that world's own font catalog. A world this process loaded from a file reads
  its fonts beside that file. A world another authority delivered has no directory, and its font
  paths are never opened: each font is read by its content pin (`WorldProjectionContent.Resolver`)
  from a font file a world this process runs names under the same pin, or from a content store.
  Every world this process runs has the content it names by pin indexed when its document becomes
  live (`WorldContentIndex`), so a delivered world finds a font whether or not the world that ships
  it has drawn any text. A font this process does not hold is fetched from the delivering authority
  where the delivery is decoded (`WorldContentIndex.Fetch`), through the same door that serves
  prototype bodies: the authority answers only a pin the recipient's current projection names, and
  the recipient stores the bytes only when they hash to the pin and open as a font. What one
  authority makes a process fetch is kept in that authority's own bounded store
  (`WorldProjectionContent.AuthorityStore`), so it cannot evict another authority's content. A
  delivered catalog is held to ceilings before any font is read or rasterized
  (`TextFontCatalogLimits.Delivered`: its fonts, the glyphs its rows ask for, its font bytes and its
  atlas pixels), and a catalog past one reports a text fault naming it. Every catalog shares one
  font cache, keyed by font content.
  An unresolved delivery clears the drawn text and atlas, including a catalog that previously drew,
  and reports its text fault until a valid delivery arrives.
- A probe runs on that world's own probe host, which the presentation builds from the definition
  its screens show (`WorldProbeHosts`): it reads that world's cameras through views the level films
  for it, and writes a ring keyed by its world (`WorldScreenBinder.ProbeKey`). A camera socket never
  opens the local device, and an axis, control or post binding writes nothing, since no local seat
  plays in that world. A probe whose host cannot be built or whose run cannot start stands its
  capture fill in and names why, so it never holds a frame or a capture that shows it.
- A producer of the local device's content (a camera, a desktop capture) shows nothing, so being
  shown through a portal never opens the local user's camera or desktop.

A world delivered from another authority runs its machines there, so its machines show nothing here.
A presentation-tier delivery carries the world's font catalog and each machine's presentation half
(`WorldProjectedMachine`: what it is and what it is cabled to, never its hardware bindings or
content folders). `world.nesting` says why a screen is dark in each case; on a host that draws
nothing it lists the delivered world as unread, with the fonts and machines its document carries and
a text fault when a font is not held. Its
session screens show nothing too: the authority holds a screen's session only for the worlds this
process runs, and no message carries a remote world's screen session to the presenting process. A
remote world's camera views and producers show.
[The hosted world on a client](../plans/remote-content.md) is the design that closes each.

The authority opens the sessions a world's screens and infinity layers show while that world is
fewer observations deep than the nesting depth. The boot world and every world a human stands in
are at depth zero, and a world a live session observes is one deeper than the shallowest observation
showing it. An ended observation
holds no descendant sessions open, and its retained document grants no live view of those descendants. What a world observes
therefore follows the documents and the sessions already open, never what a frame draws. The
presentation renders a level only while something sees it: each view that reads a session tests the
glass it shows on against the camera it last rendered with (`WorldPortalVisibility`), and a glass
behind that camera or outside its frustum schedules nothing beneath it, nor does one too small in
that view's image to show anything (`WorldViewGraphHost.PortalSightOf`); a camera that films the
world roots the sessions it films by the same test against its own camera. `world.nesting` echoes every
level: its depth, its destination, the residency it renders through, what each of its world's
screens shows (a session or camera view, a source instance with the fault that leaves it dark,
`text`, or `none`), and why that world's text does not draw when its fonts do not resolve.

A portal's face can show its destination as a window (`projection: window`): the face's portal facet
maps a counterpart, and the destination renders each frame through an off-axis camera fitted, from
the viewer's eye mapped through the door's isometry, to the face's glass mapped the same way. The
window shows what a traveller at the eye would see through the door and parallaxes as the eye moves;
the glass shows it edge to edge, with no bezel. That glass lies inside the face's own shape, a centimetre short of
each of its faces, so it fills whatever aperture the creation cuts through that shape (the debug world's frame names
its rim and cuts the opening through it), where a display's glass is an inset screen proud of its face. The eye is the
camera the frame renders its viewer with in the same frame,
one per screen, since a screen shows one image: the first joined seat's view, chase or first
person, which is the camera a click through that view is cast from, so the texel the glass shows at
a point and a click at that point look along one line into the destination. With no seat resolving
a view, the eye is the camera the frame's first view renders with: a fixed camera's, or the
no-local-seats spectator's. When the counterpart seats a screen, a window's rays start past its glass,
so a window never shows the destination's face it looks through, which shows a window of its own when the counterpart is
a return portal. A pick through the glass continues through the camera the window rendered into the
destination, through the destination's own screens to the nesting depth, each world tested against
its own screens, and ends on the last world it enters: on the surface the pick's ray meets among that
world's static placements. That pick is presentation; the input a click carries reaches the
destination's rules through the engaged body's own intent, as above.

A seat that crosses into a world the boot presentation cannot map it into (another document that no
adjacency relates to the boot world) is presented in that world. Its view draws the destination's own
scene from the destination's delivered definition and state mirror, framed by the seat's own rig in
the destination's coordinates, under the destination's sky and lighting on the destination's own
sky clock (its delivered engine tick), and at the presentation's own quality. Quality is each view's
(`SdfViewSnapshot.Quality`: ambient occlusion, soft shadows and their reach, the far bound, and the
fast approximations), so views of one frame render at different cost. Seats presented through the
same endpoint share one residency, with a view each. A window attached to that world
(`WorldFramePresenter.AttachWindow`) is one more view of the same frame and residency, after the
seats' views, at its own quality; the scene stays while a seat is presented there or a window is
attached. The presenter latches membership each frame: attachments enter at the next latch, and
disposal reserves the window's slot through the current frame. A session screen whose session
shares its world's whole scene (`WorldSceneShare.SharesAuthority`) joins its destination's scene this
way (`WorldSessionRoute`), so every seat and every such session presenting one endpoint share exactly
one residency, and its GPU node (`sdf:routed$<endpoint>`) reports that row: residencies made and
released, and the bytes its tables hold by memory. A session of the boot world that does joins no
scene: it renders as a view of the World's own residency, filmed after the World's camera views. Sessions
whose proofs carry one scene identity for one world, but less than the whole scene (a spectator of a
card table whose faces it may not read), share a scene of their own, drawn from the first such
session's mirror (`WorldFramePresenter.AttachSharedWindow`), joined on a frame whose latched delivery
both proofs cover. Only a session alone in its scene renders a residency of its own. The rule holds at
every depth: a destination shown at two depths, or by a window and a seat, shares one residency while
each session's proof allows it.
A session's access (none, what it discloses, or everything) is settled once a frame before any view of it
is bound (`WorldViewerAccess`). When it narrows, the screen shows nothing it was shown before: every picture
its view published, and every picture rendered over one, is reset at the next frame's latch with everything
it stored (the withdrawal reset, `ShaderPipelineRenderNode.Generation`), and its own residency, if built from content delivered under the wider
access, goes with every background job it submitted. A view its viewer may not see resolves to no residency
at all. Another session showing the same world keeps its picture.
Each view of a shared residency binds the screens of the level it renders, so one world seen at two
depths shows each level's own images. Every level is an instance of its own, with its own temporal
history and its own resets, so no level's history carries another level's frames. A seat presented
in a world sees that world's own screens, its return portal among them. Split seats in
different worlds each show their own world. Named boot cameras and the spectator fallback keep
showing the boot world. A local seat keeps its roster's color wherever it is presented. A seat's view
follows the destination's residency in place when its tables are ready, its instance capacity matches
the view's scratch, and its compute layouts, mesh layouts, and mesh render pass match. Routed
residencies reserve the boot world's instance capacity and join its cached pipelines, so a destination
that fits can render in the crossing frame. A capacity or layout change rebuilds the view's passes;
the crossing holds the image of the world it left until they install. Growth of the followed residency
also rebuilds the view's scratch.

`world.screenshot <path.png> crossing [player]` waits for a later route of the selected seat
(player 1 by default) on a frame that includes its viewport, then requests that frame's composed
image. If the destination's passes are still rebuilding, the request waits for their first completed
frame; the departed world's held image cannot serve it. An ordinary capture can run while it waits
for the route to move; if one is still pending at the crossing, the crossing capture reports a refusal.
A refused frame, a seat no longer visible, or another route change refuses the request. A completed
frame that did not serve it also refuses it before the next attempt, as does presentation ending.

Every body that can travel crosses a portal face and a seam alike: a local seat, an admitted peer's
traveller, or a body the world's own census authors. A party door entered by a traveller that is not
a local seat carries that traveller alone.

User/group-scoped destinations make images viewer-dependent. One image per screen index cannot show
different destinations to split-screen viewers; per-viewport bindings or distinct render passes are
required.

## Transfer, determinism, and replay

Entry is one transaction over an already-resolved session:

```text
resolve
-> authenticate and prepare the complete cohort
-> reserve destination capacity
-> commit an idempotent handoff
-> acknowledge arrival
-> release source embodiment
```

The reservation carries transfer id, source/destination epochs, cohort, a deadline in the target
authority's monotonic elapsed engine ticks, and retry state. Expiry happens at a target tick boundary
and enters its ordered domain; it never reads wall clock or compares raw tick ordinals from worlds
with different rates. Abort restores each body's original pose/state, not merely source spawn. The
source releases authority only after destination acknowledgement.

The handoff token is the source-scoped transfer key: the source's authority identity and the transfer
id it minted. Three fences hold it. The traveler's ownership epoch admits one commit per epoch, so a
reservation for an epoch the destination has already consumed is refused as stale. The
destination's lease deadline refuses a commit after it expires. The destination's crossing log
refuses an append from an activation its store has fenced off, so a superseded destination cannot
commit. An exact replay of a committed token is answered as committed, including by a destination
rebuilt from its checkpoint and log; the same token carrying a different commit is refused.

**A transfer key names one handoff for all time.** The federation lane resends every
transfer-keyed request (`MayResend`), so a reservation or commit the destination answered once can
arrive again after the source acted on the answer. Four rules make that harmless for every traveler,
whether a seat, a remote human or an autonomous body:

- The source allocates a key durably before it reserves under it, and never uses it again. A
  restart mints past every id its log allocated, and an operator cannot supply an id.
- The destination leases a key at most once, durably: its lease record is written before the
  reservation is accepted. Recovering a logged lease leaves its key dead, unless an arrival later in
  the log lands it.
- `Missing` is final. Before a destination first answers `Missing` for a key, to a status query or a
  commit, it makes the key's death durable, writing a tombstone unless its log already shows it. From
  then on no reservation leases the key and no commit lands under it, and a tombstone redone past a
  checkpoint kills the live lease that checkpoint holds. A death that cannot be made durable answers
  `Uncertain`, which the source treats as a lost answer. An abort, an expired lease and a refused
  commit kill the key the same way.
- The destination keeps a key's outcome until its source can no longer ask. Acknowledging a commit,
  or the traveler moving on, retires only the commit's retry payload; the key still answers
  `Committed`. A committed key answers `Committed` to every later commit: one carrying a different
  payload lands nothing and names the difference, so a key never answers `Missing` after
  `Committed`.

The key ledger stays bounded because each reservation carries the source's settled floor
(`SourceFloor`): the lowest id it may still reserve, commit or ask under, which is the lowest of the
transfer being reserved, its queued transfers and its in-doubt ones. The destination keeps no row
below a source's highest floor and answers such a key `Missing`; a commit under a lease left below
the floor is refused. Every key holding anything at the destination (a live lease, a retained
commit, an uncertain arrival or a settled key above its floor) holds one row, and each source's
floor is a row too. A key takes its row through one admission check, made before anything changes:
before its lease record is written, or before its tombstone is. A record the log does not take
changes nothing. The rows are bounded as a whole (`WorldTransferLimits.TransferKeys`) and per
source (`TransferKeysPerSource`), so a source that asks after keys it never reserved, or never lets
its floor rise, fills only its own share. A full ledger or share evicts nothing: it refuses
reservations, and answers `Uncertain` for a key it cannot tombstone, until a rising floor frees it.

A closed rewind group keeps one more rule, for the players it admits as guests
([decision](../decisions/worlds-and-federation.md#a-closed-rewind-group-admits-players-as-guests)).
A world of the group keeps rows for a guest's session only while the session holds a live
reservation or a landed traveler there, and drops them all when the last one goes
(`WorldTransferEscrow.ReclaimGuest`). For a session it holds nothing of, a status query or a commit
answers `Ended` (`WorldTransferStatus.Ended`) and writes nothing, and a reservation is a first entry.
`Ended` is terminal for everything the session had there: the source takes its travelers back,
including one whose commit it had heard confirmed, because `Ended` is the destination's own word that
no traveler of the session remains. This does not weaken the four rules above for the session's
live keys, and no world outside a closed group ever answers `Ended`.

A guest's rows are bounded apart from the group's own. One session holds at most
`WorldTransferLimits.GuestTransferKeysPerSession` rows in a world and all guests together at most
`GuestTransferKeys`, and the bounds above count no guest's row, so players never refuse a world of
the group a reservation. A guest's question about a key that holds no row answers `Missing` without
a row or a tombstone: that promise is one a world makes to a source it rewinds with. A traveler that
walked on to another world of the group keeps its session live at the world it left until its body is
retired where it stands; the retiring world tells the host, and each world that forwarded to it drops
its route and credential (`IWorldTransferForwarder.RetireTraveler`). The same holds for any forwarded
traveler, in or out of a closed group: a forwarding route stands only while its next hop holds a
credential for the traveler. Across a socket the forwarding world tells its next hop of the source's
absence and of a retirement (`WorldFederationRequest.Presence`, `WorldFederationRequest.Retire`), and a
next hop that retired the traveler says so the next time it is asked
(`WorldFederationRefusal.TravelerUnknown`), which ends the asking world's route. A route also ends when its
traveler lands at the route's own world again (`IWorldTransferForwarder.TravelerLanded`): the traveler is
served where it stands, and the route it next leaves by replaces the one it left by before.

Every crossing step a peer can see is written ahead to the authority's crossing log
(`IWorldCrossingLog`) before the step happens:

| Authority | Record | Written before |
|---|---|---|
| Source | allocation: every transfer id below the next | the first reservation under an id |
| Destination | lease: the key and the source's settled floor | the reservation is accepted |
| Source | departure: the complete in-doubt recovery record | the commit is sent |
| Destination | arrival: the reservation, its body indices and the commit | the commit is answered |
| Destination | tombstone: the key | the first `Missing` answer its log does not already show |
| Source | settlement: arrived, with its forwarding routes | the arrival is acknowledged |
| Source | settlement: stayed | the cohort is restored home |

The log answers each append as durable, refused, or uncertain (`WorldCrossingDurability`). Uncertain
means the store's answer was lost, so the record may or may not have landed. After an uncertain
record the authority records no further crossing step until it recovers, because the next record
would take the same sequence.

The authority never waits for that answer on its tick thread. A log that answers at once (an
in-memory log) is acted on in the same step. A log across a network, such as a silo's blob store,
answers later: the record is in flight, and the step that wrote it waits in a pending state while
every world keeps stepping. The authority learns the answer at its next tick boundary
(`WorldServer.SettleCrossingIfAnswered`) and finishes the step there, in one hold of its gate. Two
invariants hold, both kept by the one door every record passes (`WorldServer.RecordCrossingHeld`):

- **The sequence stays dense.** An authority has at most one record in flight. Any other step that
  would write a record waits until it settles, and a refused record's sequence is taken by the next.
  No checkpoint is captured while a record is in flight, since the image would hold the step's early
  effects under a sequence that does not cover the record.
- **A step acts only once its record is durable.** A source holds a detached cohort in doubt until its
  departure is durable, and only then sends the commit. A destination holds a lease's slots without
  accepting until the lease is durable. It lands a cohort only to build the arrival record, undoes that
  landing (generations included) before the record goes out, and lands the record as written once it
  is durable. A reservation or commit waiting on a record is decided again when the record settles
  (`WorldServer.DecideCrossingAsync`), matched to its record by the step it opened rather than by the
  value of the record it would build again.

A source acts only on a durable record. If its departure is not durable, it aborts and keeps the
cohort. If its settlement is not durable, the settlement stays pending until it lands. Recovery
redoes whichever of these records did land.

A destination that cannot make its arrival durable lands nothing. If the record was refused, it
answers the commit as a refusal once the key's tombstone is durable. If the record is uncertain, it
cannot refuse, because the arrival may already be durable. It answers `Uncertain` (`WorldTransferStatus.Uncertain`) to the commit, to a
retried commit and to the status query, and it refuses a reservation for any of the travelers.

The source treats an uncertain answer like a lost one. It keeps the transfer in doubt and neither
completes it nor restores the cohort. Only the destination's recovery decides. A recovered
destination answers from its log: an arrival found there lands again and the transfer is committed;
otherwise the transfer is missing and the source restores the cohort. A stopped row answers for no
transfer. An in-doubt transfer addressed to it waits for the next row that claims the same authority.

Each authority numbers its records in one dense sequence that every checkpoint captures. A restarted
authority restores its latest checkpoint and redoes, in order, every record past it:

- an arrival lands again through the escrow;
- a departure detaches its cohort again and puts the transfer back in doubt;
- a settlement publishes the forwarding routes or restores the cohort;
- an allocation raises the next transfer id past every id it covers;
- a lease raises its source's floor and leaves its key dead, until an arrival later in the log
  lands it;
- a tombstone kills its key, and any live lease the checkpoint holds for it.

Each record sets the fate of the key it names, and a floor drops every settled key below it, so
the ledger a recovery leaves depends only on the records it redid, never on how they were split
into calls (a silo redoes its journal one record at a time).

The ordinary drain then reconciles the transfer with its peer. Recovery refuses an arrival it cannot
land again and leaves its sequence unapplied. Whichever step a crash or a lost answer interrupts, the
traveler ends on exactly one authority.

A hosted silo row writes its records into its fenced authority journal beside its mutations, and
recovers both kinds in publication order. An activation whose journal does not decode or redo is
refused. A checkpoint pins its journal coverage at capture and queues its upload under the same
authority gate, so arrivals after the capture remain in the journal suffix. Uploads run off the tick
thread. `WorldSiloHost.WaitForCheckpointUploadsAsync` waits for each active row's latest queued upload,
including cadence captures, without taking another snapshot; retirement uses this barrier before its
final capture. A failed mutation journal append blocks the activation's later publications, so
no crossing depends on a document edit its successor cannot recover. A root compare-and-swap the
store cannot reconcile is uncertain, and it blocks the activation the same way. A blocked row cannot
write the final checkpoint a deactivation needs. A new activation replaces it only after its silo
restarts, and until then a source beside it keeps its doubt; routing that doubt through the
authority directory instead is [open work](../plans/open-items.md#transfers-federation-and-server). A desktop process installs no log, so
its crossings live only as long as the process.

Resolution and transfer are ordered authority events, not untaped host side effects. A resolution
issues a candidate generation from a counter in the target resolver's ordered domain, and the
counter moves only when the candidate's instance comes to run, so a start that fails, an activation
that adopts a running instance and a passive read leave it where it was. Each host row's checkpoint
carries the resolver's generations for that instance and the counter, so a restored host mints what
the uninterrupted one would: generation ids are a pure function of event order. Wall time, UUIDs and discovery order never decide identity. A
remote-issued id enters the source as a verified foreign value at a named tape boundary.

A departure is taped by its source where the source detached the body, and a rollback where it put
the body back, each inside the authority operation that decided it. Whatever reaches the source in
between, a traveler handed straight back into the seat it left included, is taped after the
departure, and a crossing that stays in doubt for ticks leaves the seat empty on the replay for the
same ticks. The settlement that follows is narration and the key a set of tapes pairs by.

An arrival is taped by its destination, one entry for each commit that landed at least one
traveler. The entry carries the reservation, the body indices and the commit, encoded with the same
leaf the destination's crossing log writes, and the commit's outcome: the generation each traveler
landed at, and whether the commit rolled its landings back. A commit rolls back when a member is
refused, or when its arrival record cannot be made durable; the rollback is taped because a landing
advances its index's generation even when it is undone. One landing does not advance it: a peer that
lands on the index it left this world from, while no one was admitted there since, lands at the
generation it left with, so it is the same peer principal and its admission mints the rows it held
(`WorldGrants.AdmitTransferredPeer`). The reservation gives a returning traveler that index and gives
it to another arrival only when no other is free. Each traveler lands with the identity
projection its commit carried, which holds its facts and records, and nothing of its owned
document. A traveler's admission is part of its landing: a local seat joins its session, and a
transferred peer or entity is admitted inline, even inside an ordered submission's completion, so
no queued admission outlives a rollback; neither is taped beside the arrival.

The re-drive lands the arrival again through the shadow's own escrow, at the commit's position among
the tick's authority entries, under the lease the arrival bound: it restores that lease rather than
deciding the reservation again, because the commit stood under the reservation's own decision. Each
traveler must land at its recorded body index and generation, and a recorded rollback stops at the
same traveler and undoes the landings ahead of it through the same undo a live commit uses. A tape
whose arrival no commit could have decided (a malformed cohort, an outcome that does not fit it, or a
handoff token arriving again after its commit stood) is refused when it is read, and an arrival the
shadow cannot reproduce is refused by name. A server step and its tape close hold the same authority
gate, so an arrival after a step belongs to the following tick.

The destination's tape also records the federated device images that forwarded and federated
travelers drive the authority with, because that input reaches the authority through no loopback.
`replay.record` tapes every row of the process beside the boot row in one file. Verification replays
the tape and every companion a crossing involves, and pairs every crossing's departure with the
arrival whose commit stood, by handoff token. A crossing whose other half is on a remote authority,
or on a row nothing taped, is reported as not verified, and `replay.verify` fails.

Each authority tape records the world's simulation rate in its header and notes each pause and
resume of the boot instance's own rate lever. Replay steps at the header's rate for exactly the
ticks the tape holds, which already reproduces a paused span's missing steps, and refuses a
definition/rate disagreement by name before stepping. A missing or mismatched rate must never fall
through into a plausible-looking ordinary determinism `MISMATCH`. Rate and rate changes are part of
the simulation input contract, not an out-of-band launcher setting.

## Federated transfer

**Remote is the interface; colocation is an optimization underneath it, never a second path.** A
transfer is implemented remote-first and short-circuits its transport when both instances happen to
share a process. Building the local path first is what binds transfer authority to a host, which is
the defect to avoid rather than the shape to extend.

**Reserve then commit, with exactly-once effect settlement.** The reservation is a **lease the
destination is bound by**, not a hint the source may withdraw: "on failure the body stays at the source" holds only before
commit, since a destination that commits with a lost acknowledgement would otherwise duplicate the
body. The destination may not commit after the lease deadline and the source may not resurrect before
it, so the deadline partitions every history into exactly-one-authority outcomes. The deadline is
denominated in the source's own ticks and converted across rates by the exact 50400 bridge.

**A reservation changes nothing the source's hash folds.** The source's tape records departures and
restores, not reservations, and the authoritative hash folds every body's mobility credential each
tick. So the reservation only reads the traveler's credential, the one its authority, slot and
generation derive when none is stored, and the departure's detach mints it, which a re-drive runs
too. A refused and retried reservation, an abort before the detach, an in-doubt restore and a reused
body slot replay tick for tick.

**Policy is authorable; the guarantee is not.** Hold duration, queue-or-refuse, party all-or-nothing
and per-border capacity are document fields. Atomicity is not: a field that could break "the body
exists in exactly one authority at every instant" is a defect with a schema entry.

**A reservation attests more than the destination's face existing**—reciprocal topology, envelope
and frame compatibility, and the crossing record—so a lying destination cannot admit a traveller at
the wrong size. It rides the trust tiers rather than adding a second trust list.

**A vanished source needs no reaper at the destination.** The body is the source's until commit, so
transfer durability is the source's crossing log, and a reservation held for a source that dies
before its departure is durable expires at its deadline with capacity released. What dies with a
host is in-world body state only: identity and its facts—items, currency, achievements—live on the
owned identity document, which adopts a traveler's carried facts when its seat comes home, so a player
loses position rather than possessions. In the settled design, scarce items and currency are records
their issuer keeps at a settlement door the player does not host, and the identity holds references and
receipts, so a vanished destination cannot take them either
([scarce value](../decisions/worlds-and-federation.md#scarce-value-settles-at-one-door-per-domain)).

For population-backed admission, the connection receives a body index, so its
principal and body arrive together. During transfer, the source authority holds
the lease, and the traveler's identity is carried as attested reservation data.
A spectator can use an `Observe` grant without `Drive` over an admitted body.
This policy assumes that spectators and queued travelers may consume population
capacity. Slot-free observation instead needs the session-scoped authority
described under joining and admission above; the population-backed policy cannot
represent it without that additional admission support.
**Projection is the crossing record plus the tape's per-tick records**, and the two record kinds stay
distinct: a definition revision is delivered once, and per-tick records name the revision they were
produced against. Folding them ships the neighbour's geometry every tick.

## Scale and authority

**A "server" is a role, not a type.** Any world with the capacity, the acceptance of others, and
claims others honour is one; the trust tiers are social rather than structural. Players hosting their
own authoritative worlds is a goal, so nothing here stops a group agreeing to author a home world for
two hundred and fifty six bodies and holding a war in it.

Authored capacity must fit the host's available processing time. If the world
falls behind, its entire simulation step falls behind, so all participants share
the same delay; input holds preserve their intent across those steps. A cluster's
authority is selected at formation and is not reconsidered when participants
arrive. A participant who does not accept that authority cannot join.
**What sharding does not buy.** At a genuine melee—everyone within interaction range of everyone —
co-location puts the whole cluster under one authority, so four zones around a junction distribute
nothing at exactly the place with the most contention. That follows from concentrating a connected
interaction graph under one authority, which is this model's rule rather than a law: distributed
lockstep, ordered cross-owner effects and transactional interaction resolution all keep one authority
per body without simulating twice. They are slower and more complex, which is why they were not
chosen—not impossible. Clusters also grow by *transitive closure* of the interaction graph, so a
chain of engagements can sweep in players beyond the visible fight. Both are why bounding the
cluster, reserving headroom and co-hosting neighbours are work rather than polish—and why the
authoring guidance is not "put a world wherever people fight", which is reactive topology, but "do
not run an authority boundary through a place designed to be contested". A contested place runs on an
authority neither combatant controls, a silo or a referee world a settlement domain vouches, and nothing
settled rides on a fight between two player hosts that no such authority runs
([contested places](../decisions/worlds-and-federation.md#contested-places-and-fights-between-player-hosts)).

## Signed attestation

*Issuer-signed slots* and *an authored trust list* both rest on one mechanism: a signed attestation
whose design rationale, normative wire specification, and reference implementation all live with the
project that implements them—[src/Puck.Attestation](../../src/Puck.Attestation/README.md). The world model owns the boundary: the engine carries proof and enforces capabilities, while whether a claim *counts*
stays the receiving world's policy (invariant 5); minting is randomised and happens outside the tick,
while offline verification runs outside the simulation tick at the admission
boundary with the verdict tick-stamped and taped as state like any other (invariant 2).

## Compositions supported by the model

These are compositions of existing mechanisms; they do not require new engine
concepts.

- **A library, a shelf, a rental desk, a trading post.** Durable slots, targeted effects, regions and
  write-back. The engine stays ignorant of what an item is. A trading post for scarce goods settles
  each sale at its domain's settlement door, which this model does not have yet
  ([the decision](../decisions/worlds-and-federation.md#scarce-value-settles-at-one-door-per-domain)).
- **Cross-game avatars.** A creation is hash-pinned content and an identity is a world; wearing your
  own appearance elsewhere is a per-slot read grant, and a body can collide as the shape it is
  wearing, so it is physical rather than cosmetic. The visited world clamps what it accepts, so
  "bring your own" and "everyone wears our art" are the same switch at different settings.
- **Cross-designer conventions.** Slot, part and register names are chosen by games, so a cooperating
  group interoperates with no engine involvement. Declared envelopes let a visited world *normalize* a
  foreign value rather than merely clamp it—the difference between conventions that survive contact
  and conventions that corrupt state quietly.
- **A fidelity ladder for hub screens.** A distant cabinet shows a loop, approaching escalates it to a
  live session. Regions and their enter/exit events already express it.
- **Possession.** A mind-control skill, a remote vehicle, a camera drone: a targeted effect plus
  routing. The engine never learns what possession is.
- **Loadout presets.** A named set of slot values and something that applies them—authored data plus
  a batch of writes.
- **Audio for a multi-viewer.** Authored mixing. A diegetic room gives a spatial mix for free; a
  screen-space quad has no natural answer and should not be given an invented one.

## Decisions and exclusions

The following approaches are excluded from the current design. A principled exclusion
follows from an invariant; a contingent exclusion names the condition that would
reopen it.

### Authority and presence

| Rejected | Why |
|---|---|
| **Overlapping simulation at borders** | reintroduces the authority ambiguity every other rule exists to prevent |
| **An engine trust ladder** ("never migrate authority downward") | trust is bilateral and known; replaced by an acceptance capability |
| **Any other rule for choosing a cluster's authority** | defender-authoritative was offered for a variant not chosen, and where a defender already visits a server world the two coincide anyway; majority-anchor re-evaluates as people join and cascades re-migration. Acceptance plus a deterministic tie-break already decides this, and a third mechanism for it would contradict one of them |
| **Co-locating on the first effect** | puts the migration on the first swing, the most latency-sensitive moment in the game; preemptive binding moves it to walking |

### Document model

| Rejected | Why |
|---|---|
| **Engine-defined item semantics** | it never needs to; carrying, trading and lending are compositions (see above). This once read as a refusal of *carryable* things, which was a missing primitive recorded as a decision—the magazine is the direct way to say a fixture has several configurations, never a limit on what authors can build |
| **A separate per-player container document** | a second document family for durable state; profile-as-world subsumes it |
| **An account tier above worlds** | the set of worlds you own already is the account; arrangement is authoring |
| **Classifying addons cooperative / adversarial** | unenforceable self-declaration, and the grant table already decides what an addon may do |
| **Unifying magazines with draws via typed element sets** | *Superseded.* The contingency ("reopens if a second typed set appears") landed: the generator row—weighted alternatives, each naming the context it moves into—is that second typed set. Draws were incorporated into it: a flat weighted draw is a degenerate one-context generator sampling a real `Pcg32XshRr` stream whose position lives in the document. Magazines remain separate: a magazine advances through `screen.select`—a player/gesture-driven screen operation carrying real side effects (auto-insert boot, the save-time fold-back into `Selected`)—while a draw site advances its own cursor under a seeked PRNG. The shared shape is real; folding them would put screen-op state under a sampler that knows nothing about booting a cart |

### Destinations, sessions, and portals

| Rejected | Why |
|---|---|
| **Portal as a rendering subsystem** | display, transfer and destination are independently useful relationships |
| **Destination encoded as a grant** | grants decide authority; they do not carry routing, durability, scope or generation selection |
| **A destination row repeating `WorldReference.Document`** | two mechanisms would decide identity and eventually disagree |
| **Resolving separately for display and transfer** | an ephemeral preview and crossing could select different generations |
| **One shared disposable observation/entry lease** | display teardown could cancel transfer, while entry lifetime could leak rendering resources |
| **Source-host fresh counters as federated identity** | they collide after restart and cannot coordinate remote or multi-source resolution |
| **Persisted meaning retained in memory** | durable identity must survive unload, hydration and host migration |
| **Global meaning public** | scope selects shared identity; target admission still decides authority |
| **Local seat/group ids as federated identity** | they are authority-local and unauthenticated |
| **`Enter` as a sixth capability** | the five-verb vocabulary is settled; pre-allocation needs enforceable subject/admission semantics under it |
| **Socket connection meaning join** | compatibility, authenticated session authority and projection permission are different facts |
| **Host interpolation for destination views** | independently scheduled or remote worlds do not share a presentation coordinate |

### Rendering, content, and transport

| Rejected | Why |
|---|---|
| **Merging cameras with screens** | they are producer and consumer, not one thing; the real duplication is that a screen is a placement |
| **A foreign engine as a render backend** | Hosting a complete engine inside a render backend duplicates the frame loop and requires converting every world into its scene graph. Integration with another engine instead uses the client protocol beneath that host |
| **Video as the default screen source** | *Contingent.* Submissions are smaller, allow a free camera, and render natively. Video remains correct wherever hidden information forbids handing over the tape |
| **Embedding ROMs in the world file** | creations are embedded because they are small and authored in-engine; a cartridge is large and externally produced, so an address plus a hash gives verifiability and travel without the weight |

### Trust and attestation

Attestation's rejected shapes live in its reference:
[Offline attestation, "Ruled out"](../reference/attestation.md#ruled-out). The
trust decisions between worlds (the settlement door, vouched roles, revocation
below expiry, reactive spatial splitting rejected) live in
[the decision register](../decisions/worlds-and-federation.md).
