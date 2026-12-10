---
name: puck-world
description: "Maps Puck.World documents, grants, tick mutations, seats, views, addons, and hosted machines. Use for world definitions, console commands, live Operator sessions, and world verification."
---

# Puck.World

Read the world model before changing how worlds see, reach or act on one another. [World architecture](../../../docs/architecture/worlds.md#the-idea-in-plain-terms)

| Task | Start here |
|---|---|
| Add an authored field or section | `WorldDefinition`, `WorldDefinitionValidator` and `WorldDefinitionSerialization` in `Puck.World.Schema`. Follow the DSL lowering in `WorldCompileSession` and the section vocabulary in `Puck.World.Transpiler`. |
| Change simulation, admission, transfer or replay | `WorldServer`, `WorldTick`, `WorldGrants` and `WorldReplayTape` in `Puck.World.Server`. The command envelope, link and mirrors are in `Puck.World.Protocol`. [Authority and tick contracts](references/authority.md) |
| Change camera feel, possession, or framed controls | `SeatController`, `WorldCameraRigCompiler`, `WorldSeatBindings` and `WorldViewInstances` in Client. Find the authored defaults in `worlds/standard/contexts/`. |
| Change HUD, screens or audio | Presentation consumes Client frames and the published `WorldPresentationFeed`. Start at `WorldHudBindingResolver`, `WorldScreenBinder` or the audio director. Machine state belongs to `WorldMachineHost` in Machines. |
| Read or act on another world's value (a followed row) | `WorldStateFollow` in Schema, its validator in `WorldDefinitionValidator.Follows.cs`, and its one writer, the boundary adoption in `WorldAdjacencyFields.Follows.cs`. An adoption carries the leader's whole line (advance, envelope, base and epoch, `StateAdvance.TryCarry`), so the follower reads the leader's value every tick; `world.counters world.federation` counts reads and adoptions. Where a row stands against its leader (the leader's instance and generation, the delayed lines in flight) is checkpointed in the follower's host row slice (`CaptureFollows`, `PrepareFollows`). [The decision](../../../docs/decisions/worlds-and-federation.md#reading-and-acting-across-worlds) |
| Change a console verb | Find its module in `Puck.World.Console` or its presentation handler in the host. Read the live grammar with `help <prefix>`. [Console commands](../../../docs/reference/commands.md) |
| Change guest code or host providers | `Puck.World.Addons` mounts guests. `PuckExtensionSet` in the host loads installed extensions. `Puck.World.Silo` owns hosted activation. Keep provider code behind its extension interface. |

## Contracts that bite

