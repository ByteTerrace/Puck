# Hosts, retained UI, addons, silo, browser, and agents

Architecture map for the modern composition roots and extension subsystems around `Puck.World.Server`. See [Project map](../../../../docs/project-map.md) for enforced `<PuckLayer>` dependency rules.

## Desktop presentation split (`Puck.World.Presentation`, `Puck.World`)

- **Frame snapshot isolation:** `Puck.World.Presentation` may not reference `Puck.World.Server` or GPU backends. After each fixed step inside the boundary window, `WorldPresentationCollect` publishes immutable snapshots into `WorldPresentationFeed` (`WorldTickRecord`, `WorldMachineTable`, `WorldObservationTable`, `WorldDiagnosticCopy`) consumed by `WorldRenderRoot`, `WorldScreenBinder`, `WorldHudBindingResolver`, `WorldAudioDirector`, and `WorldDiagnosticOverlay`.
- **Probes & HUD:** Interactive presentation tuning lives in `WorldProbes` (`probe.<name>`, `probe.status`, `probe.record`), while structural HUD edits reconcile slot bindings without bypassing the binding table.

## Retained UI (`Puck.World.Interface`)

- Runs document `interface` trees strictly on disclosed reader views: build views solely via `WorldStateDisclosure.Compose` into `InterfaceView`, lay out responsive paint/semantic trees in `InterfaceSurface` (using `InterfaceFont` metrics) into an `InterfaceFrame`, and resolve interactions via `Activate` against the live view so withdrawn/stale buttons never fire. Currently hosted in `Puck.World.Browser`.

## Distributed & browser hosts (`Puck.World.Silo`, `Puck.World.Browser`)

- **Orleans silo (`Puck.World.Silo`, `--silo`):** Runs boot-free `WorldInstanceHost` inside `WorldSiloHost`. `WorldGrain` (`IWorldGrain`) manages activation lifecycle only; live gameplay continues directly over `WorldPeerCall`. `SiloCommandModule` exposes `silo.status`/`.grains`/`.publish`/`.activate`/`.deactivate`/`.checkpoint`.
- **Browser WASM engine (`Puck.World.Browser`):** `browser-wasm` publish executing `Puck.World.Schema`, `Puck.State`, `.puck` transpilation/LSP, and `WorldServer` (`BrowserSession`, `BrowserTable`, `BrowserLanguageServer`) behind `[JSExport]` shims (`BrowserExports`, `BrowserTableExports`) for `src/Puck.Dashboard`. Ships no GPU backend or emulator core (`deferred[]` reports machine engines).

## Addons, hosted machines, agents, and cloud providers

- **Deterministic WASM addons vs. recorded external extensions (`Puck.World.Addons`):** `WorldAddonRuntime` / `AddonSimulationPump` mounts Wasmtime guests through `IWorldAddonHost` with three per-tick pumps (`TickAddons`, `ApplyContributions`, `ResolveReads`) and whole-batch refusal (`AddonMutateRefusal`). External non-deterministic integrations use recorded extension contracts ([Extensions](../../../../src/Puck.World.Server/Extensions.md), [Configuration](../../../../src/Puck.World.Server/ExtensionConfiguration.md), [Hosting](../../../../src/Puck.World.Server/ExtensionHosting.md)) rather than ambient I/O in rules.
- **Hosted machines (`Puck.World.Machines`):** `WorldMachineHost` runs `WorldMachineCatalog` engines through transactional two-phase prepare/commit/finish lifecycle hooks (`machine.state` diagnostics). Keep replacement guest/extension instances prepared before swapping out prior mounts.
- **Autonomous agents (`Puck.World.AgentBridge`, `Puck.World.AgentHarness`):** `WorldAgentBridge` / `WorldAgentMailbox` bind an ingress-capable `Principal` and `IServerLink` to a body at closed simulation boundaries (observing grants apply); `WorldAgentHarness` wraps five typed `puck_*` tools and approval gates over pluggable `ChatClientProvider`s (`Puck.World.AgentHarness.Azure`).
- **MCP & Azure providers (`Puck.Mcp`, `Puck.Mcp.Azure`, `Puck.World.Azure`):** Installed via `PuckExtensionSet`, never directly referenced by base hosts (`PUCKARCH009`).
