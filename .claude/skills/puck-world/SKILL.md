---
name: puck-world
description: >-
  Use when modifying Puck.World's document schema, authoritative simulation,
  grants/admission/disclosure, cross-world federation and followed rows, replay,
  client/presentation split, seats, cameras, HUD, screens, audio, probes, console
  commands, retained interface UI (Puck.World.Interface), WASM/recorded addons
  (Puck.World.Addons), hosted machines (Puck.World.Machines), Orleans silo
  (Puck.World.Silo), browser-WASM engine (Puck.World.Browser), or autonomous
  agent extensions (Puck.World.AgentBridge, Puck.World.AgentHarness). Do not use
  for starting, scripting, testing, or capturing live Worlds (use
  world-operator), .puck compiler syntax (use puck-dsl), or 3D SDF shape
  authoring (use sdf-authoring).
---

# Puck.World

| Task | Start here |
|---|---|
| Document schema, validation, registries | `WorldDefinition`, `WorldDefinitionValidator`, `WorldAffordances` (`Puck.World.Schema`, `Puck.World.Vocabulary`), `puck schema`, `puck registry`. |
| Tick step, authority, grants, disclosure, federation, replay | `WorldServer`, `WorldTick`, `WorldGrants`, `WorldReplayTape`, `WorldStateFollow`, and [Authority and federation](references/authority.md). |
| Seats, cameras, scene emitters, stamp pool | `SeatController`, `WorldClient`, `WorldCameraRigCompiler`, `WorldViewInstances`, `WorldSceneEmitter`, `WorldBodyStampCensus` (`Puck.World.Client`, defaults in `worlds/standard/contexts/`). |
| Frame presentation, HUD, screens, audio, probes | `WorldPresentationCollect`, `WorldPresentationFeed`, `WorldHudBindingResolver`, `WorldScreenBinder`, `WorldAudioDirector`, `WorldProbes` (`Puck.World.Presentation`, `Puck.World`). |
| Console command modules | `Puck.World.Console` (server verbs), `Puck.World` (client/presentation verbs), `IWorldConsoleAuthority`, `puck verbs`. |
| UI, addons, machines, silo, browser, agents, cloud | `Puck.World.Interface`, `Addons`, `Machines`, `Silo`, `Browser`, `AgentBridge`, `AgentHarness`, `Azure`, and [Hosts and extensions](references/hosts-and-extensions.md). |

## Architecture contracts that bite

- **Enforced dependency firewalls (`build/Architecture.props`, `puck architecture --check`):** `Puck.World.Schema`, `Protocol`, `Server`, `Addons`, and `Console` must never reference Presentation, GPU backends, or cloud provider SDKs; `Puck.World.Presentation` reads `WorldPresentationFeed` snapshots and must never reference `Server` or backends; `Puck.World.Vocabulary` compiles documents without pulling in `Client` or `Server`. Keep cloud SDKs (`PUCKARCH009`) isolated inside `<PuckProvider>` projects (`Puck.World.Azure`).
- **Validated edits & incremental reloads:** Compile via `WorldCompileSession`. Saved reloads run through `WorldSourceWatch` → `WorldReloadDelta.Between` → `WorldDefinitionMembers.MergeReload` → `WorldDocument.TryInstallEdit` (choosing narrow vs. full install via `ReloadInstallKindOf`), folding host/old entries via `WorldPersistence.FoldJournal`. Hold the installed definition and pins on refusal, and name compiler-generated entries via `GeneratedName`.
- **Client appearance journal parity:** `WorldClient` / `WorldSceneEmitter` reconciles only the bodies named by `IWorldStampSource.AppearanceChanges` (`WorldPoseTable.Left` for departures). Whenever `WorldBodyStampCensus` reads a new snapshot field, emit it into `AppearanceChanges` inside `WorldClient.DeliverSnapshot` or bodies stay visually stale.
- **Standing cross-world reads vs. activations:** Passive cross-world reads (`WorldStateFollow`, sky views, seam neighbors) go exclusively through `WorldInstanceHost.TryLookUpStandingRead` and start nothing unless the destinations row declares `starts` (which uses `TryResolveSession`). A followed row always tracks its destination row's own leader (`StateAdvance.TryCarry`, `world.counters world.federation`), never the visitor's prior world.
- **Console cross-world addressing:** Verbs addressing another running world take a trailing `instance:<name>` token parsed solely via `TryResolveInstanceToken` / `TryResolveInstance` (`args.Head(count)`), never parsed per module; world-local verbs explain why in their help text.
- **Package layout & camera separation:** Resolve shipped packages via `WorldShipment` and document directories via `WorldHostLayout.DocumentDirectory`—never hardcode `worlds/official`. Keep body camera feel, chase clearance, and HUD layout changes presentation-side without feeding back into simulation state.

## Deep-dive references and docs

| Reference | Covers |
|---|---|
| [Authority, disclosure, and federation](references/authority.md) | Submission envelopes, grants, `WorldStateDisclosure`, atomic `WorldStreamIngress` cuts, transfers, `$origin` validation, and replay. |
| [Hosts, UI, addons, silo, browser, agents](references/hosts-and-extensions.md) | `WorldPresentationFeed`, `InterfaceSurface`, Orleans `WorldSiloHost`, WASM `BrowserSession`, addons, hosted machines, `AgentBridge`/`AgentHarness`, and MCP/Azure extensions. |

Full docs: [Project map](../../../docs/project-map.md), [`Puck.World.Schema`](../../../src/Puck.World.Schema/README.md), [`Puck.World.Server`](../../../src/Puck.World.Server/README.md), [`Puck.World`](../../../src/Puck.World/README.md), [Console commands](../../../docs/reference/commands.md), [Hosting](../../../docs/reference/hosting.md), [Scripting](../../../docs/reference/scripting.md), [Extensions](../../../docs/reference/extensions.md).

## Route adjacent work

| Skill | Use when the task involves |
|---|---|
| [world-operator](../world-operator/SKILL.md) | Running, attaching to, scripting, testing, or capturing screenshots from a World (`puck_operator` MCP and CLI). |
| [puck-dsl](../puck-dsl/SKILL.md) | `.puck` grammar, `module`/`use`, lowering, and `PUCKnnn` diagnostics. |
| [sdf-authoring](../sdf-authoring/SKILL.md) | Creation geometry, materials, paints, rigs, attachments, and volumes. |
| [rendering](../rendering/SKILL.md) | SDF render passes, irradiance probes, shader reloads, and GPU counters. |
| [state](../state/SKILL.md) | State arenas, rules, transforms, topologies, and generators. |
| [physics](../physics/SKILL.md) | Body motion kits, fixed-point contact fields, and rigid pairs. |
| [input](../input/SKILL.md) | Channels, control applications, bindings, and seat modes. |
| [media](../media/SKILL.md) | Audio mixing, music clocks, and video/audio recording. |
| [gaming-bricks](../gaming-bricks/SKILL.md) | Emulated console cores (`HGB`, `AGB`, `HGD`) inside hosted screens. |