- Compile through `WorldCompileSession`. A live document edit goes through the validated mutation path. `WorldSourceWatch` submits saved edits across the reload boundary, `WorldReloadDelta.Between` computes the keyed change against a pinned base revision, `WorldDefinitionMembers.MergeReload` and `WorldDefinitionMembers.Replace` share unchanged rows, and `WorldPersistence.ToggledEdit` and `WorldDocument.TryInstallEdit` (classified by `WorldDocument.ReloadInstallKindOf`) apply narrow value and presentation reloads and undos without full installs. `WorldPersistence.FoldJournal` folds the journal's oldest entries, and the World's own entries ahead of the first authored edit, into the base once per completed tick, so they cost an undo neither compose nor journal depth. Hold the installed definition and editor pins on refusal. Use `GeneratedName` for compiler-generated names.
- What a body draws is resolved from its look, delivered cases, placement, occupant and activity, which the client's appearance journal names body by body (`IWorldStampSource.AppearanceChanges`; a body that left is named through `WorldPoseTable.Left`). The scene reconciles only the bodies it names; a new snapshot field the stamp census reads goes into that journal in `WorldClient.DeliverSnapshot`, or a body changing it keeps its old form.
- Presentation reads the mirror and published frame inputs. Keep an authority read or query with the world that owns it. Treat view overrides as presentation changes and keep their output out of simulation.
- Body camera feel belongs to the seat and its authored context. Chase-eye clearance and the view's screen framing are separate from the body's contact shape. Follow the rig compiler for camera operators and the control application for input ownership.
- A standing read of another world (a followed row's leader, a sky view, a seam's neighbour) starts nothing unless its destinations row says `starts`; a door, a screen and a traveller's arrival start what they reach. A passive read goes only through `TryLookUpStandingRead` in `WorldInstanceHost.TransferResolution.cs`, which looks up a running instance or remote authority and never mints a generation, adopts or asks admission; a read whose row says `starts` takes the activation path doors use (`TryResolveSession`), with no start path of its own. A followed row's leader is the destination its own row names, never the world a visitor came from. [The decision](../../../docs/decisions/worlds-and-federation.md#who-a-follower-follows-and-what-a-read-starts)
- A console verb that addresses another running world takes a trailing `instance:<name>`, resolved only by `TryResolveInstanceToken` or `TryResolveInstance(context, args, …)` in `IWorldConsoleAuthority.cs`; its grammar reads `args.Head(count)`. Never parse the token in a module. A verb that answers for one world only says why in its help. `world.history` keeps one history per row (`WorldInstance.History`, `WorldHistory.TryOpen`), and `world.screens` reads the frame door's last verdict on each session screen.
- A host or player build ships the packages its entry's composition reads, each under `worlds/<package>/` in its authored layout (`WorldShipment.Of`, laid out by `WorldShipment.Lay`), so `../gallery/...` paths resolve on the host as in the tree. A hosted silo's document directory is the primary package's, from `WorldHostLayout.DocumentDirectory`; never spell `worlds` or `worlds/official` at a call site.
- A running authority's `admission` changes through its mutations (`world.admission add|remove|pin`), never a side table. The section is operator-only (`WorldSectionFacts.IsOperatorOnly`): `WorldGrants.TryAdmitMutation` refuses the write and the grant door refuses a non-operator's `Mutate` row over it, as over grants and the program sections. Any install that changes the policy re-authorizes connected peers and sessions in its own authority transition (`PeerAdmissionRemovals` and `SessionAdmissionChanges` at prepare, sharing `AdmissionRowsTaken`; `PreparedAuthorityTransition.Reauthorize` after the install, which the full door `CommitInstall` and the narrow door `TryInstallEdit` both call), so a new door that installs a document transition calls `Reauthorize` and gets that for free. A session keeps its admitting row's identity (`WorldAdmissionDoor.AdmittingArrivalRow` re-finds it): it ends only when that row is gone or changes tier, and loses only the grants a narrowed row no longer mints.
- A principal's rows live exactly as long as the principal (a peer generation, a transferred body, a session), enforced at both applies in `WorldTick.ApplyServerEvent`: an end (`PeerDisconnected`, `SessionEnded`) carries no rows and revokes what the principal holds as it applies, and a live admission mints only for a principal that still stands as it applies (`WorldPopulation.Stands` for a body's generation, a held reservation in `m_pendingSessions` re-decided against its admitting row by `DecidePendingSession`, a standing session and body generation for `ApplySessionEmbodied`). An end that acts at once (a transfer rollback, a departure, a retirement, a reset or restore dropping a pending session) therefore needs no ordering against an admission still queued; a skipped admission is not taped. A replayed admission (`WorldServer.ApplyServerEvent`) is one that applied and applies as recorded.
- Only a door's verdict mints rows. A remote peer holds what its admission verdict mints (`TryAdmitVerifiedParticipant`, a resume through `ResumeTemplates`); a locally simulated inhabitant (a placement's, the census's, an autonomous traveller) holds no row, since `WorldGrants.ApplyLifecycleEvents` mints nothing without one. Its body acts through the world's own programs and rules (`Principal.World`), and an operator who engages or possesses it is checked as the actor. No grant reader acts for an inhabitant's own principal: the pointer and contact sweeps and the engage probes walk only human-occupied bodies and sessions, and screen, machine and composition ops check the envelope's actor. A capability an inhabitant needs goes on its authored `inhabit` facet with a neutral default of none, never an engine seed.
- A HUD structural edit can change overlay reservations. Use the existing reconciliation path and let changing values flow through bindings. A guest mount prepares the replacement before it commits and releases the prior instance.

## Running it

A World driven by a whole stdin script (`--devices none --headless`, both streams captured) follows [the stdin recipe](references/running.md#drive-a-whole-script-through-stdin). Use `puck compile --validate <source.puck>` for an offline document check. Request a lead run in the lab that owns the feature, with the exact commands and expected output. [Authoring and testing](../../../docs/authoring/testing-a-world.md)

Use `body.where`, `world.view.camera`, `world.view.pick` and `world.state` to identify what a scene shows. For state writes, inspect the completion and read the affected row. `world.why` distinguishes authority and admission refusals. [Run and attach](references/running.md)

## The live World is shared

List attachments with `puck_worlds` and name the attachment or process in each call. Use shared Worlds for inspection. Follow the grant in the brief for any mutation, and use an isolated worktree World to prove a source change. Read back the original value before an authorized temporary change and restore it afterward. After an unknown result, read the state before retrying.

## Other pages that own the detail

- [Operator tool reference](../../../src/Puck.Mcp/README.md), [`Puck.World.Server`](../../../src/Puck.World.Server/README.md) and [`Puck.World`](../../../src/Puck.World/README.md) READMEs.
- [CLI reference](../../../docs/reference/cli.md): `puck test`, `sweep`, `benchmark` and `motion`.
- [Hosting](../../../docs/reference/hosting.md), [scripting](../../../docs/reference/scripting.md) and [extensions](../../../docs/reference/extensions.md).

## Route adjacent work

| Skill | For |
|---|---|
| [puck-dsl](../puck-dsl/SKILL.md) | DSL grammar, modules and diagnostics. |
| [input](../input/SKILL.md) | Channels, bindings, seat modes and devices. |
| [state](../state/SKILL.md) | Rules, arenas, search and journals. |
| [physics](../physics/SKILL.md) | Body motion, contact and world-boundary queries. |
| [sdf-authoring](../sdf-authoring/SKILL.md) | Creation geometry, materials and rigs. |
| [rendering](../rendering/SKILL.md) | Render passes, residency and frame evidence. |
| [media](../media/SKILL.md) | Audio and video capture. |
| [gaming-bricks](../gaming-bricks/SKILL.md) | Emulated machines and clocks. |
| [verification](../verification/SKILL.md) | Build provenance, leases and settled readings. |
