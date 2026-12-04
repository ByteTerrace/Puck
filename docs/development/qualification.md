# Qualifying a package

`puck qualify` checks a producer-built `Puck.World` package against the release profile, `tests/Puck.Qualification/release.profile.json`, which says how the package is published and what it must survive. It runs the package's own World, never a build of the checkout, so what it proves holds for the bytes that ship. It needs a GPU on each backend, so it runs on a GPU machine with nothing else on the GPU, and only when the owner calls for qualification. The [CLI reference](../reference/cli.md#puck-qualifypackage-qualification) holds the command's options and exit codes.

## Running it

Publish the World as CI's artifact producer does, then qualify the output:

```text
dotnet build src/Puck.World -c Release -p:PuckShaderSpirvEnabled=true
dotnet publish src/Puck.World -c Release --no-build --no-restore -p:PuckShaderSpirvEnabled=true -p:AppendRuntimeIdentifierToOutputPath=false -o artifacts/world
puck compile --tree worlds --output artifacts/world/worlds
puck qualify artifacts/world --profile tests/Puck.Qualification/release.profile.json
```

`PuckShaderSpirvEnabled` matters on Windows: a one-project build ships Direct3D 12 bytecode alone, and every Vulkan cell would be refused. A CI download of the published World qualifies the same way. `--list` checks the package and prints the matrix and each cell's script without booting anything.

A run checks the package's entry assembly is in the profile's publish mode, installs a clean copy in its run directory, and qualifies that copy in two halves: the functional canaries the profile names (none while the canaries are quarantined, [quarantined gates](../plans/open-items.md#quarantined-gates)), each run on both backends through `puck canary --world-artifact`, then the stability matrix. Each matrix cell boots from a fresh state root, sharing the device pipeline cache, with an overlay document that takes the workload's world as its basis and sets only offscreen presentation and the cell's extent. The report, a `puck.qualification.report.v1` document, records for each cell the backend, extent, device and driver, memory peaks against their bounds, validation-message count and verdict; the run directory is kept with the evidence unless a run with `--output` passes.

## The release profile

The profile is a `puck.release.profile.v1` document whose schema `puck schema` generates; `puck qualify` refuses a profile with an unknown or missing member or a matrix it cannot run.

- **Publish mode** is framework-dependent ReadyToRun, the form CI publishes (`Puck.World` is not AOT-compatible). The entry assembly must carry a ReadyToRun header, which a plain build never does.
- **Compiler discovery** is `None`: a shipped world's pipelines load from the [package store](../reference/shaders.md#the-builds-package-store), so each matrix cell runs with every directory holding `dxc` removed from its search path, and a world that asks for a compile fails. `Path` would let the World find the compiler, as on a developer machine.
- **Validation layers** are on for both backends (`debugLayers`). A cell fails on any `[vulkan-debug] validation` or `[d3d12-debug]` message, including `[d3d12-debug] live` lines for objects still held at teardown, and fails when its backend never prints its layer's live line (`[d3d12] debug layer live`, `[vulkan] validation layer live`), so a silent run can be told from an unwatched one. The Direct3D 12 recorder corrects a declared old layout from tracked state, so a wrong layout shows only on Vulkan.
- **The matrix** is two backends, two resolutions (1280×800, the Steam Deck's panel, and 1920×1080) and one workload, `official`, which boots the official world as `compile --tree worlds` composes it. Each cell waits up to 180 seconds for `world.wait ready`, then warms up, soaks, reloads the world twice with a warm-up after each, and soaks again. A workload may also churn a pipeline (`pipeline`: reloads, resizes, loads and unloads of a `views.graphs` row); the official world has none. Lengths are ticks or submitted frames, never time; `timeoutSeconds` only bounds a hung World.

## What a cell checks

- **No object created while soaking**: every `gpu.created.*` count in `world.counters --json` is equal before and after each soak, so a warm-up shorter than the mesh bake fails.
- **Exactly the installed graph**: after each pipeline step, `pipeline.inspect` shows the instance owning exactly its graph's steady-state bytes (`owned=` equals `steady=`), and after an unload it refuses.
- **Memory bounds**: the largest `owned=` or `peak=` stays within `peakOwnedPipelineBytes`, and the largest `gpu.memory.device-local.peak` within the cell's device-local bound; a cell with a bound but no reading fails.
- **Every world reload applies**, every wait is reached, no pipeline candidate is refused, and no validation message appears.

A cell's device-local bound takes one of two forms. `device` names a profile in the world's `render.devices` whose frame-bar size is the cell's resolution, and the bound is that profile's memory bar (`deviceMemoryMiB`, or `hostMemoryMiB` on unified memory); of two devices at one size the cell names the smaller bar. `peakDeviceLocalBytes` is a measured tripwire: a bar device's reading plus a tenth, rounded up to a MiB. Every report records the peak whether or not a bound is set. The values live in the profile and the world, not here.

Frame-time and reload-stall checks are deferred, and a run prints them with their reason: timing is evidence beside counts, never a gate ([the rule](../decisions/rendering.md#the-pipeline-foundation)).

### Verdicts

| Verdict | Meaning |
|---|---|
| Pass | Every check the cell makes held. |
| Fail | A check saw the package misbehave, or the World exited, timed out or answered a scripted command unexpectedly. A world that asks for a shader compiler under discovery `None` fails. |
| Blocked | The cell could not run here: no usable device for the backend, a tool `Path` discovery needs is absent, or the run's own infrastructure refused. |

A functional canary passes when its run exits 0, fails on 1 and is blocked otherwise. Any failure fails the run (exit 1); otherwise any blocked check exits 2, and all passing exits 0.
