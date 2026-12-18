# Puck.World

Normal builds generate the registered world JSON and shader bytecode from their
tracked parents. See [generated assets](../../build/README.md) for build,
source-control, and packaging rules.

Puck.World is the application that composes a document-defined local
multiplayer world of up to 4096 simulated bodies (four local seats plus
autonomous stand-ins), rendered through the SDF engine and scripted end to end
over its own console. This project is the composition root of a multi-project
engine. This README owns application usage; sibling projects own their local contracts:

| Project | Owns |
|---|---|
| [`Puck.World.Schema`](../Puck.World.Schema/README.md) | The `puck.world.definition.v1` document model |
| [`Puck.World.Protocol`](../Puck.World.Protocol/README.md) | The wire/tape protocol |
| [`Puck.Networking`](../Puck.Networking/README.md) | The world-agnostic wire substrate—the frame grammar and reader/writer pair |
| [`Puck.World.Server`](../Puck.World.Server/README.md) | The authoritative runtime: the tick, entity table, grants, addons, owned worlds, storage, replay |
| [`Puck.World.Client`](../Puck.World.Client/README.md) | The per-machine client half: seats, the entity view, the fly camera application, and the binding-authoring layer |
| `Puck.World` (this project) | The audio director, the frame source, presentation, console command modules, assets, and `Program.cs` |

The reference-game design lives in the game guide;
nothing there is evidence that a capability is built. What each `Puck.*`
project is for is [`docs/project-map.md`](../../docs/project-map.md).

## Presentation inspection

Both windowed and offscreen GPU hosts use the same inspection feed and rendered
view picker. `world.view.pointer <x> <y>` supplies a Console-only inspection
point in client pixels (display pixels offscreen); `clear` returns to hardware
input. The point follows the published pane or whole-display view even without
a local seat or drawn HUD cursor. A true headless host refuses GPU inspection.

`view.annotate` circles problem areas on screen to point them out.
`view.annotate on|off|toggle` switches annotate mode (the standard binds no key to it). In annotate mode a left
drag in the window draws the ellipse that fits the drag box, a click draws a
small dot ring, a right click clears every outline, and no pointer button or
drag reaches a binding or the camera. The outlines are magenta over a dark halo,
numbered in the order they were drawn; while the mode is on a banner shows and a
magenta reticle marks the pointer, since the world hides the system cursor.
Leaving the mode keeps the outlines until `view.annotate clear`; `undo` removes
the newest. They draw on the overlay, so `world.screenshot` and the MCP frame
capture include them. `view.annotate list` (or bare `view.annotate`) echoes the mode and each outline as `center=<x>,<y> radius=<rx>,<ry>`
in fractions of the window's width and height, origin top-left, and
`view.annotate add <cx> <cy> <rx> [<ry>]` keeps one at those fractions. It is
presentation only: nothing reaches the simulation. A headless boot keeps and
lists outlines but has no window to draw them in; offscreen draws no overlay.

`view.isolate toggle <prototype> <shape-name>...` flips between the named
shapes alone and the whole creation; `view.isolate toggle default-mech pod* nozzle*` shows the
default character's mech-suit jetpack alone.

`world.inspect on|off|toggle` shows or hides the acting seat's editor panel; bare
`world.inspect` prints the same formatted snapshot. It includes the completed
GPU hit and captured palette address, point, normal, pixel cost, selection,
camera, ticks, render levers, counted work, capacity and reload refusal.
The acting seat's sky and air use the same text as `world.lighting`, followed
by its named clocks' presented ticks, phases, holds and rates. Long sky text
uses the panel's ordinary wrapping and elision.
`world.explain` takes one surfaced sample through the acting seat or pane's
existing pointer picker. It holds only the issuing console session's next line
until the sample completes or names its cancellation, and reports that verdict
once through the terminal, operator transcript and refusal count. It waits for
that sample's fence and reports the pixel's material. A missing pixel or a
current route that has not rendered refuses immediately;
registering its picker does not establish a rendered view. Changing seat or pane, a newer
pixel request or closing presentation settles an outstanding explanation.
Point and normal read `unavailable` until an inspector surface sample completes;
an ordinary hover still reports its measured identity, distance and pixel cost.
A passthrough pane follows its own rendered residency, scale and shading quality;
its placement costs and pass timings use that same view.
`world.cost <placement>` reads live placement ownership; bare `world.cost`
uses the completed pointer hit, and `world.cost top [n]` lists the largest rows.
Shared program overhead is reported separately and reconciles to `world.budget`.
`world.cost sky` prints each node's latest completed sky, composite and
environment passes, including the gradient, disc, stars and clouds detail
rows. Evaluations, hashes and texture loads are counted where they run. Fog's
environment-map reads belong to the gradient row. A skipped pass has no
counts; a retained submission keeps its identity and reports historical work.
These are presentation queries and never submit simulation input.

Every inspector line fits the panel's 96 columns: a long line wraps onto
indented continuation lines and ends in `...` past its own budget, and pass
times past the panel's 32nd line are counted in a closing `... n more lines`.
A reload refusal shows its file and location first, relative to the world's
document directory.

`world.gpu-timing on|off` enables optional observational per-pass timestamps;
bare reports the mean per submission (`per-submission`) and the mean per presented frame (`per-presented-frame`) over each node's
last 32 completed submissions, plus the longest submission (`max-submission`). A skipped pass contributes zero to its per-presented-frame
mean. Rows show the sample count and the last submission that timed the pass.
A row is stale once all its samples have left the window. Each readout (bare, `timeline` and `summary`)
carries the World's settled-state stamp (`settled` or `partial(...)`) in its header and opens with two lines: `gpu-clock:` gives the adapter's graphics clock over the span of the window it covers (its
median and range, its share of the adapter's highest clock, and the adapter's utilization, read every 100 ms by
`AdapterTelemetryRecorder`, which starts when `world.gpu-timing on` (or a benchmark recording) asks and stops when it
ends, so the first readout after turning timing on may say it has too few readings), and `render-scale:` gives the world view's mode, grid
and ceiling. Under vsync a driver lowers the clock until a light scene only just makes the frame interval, so a clock
under 80% of the maximum means the milliseconds read high, and the line says so; with no adapter provider it says
`unavailable` and why. A `presentation:` line then says how presentation was paced over the window (`unbounded`, `paced`
or `changed-within-window`, from `PresentPacingControl.PacingSince`), and a paced or changed window that held an idle
gap of a millisecond or more (its `idle-upper-bound`) adds one `!!` line, since the passes cost more for the frames after
an idle gap and the window's means then mix two GPU states. Each pass row prints `median-submission` beside the mean
per submission, a node's row in `summary` prints its median per presented frame, and a `queue-median` line follows the
queue line; a mean far from its median is a window that held two states. `world.fps` names the same mode for its window.
The inspector's FPS and timing
rows follow that toggle. Timing starts off and creates no timestamp objects or
commands until requested; dynamic resolution (see [Graphics options](#graphics-options))
also requests them while it reads the views' GPU frame time, in which case the
toggle controls only the readout and bare `world.gpu-timing` reports
`off (recording for dynamic resolution)`. A device without timestamps, or a timestamp pool or
readback the device will not create, refuses timing for that render-graph
instance by name (`<instance>: refused <reason>`); the graph keeps rendering and
nothing is tried again until timing is turned on anew or the operator's
`gpu.faults` change. An offscreen host
supports explicit placement costs and timing; the panel and pointer feed belong
to the windowed presentation.

## Operator access

For AI pairing, `world.control start|stop|status` manages an authenticated
Operator attachment without restarting World. `--control` starts the same
endpoint at boot, as a first console line `world.control start` would, and
prints its `[world.control: operator attachment <file>]` line on stderr; it is
a per-run choice, never a document field, and absent the endpoint stays closed.
CLI serves console exec and completed PNG tools over local stdio or
OAuth-protected remote HTTP; see [setup and trust](../Puck.Mcp/README.md).

## Usage

For the prior-art debug world's portals (a window onto a second world, walking through
it, and a portal seen through a portal) and the verbs that inspect them, see
[Prior-art debug world portals](../../experimental/debug-world/debug.md).

For the standard's avatar, see [the avatar kit](../../worlds/standard/avatar/README.md):
the humanoid and the default character built from it, with the humanoid lab's
inspection cameras, walking and flight poses, and live document reload.

The prior-art [Moth courtyard](../../experimental/src/Puck.World/Assets/worlds/moth-courtyard.md) imported an earlier model into an
eight-body scene: one isolated inspection subject and seven held pose stations,
with named cameras and independent sky and volumetric-cloud toggles.

For service extensions, use the [configuration guide](../Puck.World.Server/ExtensionConfiguration.md)
and the [Azure example](../Puck.World.Azure/azure.extensions.example.json). The operator
selects the file with `--extensions-config-file`; `world.extensions.catalog`
lists every composed [extension](../../docs/reference/extensions.md) and its
contributions, and `world.extensions` reads back the configured connections and
participants.
World composes both Gaming Brick forges, the Gaming Deck forge and
`WorldServerExtension` as built-ins and discovers the rest (`Puck.World.Azure`
among them) from
`extensions` beside the executable and in the checkout it was built in, or from
the directories `--extensions-dir` names instead
([what a world folder may do](../../docs/reference/world-folder-trust.md)); an
installation it cannot use refuses the boot by name. Imported world content
cannot enable cloud access by itself.

The [debug world's granary board](../../worlds/debug/granaries.md) renders the existing Azure
deployment's storage inventory as pieces on a tabletop board in the gallery's board game room; the same collection
tables can serve a text world. A dealt instance can preserve gameplay-owned
transforms and facets across inventory refreshes, and `world.reflow.preview` / `world.reflow.status` / `world.reflow.commit` rearrange
declared footprints through a guarded, undoable placement-and-payment batch. The board guide owns the policy
and its current boundaries.

```bash
dotnet run --project src/Puck.World -c Release -- --world worlds/debug --exit-after-seconds 6
```

`--exit-after-seconds 0` (or omitting the flag) runs until the window closes.

If another engine holds the account, the window opens with a read-only warning
first in its title, even for a world that asks for fullscreen. The person can
still toggle fullscreen with Alt+Enter on Windows. To keep character progress,
close the other engine and restart this session.

For repeated launches, publish once for the target desktop and run that artifact:

```powershell
dotnet restore src/Puck.World
dotnet publish src/Puck.World -c Release -r win-x64 --self-contained false --no-restore -o artifacts/world
dotnet artifacts/world/Puck.World.dll --world worlds/debug
```

Use `linux-x64` for a Linux desktop. World publishes with
[ReadyToRun](https://learn.microsoft.com/en-us/dotnet/core/deploying/ready-to-run)
precompilation to reduce first-use JIT work. This makes publishing slower and
assemblies larger; ordinary `dotnet build` and `dotnet run` still use IL, which
compiles every method a boot calls. The tools' World build store (the World
`puck_world_start` and `puck test` boot) publishes the
checkout's portable build this way, one image per assembly, each made again
only when its assembly changed. `-p:PublishReadyToRun=false` opts out for a comparison. The plain restore
prepares both desktop runtime graphs and the compiler pack in World's own
restore, so the publish passes `--no-restore`. A publish that restores with
`-r` fails with NU1004 in every library: `-r` reaches each project's restore,
and the libraries' lock files carry no runtime identifier. That failed restore
also leaves the libraries' assets files broken, so run the plain restore again
after one. A per-assembly ReadyToRun image leaves the generic instantiations
over framework types to the JIT, `System.Text.Json`'s metadata for the document
model most of them, because the precompiler cannot reach them outside the
framework's version bubble. A composite image puts the framework and Puck in
one bubble (`-p:PublishReadyToRunComposite=true` with a self-contained
publish), and `puck assemble player` publishes that way. Read a boot's JIT work
with `host.memory`'s `jit methods` just after `world.status`: an IL build
compiles roughly twice what a per-assembly image leaves, and a composite image
leaves about a tenth of that. The count keeps growing while the World runs,
because it also counts the tiering thread recompiling hot precompiled methods
(twice each under dynamic PGO: instrumented, then optimized); the tier of each
compile is in the JIT's own summary (`DOTNET_JitStdOutFile` with
`DOTNET_JitDisasmSummary=1`). Every ReadyToRun shape shares the precompiler's
intermediate directory, so the project empties it when the shape changes
(`PuckReadyToRunShape`): without that, a per-assembly publish after a composite
one ships the composite's component stubs without their image, and the folder
fails fast at start. The composite artifact is about half again as large (one image,
`Puck.World.r2r.dll`, holds most of the difference) and takes several times
longer to publish. Because that image holds the framework's code with Puck's,
every Puck change rewrites it, so a release uploads it again whole. CI publishes the already-built portable assemblies with
`AppendRuntimeIdentifierToOutputPath=false` and `--no-build`; the project
regenerates the runtime-specific dependency manifest in the publish directory.
Precompilation does not rebuild C# sources or replace the portable build's
manifest. Measure a published artifact with
`puck bench startup --world-artifact artifacts/world/Puck.World.dll`.

`--world` takes a `.world.json` document or a `.puck` source, which boots
without a prior compile. A source that declares several worlds — a
composition such as [Rulepush](../../experimental/worlds/rulepush/README.md) — boots the
world it declares `entry world`; `--entry <name>` boots another of its declared
worlds instead, which is how a level of a composition is worked on directly:

```powershell
dotnet run --project src/Puck.World -c Release -- --world worlds/rulepush/rulepush.puck
dotnet run --project src/Puck.World -c Release -- --world worlds/rulepush/rulepush.puck --entry hedges
```

Either way the game stages every declared world under
`<state-dir>/compositions/<source name>`, so each border crossing finds its
neighbour, and prints one `[world] composition:` line naming the staging
directory and the world it booted. A composition with no entry and no
`--entry`, an `--entry` the source does not declare, and an `--entry` beside a
world that is not a composition each refuse the boot by name.

A document reference inside a world (`imports`, `references`) names a
document, such as `games/poker`, never a file. It resolves to the `.puck`
source beside the referrer when one exists and to the `.world.json` document
otherwise, so a package's source tree and its compiled copy
(`puck assemble worlds`, which carries compiled documents) boot the same worlds.

A `.puck` source compiles once: the boot, every import it reads, and
`world.reload` compile through one cache, kept per user in `compilations` under
the [per-user Puck directory](../../docs/contributing.md)
and shared with the CLI, so a second boot of
an unchanged source tree compiles nothing. A held compile is used only while
every file it read — the source, its modules, its locks and assets, and every
path it probed — still holds the same bytes, so an edit recompiles exactly the
sources that read the edited file. The boot's own work (documents read and
merged, sources compiled or answered from the cache, parses, validations,
neighbour resolutions and more) is the `world.boot` work source every counters
report reads.

An edited reload compares the composed root members with the authority's last
source revision. It can reuse unchanged sections and keep the results of
placement expansion, first fills and boot settlement when the edit changes
none of their inputs. Changed input sections, private draws and boot
overrides require fresh preparation. The authority still merges the delta
over its live document and validates the result before installing it.

A boot takes its drawn definition from a
[compiled world](../../docs/overview.md) when one
holds for the document: the `<name>.puckb` beside it, which `puck compile` writes
(a compiled package carries one for every world), or the one a previous
boot wrote into the per-user `compiled-worlds` cache, which every boot shares
whatever its `--state-dir`. A boot that finds none, or finds chunks that no
longer hold, derives them and writes the whole compiled world into that cache.
The entry point names the per-user caches a boot reads and fills
(`compiled-worlds` and the `.puck` `compilations`) and hands them to the boot as
`WorldCacheRoots`, so a host or test that composes World services uses
directories of its own.

Boot prints one line naming the world-definition file it loaded (the `--world`
document, or a package's entry after a `[world] package:` line), one
`[world] compiled world:` line naming the compiled world it read, the chunks it
kept and derived, and where it wrote one, one naming
the recording document, and one capability-disclosure line per mounted addon. The full CLI
flag surface (backend, size, world, recording, user id, present mode, listen,
connect, federation key) is declared in `Program.cs`; the graphics API is the boot-time
choice `--backend directx|vulkan` (Direct3D 12 is the Windows default),
because changing APIs rebuilds the whole render host. `--debug-layers [basic|full]`
creates the device with its backend's validation, printing `[vulkan-debug]` or
`[d3d12-debug]` lines and naming the device's objects. A bare flag is `basic`, the
API layer (on Vulkan with synchronization validation), which `puck soak` passes
for the backends its profile lists; `full` adds the GPU's own checks
(Direct3D 12 GPU-based validation, Vulkan GPU-assisted validation and best
practices), at the cost of minutes of pipeline instrumentation and much slower
frames ([Direct3D 12](../../docs/rendering/directx.md#validation),
[Vulkan](../../docs/rendering/vulkan.md#validation)). `--software-gpu` (with
`--backend directx`) creates the Direct3D 12 device on WARP, the software
rasterizer, so a machine whose GPU another job holds, or one with none, boots the
same frames on the CPU, slowly; its bake keys meshes by the same identity as a
hardware bake. A development build runs it on the redistributed WARP in its `WARP/`
folder, and the boot log's `[d3d12] warp` line names the one that loaded
([the runtime](../../docs/rendering/directx.md#the-runtime)). `--capture-tool pix|renderdoc`
loads a GPU capture tool into the process before the device exists (PIX for
Direct3D 12 only, RenderDoc for either backend) and names the device's objects,
so `gpu.capture` can capture chosen frames
([Direct3D 12](../../docs/rendering/directx.md#gpu-captures),
[Vulkan](../../docs/rendering/vulkan.md#gpu-captures)); a tool that is not
installed refuses the boot.

`--help` (or `-h`) and `--version` exit before host setup: they do not load a
world, open a window, or initialize storage. Use `--version` alone; the parser
refuses combining it with other arguments. Invalid options exit with a diagnostic.

| Exit code | Meaning |
|---|---|
| 0 | The run ended normally. |
| 1 | The boot was refused by its options, world document, or configuration, or it asked for Vulkan from a build that carries no SPIR-V (a Windows build of one project). |
| 2 | This host cannot run the boot: the selected graphics backend has no usable device, the operating system does not offer it (Direct3D 12 off Windows), or the QUIC listen endpoint cannot be bound (the address is in use, the operating system refused it, or QUIC is not offered here). Stderr carries one `[world.host: unsupported: <resource> unavailable: <reason>]` line, such as `vulkan device unavailable: …` or `quic listener 127.0.0.1:7777 unavailable: …`. |
| other | A host pump or service failed; the exception and its stack trace go to stderr. |

A backend raises `GpuDeviceUnavailableException` from its own device bring-up
when the loader or driver is missing, no adapter meets its requirements, or the
driver refuses the device. Both boot shapes report that as exit 2. The offscreen
shape brings its device up while the host starts. The windowed shape brings it
up in the window pump's presenter activation, before the window is shown. Either
way, the failure is reported rather than surfacing inside the frame loop.
`Program.cs` ends in `LauncherHostRun.RunAsync`, which maps both places to the
exit code. A pump that fails for any other reason fails the run, so the process
never exits 0 after a pump crashed. Teardown after such a failure still runs
every step. A step that fails then is logged and never replaces the original
failure. Each GPU consumer releases only what it allocated, so after a failed
bring-up nothing asks for the device.

SDF kernels can change within that running host: edit a kernel's HLSL, then
issue `world.shaders.reload`, which compiles the kernel sources the checkout's
`src/Puck.SdfVm/Assets/Shaders/Sdf` carries (a World with no checkout reads its
deployed copy; an argument names another tree), and inspect
`world.shaders.status`; both answers name the directory read. The
request swaps changed compute pipelines at a frame boundary while retaining
world and GPU scene state. A compile error or failed validation keeps the
previous set. See the [shader reload contract](../Puck.SdfVm/README.md#reload-compiled-shaders)
for scope and binding-layout limits; `world.reload` remains the world-document verb.

**Networking.** `--listen <ip:port>` binds
the QUIC peer endpoint (`WorldPeerHost`) so a remote peer can join the same
ordered domain a local script drives; `--connect <ip:port>` keeps the normal
world/presentation composition while its local seats are authorized and driven
by that remote authority. `--authority-namespace <namespace>` names the
authority namespace of the world the run plays, in place of the `--world`
document's `host.authorityNamespace`: beside `--connect` it is the namespace
that remote must prove at its handshake, and on any other run it is the run's
own, which its identity and federation signing subject take. So one document
that declares no namespace boots both halves of a pair, each run naming the
same one. A remote that proves another namespace is refused, and a client that
names none either way refuses the join by name. Listening and connecting may coexist on the shared
`Puck.Networking.Peers.Peer`; neither is enabled by default. A document's
`host.listen` is a request: without `--listen` the world runs, no socket opens,
and the World says which endpoint to pass to allow it. The listener binds
while the host starts and narrates `[world.listen: bound <ip:port> …]`; port 0
binds any free port, and that line names the one bound. An endpoint that is not
an `ip:port` pair refuses the boot with exit 1, and one this host cannot bind
exits 2 as described under the exit codes above. A local run names `127.0.0.1`
(or `::1`); only a deployment names `0.0.0.0`. On Windows, msquic
still opens the listener's UDP port on every interface whatever address the
endpoint names, so a QUIC door can raise a firewall prompt that the address does
not prevent. Windows asks once per executable image path, so start a listening
World as `dotnet Puck.World.dll`, the way every `puck` verb does, and one decision
for the shared `dotnet` host covers every worktree
([conventions](../../docs/contributing.md)).
A dial to a loopback endpoint binds its own socket on loopback. The networking
library owns TLS, certificate-bound identity, and bounded message delivery;
there is no TCP fallback. `PeerStream` adapts those messages to World's byte
codecs. After that peer handshake, an interactive connection crosses two
application checks: `WorldHelloDoor` (the version-1 protocol contract) and
`WorldAdmissionDoor`
(`Puck.World.Schema`'s `WorldAdmissionDoor.cs`)—a challenge-response
identity check over `Puck.Attestation`'s signed attestations against the
world document's own `admission` section. A world authoring no `admission`
entries admits no remote peer at all, and no traveller from another authority
either (deny by default—a transfer's own arrival verdict comes from the same
section, through a keyless `federatedAuthority` row naming the source authority
namespace or `*`). Transport identity alone grants no World permissions.
`world.peers` (operator-only) echoes each connection's mapped principal and
disclosure tier, plus a `population:` group naming admitted and transferred
remote bodies, including control sessions without a QUIC listener. Verified
identities and endpoints are included only for the host console;
`world.admission` echoes the document's own authored entries and each
one's `disclosure`. The operator edits them on the running authority with no
restart or reload: `world.admission add <row-json>` upserts a row (keyed by
domain, subject and arrival kind), `world.admission pin <subject>
<spki-base64>` upserts the row that trusts one P-256 key signing directly as
that subject (`WorldAdmissionEntry.Pin`, the row `puck federate` writes),
and `world.admission remove <domain> [subject]` drops the identity's rows. Each
is a journalled `admission` mutation, so `world.undo`, `world.save` and
checkpoints carry it. A peer already connected under a removed or narrowed row
is re-authorized in the tick the edit applies, as a reload would: it loses the
grants the row no longer mints, and its connection closes at its next
credential check. `world.projection` echoes what this authority would hand a
peer at each tier—the byte size and the section inventory—or at the tier a
named federation namespace resolves to.

Authority-to-authority projection and transfer additionally require
`--federation-key-file <path>` on both processes. The file is a DER-encoded
PKCS#8 P-256 private key with nothing after it; a key on any other curve, or
one followed by trailing bytes, is refused at boot by name. A fresh challenge authenticates
and binds every connection to its claimed source-authority namespace before any
observe, reserve, commit, status, intent, or submission operation is accepted;
omitting the key disables federation by name while leaving ordinary admitted
peer listening available. `puck federate` stages a key for every
authority of a federation it stages.

**Hosted Puck.** Sign in with a ByteTerrace API Users account. An install from
the [player channel](../../docs/contributing.md) carries the
deployment's sign-in and its provider, so from the install:

```text
Puck.Launcher.Stub.exe --connect play.puck.byteterrace.com:7825 --authentication-config-file world-authentication.json
```

A source build uses the generated authentication configuration from the deployed
[Puck world release](../../docs/contributing.md)
and needs the provider installed in the checkout's `extensions/` directory:

```text
dotnet run --project src/Puck.World -c Release -- --connect play.puck.byteterrace.com:7825 --authentication-config-file /path/to/world-authentication.json
```

The run generates a key it never stores, signs in through the installed
provider the configuration names, and asks the authority's issuer to vouch for
that key, presenting the sign-in credential only once the authority's transport
key matches the configuration's `remoteKeyHash`. Every federation proof after
that is the run's own signature, carried with the issuer's two bindings; the
issuer is asked again before the binding ends. Do not combine this client
configuration with a federation private key. A refused sign-in ends the boot
with `[world.authentication: configuration refused: …]` naming the issuer's
answer. The primary world admits sixteen network players and gives disconnected
seats sixty seconds of reconnect grace. Connections in one process share a
session namespace, `<issuer domain>/<subject>/<session>`; starting a new process
creates a fresh traveller namespace. Cross-process body recovery is a separate
travel concern. The hosted silo is a closed rewind group, which admits a signed-in
player's party as a guest: its seats land at the world's own spawn, and the world
keeps nothing of a session whose last traveller it retired.
A client whose traveller is gone, because it was away past the reconnect grace or
the deployment was restored to an earlier point, is told so
(`[world.transfer: seat N returned to 'boot': its traveler ended …]`), takes its
seat back and joins again at the spawn. A client whose issuer replaced its root
during the run is told its session ended and must be started again. The [Azure sign-in provider](../Puck.World.Azure/README.md#silo-hosting)
owns token validation and group membership policy; those concepts stay outside
the engine, and the
issuer decision
owns the trust model.

**Hosting players yourself.** A listening World runs an issuer with
`--issuer-config-file <issuer.json>` beside `--federation-key-file`: `keyFile`
(the root's PKCS#8 P-256 key), `signIn` (an installed provider's `type` and
`settings`) and optionally `subjectValiditySeconds`. The engine's own
`puck.accounts` provider lists the accounts the host vouches for, each a subject
and its base64 public key; a player's configuration names `subject` and the
account's `keyFile`.

**Branding.** `host.title` and `host.icon` are the window's caption and its
icon. Both are durable document fields with no CLI reflection, so a world
shipped by someone else wears its own name and mark rather than the engine's.
`host.icon` resolves against the world document's own directory (an absolute
path is taken as-is), so the `.ico` travels beside the world file:

```json
"host": { "title": "Harbour Nine", "icon": "harbour-nine.ico" }
```

Authoring neither wears the executable's own icon and `Puck: World`. An icon
this OS cannot read falls back the same way rather than refusing the boot.

**Physical devices.** A windowed World opens every gamepad and receives the
window's keyboard and mouse events. `--devices none` opens no pad (no gamepad
manager, arbiter or capture is registered) and drops every OS key, text and
pointer event before a seat sees it; stdin, `player.signal`, `body.*`, schedule
rows and MCP are unaffected, and stderr opens with `[world.host] physical input
devices are off`. It is an operator's per-run choice with no document member, and
the default is `all`. Agents and `puck` verbs that boot a World pass it
([the ruling](../../.claude/skills/world-operator/references/captures-and-scripts.md#an-agents-world-opens-no-physical-device)).
A headless or offscreen boot opens no device either way.

**Headless.** `--headless` (or the document's `host.presentation: none`) boots
with no window, no GPU device, no swapchain, and no audio device—the
authoritative server, console, and tape only:

```bash
dotnet run --project src/Puck.World -c Release -- --world worlds/debug --headless --exit-after-seconds 6
```

`--headless` is a developer/CI reflection of `host.presentation`, never a
separate product (the unification contract): the SAME console verb surface
drives both shapes, minus whatever presentation composed. The command
VOCABULARY itself must be identical in every shape—the document validators
check a world's `bindingOverlays`
against whatever this composition registers, so a genuinely presentation-only
verb (`world.fps` and the other graphics options, host and audio levers,
recording) refuses as
UNKNOWN over headless stdin, while `player.mode` (and the fly camera
application it can activate) is CORE-registered (nothing in its dependency
chain is GPU-typed), terminal-owned `console` is
registered beside `quit`, and `world.screenshot`, `player.wheel.*`,
`view.override`/`world.view.*`, and `pipeline.*` are
CORE-registered too but resolve their presentation dependency as OPTIONAL and
refuse BY NAME at use instead of going unregistered—a headless boot that
left a stock wheel sector unregistered would refuse the SAME boot document a
windowed boot admits. `screen.*` is
registered in EVERY shape (the machine host is core
state, not presentation-fed): `screen.insert`/`.eject` apply through the
ordered domain headless exactly as windowed, and `screen.source <index> camera|capture|desktop|probe|view|qr` still
checks the launch permissions before trying a device. QR encoding needs no device.
`WorldBootComposition.cs` is the split: `AddWorldAuthoritativeCore` registers
in EVERY shape, `AddWorldOffscreenPresentation` only offscreen, and
`AddWorldPresentation` only when a window is composed. `AddWorldBoot` selects
among them, and `WorldBootCompositionLawTests` resolves what it registers
without a device.

**Offscreen.** The document's `host.presentation: offscreen` boots a real GPU
device and the composed-frame render pipeline (the world render and its `views.post` passes—no
unified overlay/console-mirror/binding-bar, no audio device, no gamepad or
pointer input) with NO window and NO swap chain ever created, so
`world.screenshot` writes real PNGs of the composed world with nothing on
screen. There is no `--offscreen` CLI flag; author it in the world document:

```json
"host": { "presentation": "offscreen", "width": 640, "height": 480 }
```

Direct3D 12 is genuinely surfaceless (the device activates on its first GPU
call); Vulkan's device bring-up in
this codebase is fused to a real native surface, so this shape stands up a
native window through the SAME path the windowed shape uses but never shows
it and never builds a swap chain against it—see
`WorldOffscreenGpuActivation`'s remarks for the exact obstacle. Camera and
session screens render as in the windowed shape, through the views
`WorldScreenBinder.ConfigureViews` sets up. `WorldBootComposition.AddWorldOffscreenPresentation` and
`Puck.Launcher.OffscreenTickHostedService` are the seams; the server steps
exactly like `host.presentation: none` (`WorldSimulation`). The
offscreen host's time is its tick count, never the wall clock: it steps one
tick per rendered frame, so a slow frame delays the next tick instead of
letting the simulation catch up several ticks in one iteration. Until the
render graph reports the tick's frame rendered (a cold pipeline build, a graph
rebuilding, an input with no output for the frame), the host composes the same
tick again and steps none, narrating the hold once as `[offscreen] holding
tick T until its frame renders: <reason>`. A script that waits N ticks has N rendered frames behind it,
and a capture's frame reprojects from the frame of the tick before. The wall
clock only keeps the host from running faster than the world's rate
([host pacing](../../docs/reference/hosting.md#host-pacing)).

The display follows the extent its host asks each frame to fill
(`WorldDisplayExtent`): a windowed display follows the window's client area, so
a resize or a maximize renders at the window's own pixels, and the document's
`host.width` and `host.height` are only the window's first client size. The
window starts maximized when both are omitted, unless an explicit size or
`--frame-bar` is supplied. `--frame-bar <profile>` opens at that profile's
bar; `--frame-bar auto` opens restored and takes the bar of the profile the
opened device selects (`world.device-profile`) once that selection applies,
the selection whose table, memory bars and pacing the process runs by. Gamescope gets a fullscreen request. The restored
and offscreen size defaults to 800×600. A minimized window keeps the last
extent and composes at most twice a second. On the frame that reports a new
extent, the render root (`RenderGraphRuntimeNode.Resize`) schedules every
instance against it, every camera and session view fits its declared extent to
it (`WorldScreenBinder.ResizeDisplay`), and the panes are placed and published
over it (`world.view.panes` echoes the display extent). The cameras are
composed for the new extent from that frame on, while the root's graph rebuilds
at it beside the installed one, so until that graph installs the display shows
its last image and a capture waits: a screenshot armed on the tick of the
resize lands at the new extent, never as a frame projected for one extent and
shown at another. An offscreen display has no window whose size could change,
so `world.resize <width> <height>` (`WorldOffscreenCommandModule`, registered
only in this shape) sets the extent its host asks for, each side 1 to 16384
pixels; with no argument it echoes the current extent.

Both rendered hosts, windowed and offscreen, hold their clock for captures:
neither steps past an armed capture's tick, a scheduled row's or a
`world.screenshot`'s, until that capture is served or refused. Whatever keeps the render chain from serving the capture
(the engine's pipelines still building on a cold driver shader cache, or a
device being rebuilt), the host keeps
producing frames and answering the
console but steps no further tick, and the time it waits is spent, not owed,
so serving the capture releases no burst. The offscreen host's own hold on a
frame that has not rendered spends the same budget, so a capture armed during
a long build is refused once it is spent, while that frame hold continues
until the frame renders. The hold is bounded, and counts
from readiness: while the engine's pipeline set builds (or rebuilds after a
device loss), the run may hold its clock for 180 seconds in all
(`WorldCaptureScheduler.BuildHoldBudgetSeconds`), and once the engine is ready
for 60 seconds in all (`WorldCaptureScheduler.HoldBudgetSeconds`). Past either,
the capture is refused as `unserved` and the run steps on; a refusal the build
caused names it and its progress, such as "the engine's pipeline set is
building (12 of 14 pipelines created; waiting on sdf-world-surface,
sdf-world-views)", and a later capture the chain still
cannot serve is refused at once. `world.counters`
reports the hold under `world.captures`: `world.captures.held` (engine ticks
withheld) and `world.captures.ticks-while-armed` (ticks stepped while a
capture waited, which stays 0 in both rendered hosts). A capture still waiting
when the run ends is refused as `unserved` before the render chain is disposed.
A headless host has no render chain and never holds.

A capture row can set `converge` to 1–256 to render that many temporal samples
at its armed tick before writing the last one; zero, the default, captures the
next frame. Convergence freezes the first composition's presentation values,
including animation and camera followers, and advances only the ray-sampling
sequence. See [motion and views](../../docs/rendering/sdf/motion-and-views.md)
for the sampling and reset contract. Convergence captures a render-graph
instance, not a screen source.

## Seat controls and camera authoring

Nexus seats use standard third-person action semantics: left stick moves in the
live logical camera plane while preserving heading (lateral input strafes, and
holding forward while turning bends the trajectory with the view); right
stick yaw turns the upright character through `FaceX`/`FaceZ`, while both axes
orbit/look and never write `Turn`. Authors can pair `player.move` with
`player.look` for movement-facing/free-orbit alternatives, or use
`player.move.strafe` with `player.look.steer` for the standard action scheme.
The standard's on-foot controls (`onFootControls()` in
`worlds/standard/contexts/on-foot.puck`, which `worlds/standard/controls.puck`
lists) bind the left stick to `player.move`, the right stick to `player.look`,
mouse buttons 1 and 2 to `player.orbit` and `player.steer`, West to the dash,
and the `run` channel held on Left Shift and toggled
(`BindingEntryMode.Toggle`) on the left stick's press. Every context's controls
are listed in [the standard's contexts](../../worlds/standard/README.md#contexts).
`views.seatRig` authors framing, `views.seatControl` authors the
world's `World|Body` yaw reference and pitch envelope, and
`seatDefaults.seatCameraFeel` authors portable sensitivity/inversion/arming/rate.
A seat rig that reaches an `orbit` op takes live yaw and pitch input, which
`seatControl` bounds, so it needs one. A rig that reaches none frames a fixed
view and may leave `seatControl` out: no look input, follow, crossing or jump
turns its look, and the frame its camera-framed movement resolves in is the way
the rig's own picture faces (`WorldSeatViewState.NotePresented`). The
standard's side-on camera (`worlds/standard/side-on.puck`) is one.
`world.view.camera [player] [full|<key>,<key>...]` reads the last composed
camera's eye, target, forward direction and vertical field of view. The
`source` is `seat`, `framing` or `override`. The `camera` field names an
authored camera or `$operator` when one supplies the view. The seat's yaw and
pitch still describe its controls. Use `full` for every field or pass a list
of keys to read just those fields.

A seat's camera reads its rig from the document of the authority the seat is
routed to, and a rig operand bound to `state.<row>[.<key>]` reads that same
authority's rows: the client's own state mirror while the seat is on the
authority this client observes, and the routed authority's followed mirror,
at that authority's delivered tick, once the seat travels to another. The chase
framing's body scale, the seat's state-backed binding contexts and its radial
wheel's label and icon rows read the routed authority the same way, so a seat
never frames, binds or labels itself with the rows of a world it has left.
The wheel's rings are rebuilt only when one of the label or icon cells they read
changes, not on every state delivery.

A seat's route can change on any thread: the tick thread commits a local
transfer or runs a console verb, and a federated observer reports an onward
handoff from its socket worker. Publishing the claim is safe from either, but
what follows a route change rewrites the seat's bindings and binds its reads to
a state mirror, and neither takes a lock. `WorldSeatAuthorityRouter.RouteChanged`
therefore fires only on the thread that pumps and presents: `WorldHostStep`
delivers the changes published since its last delivery before a step's
intents, after the transfer drain, and after the other instances step. A
subscriber may assume it runs on that thread.

Binding contexts can also select complete control groups from gameplay state.
A context family named `state:<row>` reads that declared world-state row: a
scalar row publishes one value to every seat, while a keyed row reads the
controlled body's entity-index cell. Ordinary rule `setState`/`addState`
effects therefore switch mappings through the same validated, replayed state
pipeline as the rest of gameplay. `player.bindings` reports the published
state, matched group, and precedence winner. A missing row contributes no match,
which keeps portable profile layers usable across worlds. When the winning group
changes, held commands and chord/page latches from the old group are cleared.

## Build mode

Build mode is a Puck program: the standard's `worlds/standard/editor.puck`
authors the whole tool as rules over cells keyed by each seat's body (whether it
builds, what it holds, its grid and snapping, its current placement and its
reference), and the authority judges every edit from the seat's input. The
engine provides the mechanisms the rules read and act through, each with a
neutral default of none:

- **Aims** (`aims`, `WorldAim`): what a body's aim meets, and where a creation
  would rest there, snapped to a lattice, resting on floors and stepping out of
  walls. While an aim holds for a body, its seat sends the ray it aims along
  with its input (`WorldPointerRayCapture`: through its pointer over its view,
  else the middle of its view). The authority solves the aim from that tick's
  input against its colliders (`WorldPopulation.AimField`), and the seat's view
  solves it every frame along its live aim against its presented surfaces: one
  fixed-point solve (`WorldAimEvaluation.Solve`), so what the seat sees is what
  a rule commits.
- **Aim facts**: `aim(<aim>, <body>, <field>)` reads a number (whether it hits,
  lands or can place; the landing's position, yaw and scale; the aimed
  placement's yaw and scale; the current and reference placements' frames), and
  `aimName(<aim>, <body>, aimed|creation|mint|next|previous)` a name, which a
  text copy writes into a Text cell (`ITextOperand`).
- **Aim edits**: `aimPlace`, `aimRemove` and `aimMove` write placement rows as
  the body's own edit, under the principal that drives it, so its grants admit
  them and its own `world.undo` takes them back. Each is prepared with the
  firing's other document rows and refuses, rewinding the firing, when the aim
  names nothing or the document would not validate.
- **Marks** (`marks`, `WorldMarks`): the lattice, cursor ring, mark ring and
  ghost a seat's view draws for its own body while a row holds, each member a
  literal or a `state.<row>.$body` binding.
- **Every-group entries** (`WorldBindingEveryGroup`): a resting row of group
  `*` puts its entries beneath every group's resting page. A local entry takes
  precedence when it uses the same id or source.
- **Page label templates** (`WorldSeatLabels`): a page label may carry
  `{state.<row>.$body}` placeholders, read for the seat; the build page's label
  reads what the seat holds, its pitch, whether it snaps and its current
  placement.

The build page shows on the world's own bar in the resting page's place, while
the seat's `building` cell selects the `build` group (`{state:building, 1,
build}`). The page replaces the play page, so the movement keys nudge instead of
walking. A seat whose principal may not mutate placements still builds; its
ghost takes the refused tint, and its edits are refused at the tick boundary.
While it builds, its camera rides the standard's `build-view` framing over its
right shoulder, so the aim through the middle of its view passes beside its
body. The standard starts a building seat with its grid shown and snapping on.

| Channel | Build page | What its rule does |
|---|---|---|
| `build` | Build | Builds, or stops building. |
| `editGrid`, `editGridMode` | G, North; H | Shows or hides the grid; steps where it draws: on every surface, on a plane following the aimed surface, on a fixed plane. |
| `editGridFiner`, `editGridCoarser` | `-`, `=` | Halves or doubles the pitch, within 1/16 m and 64 m. |
| `editSnap`, `editSnapFree` | N, West; Left Alt, left stick press (held) | Snaps on or off; snaps the other way while held. |
| `editSnapReference` | C | Aligns the grid to the current placement's own lattice and faces, drawn orange; again to stop. |
| `editHoldNext`, `editHoldPrevious` | X, East; V | Steps through the creations the world places. |
| `editPick` | B | Holds the aimed placement's creation as it stands. |
| `editPlace` | Enter, South | Puts down what the seat holds where its ghost stands (holding nothing, a copy of its current placement); it becomes the current placement. |
| `editRemove`, `editTake` | Backspace, Start; T | Removes the aimed placement; take also holds it, so placing it again moves it. |
| `editSelect` | Tab | Makes the aimed placement the current one. |
| `editNudge*` | WASD, R, F, d-pad | Moves the current placement by whole grid steps, along the reference's axes while aligned. |
| `editTurnLeft`, `editTurnRight` | Q, E, shoulders | Turns what the seat holds, else its current placement, by whole angle steps. |
| `editScaleDown`, `editScaleUp` | K, L | Scales what the seat holds, else its current placement about its base, by whole grid steps. |
| `world.undo`, `world.redo` (commands) | Z, Y, right stick press (undo) | Takes back the seat's last edit, or puts it back. |
| `world.history.drag` (command) | Left mouse button | Held over the scrubber row, seeks to the tick under the pointer. |

A console or script presses a channel for a seat's body with `body.press
<channel>`. The editing rules (place, remove, take, nudge, turn, scale) land at
most `buildEditsPerTick` seats' presses of one kind a tick; a press past them
waits for the next tick, so many builders spread their edits.

While `world.history` is on, the view of a seat whose page binds the scrub draws the history's window
as a scrubber row along its lower edge. The bar is the window, each keyframe is
a tick on it, each kept branch is a fork raised above it, and the cursor is
labelled with its tick; `world.history row` echoes the same facts. The history
forms run under the seat's own principal and need `control` over the `history`
grant subject, which every seat holds through its seeded `control all` until it
is revoked (`world.grant control history seat2` grants it alone). `world.history
on` itself, `switch`, `save`, `diff` and the other forms stay the operator's;
the [state reference](../../docs/reference/state/worlds.md#travel-through-recorded-time)
lists them.

An aim's rest lands on the first surface the aim meets, or four metres ahead
when it meets none. While it snaps, the position snaps to the lattice, or to the
reference placement's own lattice, faces, flush and centre; on a surface facing
up while it rests on surfaces, the snapped column drops back onto that surface,
so a placement stands on a platform or a ramp rather than at a lattice height.
When the aim meets a wall or the side of another placement, the landing steps
out along that surface's normal until the creation's material stands clear (by
whole lattice steps while snapping, exactly touching while not), then drops
onto what stands beneath it; aiming at the side of the last placement puts the
next one beside it. The material is the boxes the validator judges overlap by
(`WorldSocketMount.AddMaterial`). What a placement stands like (its yaw, scale
and solidity) is the placement the rest names `like`, else its `current` one
when that shows the same creation, else the creation's first placement. A row
an aim writes takes its values to the nearest ten-thousandth, so a saved row
reads as authored.

The placement an aim meets is the one whose analytic static solid its surface
is (`WorldColliderSet.TrySurfaceAlong` on the authority; the presentation field's
instance part keys in a view, `WorldQueryField.PlacementAt`), so a creation of
any shape is found by its own surface. A moving solid, and a placement whose
creation has no contact, name none.

A seat's marks follow the first `marks` row that holds for its body: the lattice
on every surface, on a plane following its aim's surface, or on a fixed plane,
with the reference's lattice drawn about it in the reference look; the cursor
where the aim's creation would rest, sized to it, else about the placement it
meets; the mark ring about a named placement; and the ghost, one rigid copy of
the creation in the seat's presentation, which no other view sees. The
engine's look is neutral (white lines at half cover, every line alike, no mark
ring, an untinted opaque ghost); the standard authors blue lines, an orange
reference lattice, a heavier line every fourth, a white cursor, a yellow
selection ring and a solid blue-washed ghost. The composite draws the lattice
and rings per output pixel over the finished picture, so they stay one width at
any render scale and hold still under the temporal resolve. A seat that holds
its view still marches no ray: the pointer remembers each seat's latest casts
through a published static field (`WorldEditorPointer`), and a field is
replaced, never changed, when the world changes.

Building follows the seat. A seat's cells, its aim and its edits belong to the
world its body is in; after it crosses into a nested world, it builds there with
that world's rules. A seat that sees a nested world across an adjacency, drawn in
this world's frame, sees its lattice drawn in that world's frame
(`GridOverlayState.WorldOrigin` and `WorldFrame`), and no ring or ghost.

The construction tool's `build.*` verbs edit from the console's side. Their edits
to one placement run one at a time (`WorldEditorEditQueue`). Each is based
on the latest value submitted or queued for it, not on the document as it last
arrived, which trails every edit still in flight. An edit is checked (finite
position and yaw, positive scale) and composed under the principal that issued
it before it queues, so a refused edit never enters the queue and a queued edit
goes out as its own issuer's. Edits made faster than the world answers queue
behind the one in flight: a newer edit from the same principal supersedes the
last queued one, and another principal's queues after it. Holding a nudge key
therefore moves the placement once per press. When the world refuses an edit,
or its link fails to take it, every edit queued on it is dropped and the
placement rolls back to the value the world last confirmed, with a
`rolled back to` line naming it. A new placement's id is never one an edit in
flight or queued holds. Reading the base from the world's newest known state (the
newest document any endpoint reaching that world has delivered, so a seat whose
endpoint lags never overwrites another's confirmed edit), composing the edit on it,
admitting it and sending it happen as one step, so no verdict, delivery or
retirement lands in between.

Every verdict and every delivered document carries the world's document version
(`WorldDocumentVersion`), so a confirmed value is held until a delivered document
at or past its verdict arrives, and released to that document whatever it shows:
a late document never moves the placement back, and an undo is simply a newer
document. The queue belongs to one activation of one world: seats that reach it
through different endpoints share its order, and each edit goes out through its
own seat's endpoint. When an endpoint closes, or starts delivering another world
(a crossing onward), the edits that go out through it, with every edit queued
behind them, are abandoned with an `abandoned` line naming each; a closed
endpoint refuses anything sent through it afterwards (`world.endpoint.retired`).
When an instance stops or is reaped, its server answers every submission still
pending, from any submitter, with `world.authority.stopped`, so an edit in
flight there rolls back by name. The queue keeps nothing once its last endpoint
is gone. Every edit carries the activation of the world whose document its base
came from, and a world refuses one composed on another's
(`world.mutation.activation-mismatch`), so an edit sent while a traveler's link
has already moved on to the next world rolls back instead of landing there. The
row doors that read a row before writing it (`world.row.add`, `.remove`, the
literal `.set`, `.step`) and `creation.sculpt` carry it too.

The lattice and rings ride each view's pass block (`SdfViewSnapshot.Grid`), so
one seat can build while another plays. The editor plan
holds the work that follows.

## Shader pipelines

A `views.graphs` row (a `graph "name" { … }` block inside `views` in `.puck`)
names an instance of a
[frame graph](../../docs/reference/shaders.md#frame-graphs) and its source: a
`puck.render.graph.v1` graph document, a one-off HLSL shader read as a
one-pass graph, or a shader package directory written by
`puck shaders pipeline --output`, which loads from its precompiled binaries with its
source tree gone and no compiler on the machine. A document or shader source
loads the package `puck assemble worlds` stored for it in `packages/` beside the
booted document when one matches, which is every source a compiled package's
worlds name, and otherwise
compiles in the background, which needs `dxc`; without `dxc` it is refused by
`SHADERPKG_ABSENT` (see
[the build's package store](../../docs/reference/shaders.md#the-builds-package-store)).
Every pass is HLSL; it reads its
time, pointer, camera and config from the generated frame block the
[shader reference](../../docs/reference/shaders.md#frame-values-extent-and-ports)
describes. A relative
source resolves against the CURRENTLY LOADED document's own directory, on
both the server's override gate and the rendering host: a `world.load` of a
document from another directory moves that directory for every row the
loaded document names, the same directory a live `pipeline.commit` binds
against from that point on. A silo-hosted world has no local document file
(its definition arrives from cloud storage), so a relative source there
resolves against the executable's own directory instead. A row may instead
name an engine `package` producer, such as `sdf.world`, in place of a source.
A layout slot shows the instance by naming it with `instance`; it can instead
select a `camera`, but cannot select both. The root graph places each pane
over the world at its slot's rect, renders it at the slot's size, and feeds it
the slot's pointer; a pane the active layout does not show is not rendered,
and a layout change places panes one frame later. A pane or split-screen view
under the pointer is outlined in the accent hue, and `world.view.panes`
reports it as `hovered=`
([pointing at a displayed source](../../docs/reference/commands.md#pointing-at-a-displayed-source)).
The row's optional camera supplies shader camera inputs, and `timeScale` seeds its presentation clock.
A row also takes a refresh divisor or rate and inputs bound to other rows'
outputs, with `views.graphBudget` as the scheduler's pass-pixel ceiling and
the bound parameters' byte ceilings, and
`world.budget` prices each row by planning its source and each bound parameter
in bytes per tick and per frame, then reads back what the
render graph runtime scheduled for every instance in its latest frame: rendered
or not, its extent, frame divisor, passes and pass-pixels, and the passes,
dispatches and draws its newest completed submission counted. `views.shaderToolchain`
optionally selects the directory holding `dxc`. `pipeline.sentinels <name> on`
writes each frame-block word's echo sentinel in place of the frame values and
config, which an [echo pass](../../docs/reference/shaders.md#pass-interfaces)
reads back. The `pipeline.*` verbs address `views.graphs` rows by name.

Start the three-pass feedback example from the repository root:

```powershell
dotnet run --project src/Puck.World -c Release -- --world src/Puck.World/Assets/worlds/pipeline.puck --state-dir artifacts/pipeline/state
```

The ink simulation feeds a color pass and a fullscreen finish. Drag the pointer
to draw. From the console:

```text
pipeline.status
pipeline.watch ink on
pipeline.inspect ink
pipeline.set ink simulation {"decay":0.995}
pipeline.set ink visualize {"exposure":1.4}
pipeline.time ink pause
pipeline.step ink
pipeline.output ink simulation
pipeline.capture ink artifacts/pipeline/simulation.png
pipeline.output ink image
pipeline.reset ink
pipeline.time ink resume
```

Edit [the simulation shader](../../tests/Shared/Pipelines/ink/ink-simulation.hlsl) while it runs.
Compilation happens in the background. A typo reports a source diagnostic and
keeps the complete last successful pipeline running. Saving a correction
installs a new candidate at a frame boundary. `pipeline.reload ink` requests
compilation explicitly. A step advances time by 1/60 second and leaves the
instance paused; reset clears feedback and time. `pipeline.inspect` shows the
GPU work of the newest completed submission, then the ordered passes, resource
lifetimes, resolved image sizes and allocation bytes. Its first line ends with
`work submission=S revision=R`, or `work unavailable` when nothing has completed
since the last install, resize or reset. Each pass then has its own line,
`work <pass> executed: dispatches=… draws=… barriers.image=… …`, followed by
`work outside: …` for the finalizing work and `work lifetime: …` for the
instance's counters, including the GPU objects it has created.
`pipeline.status` repeats each instance's `work lifetime` line. The counts are
the calls each pass records, so they are the same on both backends and never a
measure of time. The first line also carries the instance's memory, in bytes:
`owned=` (everything it holds, graphs still retiring included), `steady=` (the
installed graph), `peak=` (what a reload of it would reach) and `budget=`.
`pipeline.budget <name> <bytes>` caps an instance's
[memory budget](../../docs/reference/shaders.md#memory-budget) below the
device's, and `pipeline.budget <name> device` removes the cap. A reload whose
peak does not fit is refused with `SHADERPIPE_BUDGET`, and the installed graph
keeps running; the replacement of a graph that can no longer render is refused
only by a cap.
`gpu.faults arm <kind> [<n>]` makes the device fail the nth creation of a kind
from now, or the next one, before the call reaches the device, so a reload can
be refused partway through its allocation on real hardware. The kinds are
`pipeline`, `buffer`, `image`, `render-pass`, `framebuffer`, `shader-module`,
`command-pool`, `bindings-pool` and `timestamp-pool`. The refusal is `GPU_CREATION_FAULT`, naming
the kind and the creation's number; the node releases what the candidate
created and the installed graph keeps running. A fault fires once.
`gpu.faults lose [<n>]` loses the device on the nth frame from now, or the next
one, on a healthy GPU; the host recovers through its
[device-loss policy](../../docs/reference/hosting.md), and a capture armed at
the loss is refused as `[capture] refused <path>: <reason>`.
`gpu.faults remove [<n>]` removes the device for real on that frame where the
backend can (Direct3D 12's `ID3D12Device5::RemoveDevice`), so the frame's own
calls fail as a removed device's do and the host recovers after the backend
writes its `[d3d12-dred]` removal record
([Direct3D 12](../../docs/rendering/directx.md#device-removal-record)); a
Vulkan device cannot be removed, so there it loses the device as `lose` does
and the loss says why.
`gpu.faults disarm` clears every fault, the armed loss and every count, and
`gpu.faults list` prints `armed=<kind>:<n>,…,lose:<n>` (`remove:<n>` for an
armed removal, or `armed=none`), one
`<kind>=<count>` field per kind, the creations since the last disarm, and
`frames=<count>`, the frames counted since then. Only the operator's console
runs it; a seat, binding, schedule step or world document cannot.
`gpu.capture <path> [<frames>]` captures the next 1 to 16 frames with the GPU
capture tool the boot loaded (`--capture-tool pix|renderdoc`): PIX writes one
`.wpix` holding them all, RenderDoc one `.rdc` a frame (`<path>_capture.rdc`, then `<path>_capture_2.rdc` and on), and each
written file is narrated on stderr as `[gpu.capture] <tool> wrote <file>`. A bare
`gpu.capture` describes the tool and what is armed; with no tool loaded it
refuses. A crossing lands on the same tick on every run of one document and
input, so `world.wait` positions a capture on it.
`pipeline.capture` queues a PNG of the selected output, including while paused.
The completion report says when the file has been written.

`pipeline.set`, `pipeline.output` and `pipeline.time … scale` preview values
for this session only. `pipeline.set` merges field by field: each field it
names replaces that field, and `null` returns the field to the source's
default. `pipeline.overrides <name>` shows every overridden field's committed
value beside its preview, then the time scale and output the same way. It also
shows the row revision the preview is based on and the source identity of the
installed graph. `pipeline.commit <name>` writes the preview into the
instance's `views.graphs` row as `overrides`, `timeScale` and `output`, and
`world.save` then writes the document:

```text
pipeline.set ink visualize {"exposure":0.5}
pipeline.overrides ink
pipeline.commit ink
world.save
```

The commit refuses, naming the reason, when another edit moved the row since
the preview began, or when the source changed after its graph installed (let
the edit install and preview again). Moving the row discards the preview and
shows the committed values. The shared pipeline file keeps its defaults, so
another instance of the same source keeps its own values. Booting a document,
`world.load` and `world.reload` bind every row's committed overrides against
its source too, and refuse a value the source's config schema refuses by name,
so a saved document never carries a value that would only be reported once a
graph installs. The
[shader reference](../../docs/reference/shaders.md#per-instance-overrides)
states the contract.

A row naming a package reads the same way:

```text
puck shaders pipeline tests/Shared/Pipelines/ink/ink.graph.json --output artifacts/packages/ink
pipeline.load ink ../../../../artifacts/packages/ink
pipeline.wait ink installed
```

A package refusal fails the instance's compilation with its code, such as
`[pipeline: ink [SHADERPKG_FILE_PIN] …]`, and the last good graph keeps running.
See [naming a package from a World](../../docs/reference/shaders.md#naming-a-package-from-a-world).

A script waits for a pipeline the way a person watches `pipeline.status`, but
with a deadline. `pipeline.wait <name> <phase> [seconds]` holds only the issuing
session until the phase is reached or the deadline passes. The deadline is in
presentation time, defaults to 30 seconds, and may be at most 600. It bounds
liveness and is never a measurement. The phases are:

- `compiled`: the latest requested compilation has completed.
- `installed`: that compilation's candidate is the installed, allocated graph.
- `submitted <frames>`: the installed graph has submitted that many frames
  since its last reset.
- `counted <submissions>`: the work counts of that many submissions since the
  last reset (or since boot, if it was never reset) have completed, so
  `pipeline.inspect` shows them.
- `captured`: the latest `pipeline.capture` has been written or has failed.
- `resized <width> <height>`: the host has asked the instance for that output
  extent, because the layout slot showing it changed size, and the instance has
  installed its graph at that extent.

A candidate's shader modules and pipelines are built off the frame thread, and
the instance keeps presenting its installed graph until they are ready; the
candidate installs at the first frame after. A reload, an edit of the row and a
resize replace the graph and are not steps, so a paused instance (paused, or at
time scale zero) builds and installs them too and reaches `installed` and
`resized` without a step. The install renders nothing and leaves `submitted`
where it was. The instance keeps showing its last image, and paused captures
read it, until a step, a resume or a reset renders through the new graph. A step
taken while a replacement still builds waits for it, then renders once through
it. An output selected on a graph installed while paused is published with that
graph's first frame. When two edits arrive before the first has installed, the
first is dropped and the runtime says so on stderr:
`[pipeline: <name> superseded: compilation]` while it was still compiling, or
`superseded: compiled candidate` when its compiled candidate was still queued or
building. An edit that has already installed is simply replaced by the next one,
with no line, so whether a quick second edit reports the first as superseded
depends on compile and build timing, paused or not. After `pipeline.reset` on a paused instance,
exactly one initialization frame renders, so `submitted 1` and `counted 1`
are that frame. That frame never uses up a step: a step issued right after the
reset renders one frame beyond it, so it is submission 2.
Exactly one outcome follows on stderr:
`[pipeline: <name> wait <phase> reached]`, `… failed: <why>`,
`… unsupported: <why>`, or `… timed out after <seconds>s: <state>`. A load
refused because a shader tool is absent reports `[pipeline: <name> unsupported:
…]`. The quarantined `pipeline-*` canaries under `experimental/tests/Puck.World.Canaries`
describe these phases offscreen on both backends, a shape `puck test` no longer runs.

`pipeline.load <name> <source> [camera]` authors a row through normal world
validation. The rendered host creates it only after the mutation is accepted.
To replace the example's existing slot with another source, run
`pipeline.load ink <source>`; it replaces that instance's source through the
same background compilation path. Return with
`pipeline.load ink ../pipelines/ink.graph.json`.

Loading a new row does not change the active layout: name it as a layout
slot's `instance`. The [shader reference](../../docs/reference/shaders.md#shader-pipelines-and-live-development)
owns the graph document and pass contracts.

## The console

The console is the control plane: process stdin in, results on stdout,
refusals and server narration on stderr, all mirrored onto the in-game panel
(the terminal's `ConsoleTape` in `Puck.Hosting`, drawn by `Puck.Overlays`'
console-panel writer). Every capability is a verb. **Type `help` for the
live, self-documenting verb list**—it is generated from the registered
commands, so this README does not catalog verbs. `help <prefix>` keeps the
verbs whose names start with the prefix (`help world.state`), and
`help --names` lists the names alone.

Each local seat has its own text session, editor, history, tape, and allowed
command surface. Backtick is a terminal-owned, always-active binding rather
than a world-page row; it yields only to a page that binds it, as an engaged
terminal's console does. Seated `console [on|off]` invocations affect their own
seat; stdin uses `console [on|off] <player>` and must name the target. Until
there is a separate operator panel, stdin exchanges and deferred edit echoes
live on their own operator tape and are mirrored onto the displayed seat-one
tape.

Facts a script needs:

- **Routing.** A verb is either `Immediate` (answered from current state,
  never entering the simulation) or `Simulation`-routed (applied on the fixed
  tick). The stdin drain barrier holds a following `Immediate` read until the
  pending simulation traffic applies, so a scripted write-then-read pair
  (`world.row.set` then `world.status`, `player.bind` then
  `player.bindings`) needs no polling. `WorldConsoleWaitGate.cs` and
  `world.wait` are the explicit waits. Each keyword form (`ready`, `bakes`,
  `residency`, `captures`, `iteration`) takes optional seconds (1–3600).
  Omit seconds to hold until the condition is met. An optional operation
  deadline (`timeoutMs` on the local Operator) bounds the whole script. `world.wait ready` waits for
  the rendering engine instead of a tick count: it holds the session until
  the world's SDF residency has built its tables (its pipeline set installed
  and its first frame captured), the render graph's root has rendered over
  a completed view, the GPU has completed a frame of every instance that has
  rendered and the root has produced one more frame, so a pick or counted pass
  read after it waits on no cold device and a few ticks after it are a few
  frames (offscreen, every tick is a frame of its own), or
  the deadline passes, and reports which on standard error. A script that
  reads rendered work (`world.counters gpu`) waits on it, since a cold driver
  cache can hold the first frame back for many ticks. `world.wait bakes`
  holds until every residency the presentation renders (the world's
  own, each session view's, routed scene's and infinity layer's) has baked every
  group of the program it last drew, and reports
  `[bakes: settled at tick T, world.wait released]`, or on the deadline the
  residencies still baking. A World that renders prints the same facts on its
  own (`WorldReadinessAnnouncer`): `[engine: ready at tick T]` once, when the
  engine first reads ready, and `[bakes: settled at tick T]` at the boot's
  settle and again at every later settle that follows bake work (a group begun
  to bake or load, a tier's replacement included), by the predicate `world.wait bakes` waits on. Detail moving
  between tiers the library already holds can flip that predicate without
  baking anything, and prints no line. Only a wait's answer carries
  `world.wait released`. `world.wait captures` holds until every capture `world.screenshot` armed on the render
  graph's root has written its file or been refused, and reports
  `[captures: settled at tick T]` on standard error. A script that takes one
  capture after another waits on it between them, since `world.screenshot`
  refuses while a capture is still pending and frames can trail ticks on a busy
  machine. Over an operator attachment every form answers when its hold ends,
  not as it arms, and a wait the operation's deadline cannot cover is refused;
  a call that stops waiting sooner answers pending and the hold keeps its place
  ([`Puck.Mcp`](../Puck.Mcp/README.md#waiting-for-an-operation)).
- **Timing.** The console drains before every fixed step. A piped script's
  lines up to its first `world.wait` run before the first tick, and the line
  after a `world.wait` that releases at tick R runs before tick R+1;
  `world.wait until <tick>` releases at an absolute tick, and `world.at <tick>
  <line>` pins a line to one whatever ingress armed it. The
  [commands reference](../../docs/reference/commands.md#who-can-dispatch-a-command)
  owns this contract. End a script with `quit` to stop the World when the script
  ends; `--exit-after-seconds` stops it after a wall-clock time instead.
- **Ordering.** Within one stdin batch, submissions apply in FIFO order
  across kinds—a grant before a command is visible to that command. The
  contract and its battery are in
  [`Puck.World.Server`'s README](../Puck.World.Server/README.md).
- **Acks.** `wire.ack quiet` drops success acknowledgements of the
  side-effecting wire verbs (flood-friendly); errors and query answers always
  echo.
- **Refusals are loud and named.** A denied write prints a
  `[world.grant denied: …]`-shaped line and drops; `world.why` and
  `world.refusals` are the read-backs.
- **Aiming the view.** `view.override camera` has an operator camera that
  frames the world whatever a seat's look sensitivity is, which is a player
  input setting and not an operator lever (the engine default is zero, so
  `player.look` and a look stick turn nothing until a world authors
  `seatDefaults.seatCameraFeel`, which the standard's `cameraResponse()` in
  `worlds/standard/camera.puck` does, at a stick rate of 3.5 radians a second; `world.row.set playerDefaults.seatLook`
  edits it live).
  `pose <x> <y> <z> <yaw> <pitch> [<fov>]` sets an absolute eye and heading,
  `look <x> <y> <z> <tx> <ty> <tz> [<fov>]` an eye facing a point, and
  `orbit <tx> <ty> <tz> <distance> <yaw> <pitch> [<fov>]` an eye behind a point.
  `turn <dYaw> <dPitch>`, `swing <dYaw> <dPitch> [<dDistance>]` (about the
  pivot, `distance` metres ahead of the eye), `move <dRight> <dUp> <dForward>`
  and `fov <degrees>` change the pose already set. Angles are degrees, yaw 0
  faces -Z and positive turns left (180 faces +Z), pitch positive looks up. The
  pose replaces every window slot, seat slots included, and each call echoes the
  absolute pose it set (`[view.override: camera operator eye=(…) yaw= pitch=
  fov= distance= forward=(…) pivot=(…)]`); `world.view.state` repeats it as
  `camera=operator …`, headless included. `view.override camera auto` (or a
  named camera) restores the layout's own views. It is session presentation: it
  never enters the document or the journal.
- **Inspecting part of a creation.** `view.isolate <prototype> <shape-name>...`
  renders only the named shapes of a prototype and every shape parented beneath
  them, wherever the world renders it, and hides the rest of that creation: no
  mesh, no shadow, and the paints and volumes riding hidden shapes go too. A
  name ending in `*` is a prefix. Hidden parents still pose and animate the
  kept shapes, so `view.isolate default-mech thigh-left thigh-right` shows both
  legs walking as they do on the whole suit. It echoes `[view.isolate: <prototype>
  kept=<n> hidden=<n> names=<names>]`, refuses an unknown prototype or a name
  matching no shape by name, and `view.isolate off` restores the whole
  creation; `view.isolate` alone echoes the live isolation. It is session
  presentation, like the operator camera.
- **Each shape's law.** `creation.shape <prototype> [<shape-name>...]` reads
  every shape of a creation (or the named ones) off its own lowering: what the
  renderer emits for it alone (`lowered=Scale(0.2,0.5,0.4)·Capsule`), whether
  that field is `exact`, a `bound` with its certified gain (the field is at least
  `gain` times the distance, so `|grad d|` lies in `[gain, 1]`: a non-uniform
  `Scale` the primitive has no native spelling for, or the superellipsoid gauge
  an ellipsoid lowers to) or `uncertified` (a warp, field op, path or sweep),
  the `step` a warp or blend clamps the march to, whether the fixed-point
  evaluator interprets it (`cpu=`), and what deterministic contact makes of it
  on a solid placement (`contact=admitted`, with the instructions it drops, or
  `omitted`/`refused` and why). A summary line counts each verdict. It reads the
  document only, so it answers headless; `puck creation shape` is its offline
  twin.
- **Slicing the field.** `world.slice <x|y|z> <offset> <u> <v> <half> <path.png>`
  or `world.slice <placement> <x|y|z> <path.png> [offset <m>]`, then optional
  `bands <m>` and `res <n>`, cuts the World's field on an axis-aligned plane and
  writes the distance diagnostic to a PNG: on the left the distance (warm
  outside, cool inside, a thin line every band, a white surface line), on the
  right `|grad d|` (white within 2% of one, blue below, red above, the surface
  black). Bands that bunch or spread, and blue or red on the right, show a field
  that is not the distance. `(u, v)` is `(Z, Y)` on an x cut, `(X, Z)` on a y cut
  and `(X, Y)` on a z cut; the placement form centres on the placement's
  authored position over 1.25 times its creation's reach. The mesh bake's
  sampler, the one field walk, reads the residency's program at every sample
  with its gradient, in the bake's background GPU work and before any pending
  group; outside an instance's influence sphere it answers the sphere's bound.
  Where the answered field stops rising away from the surface (at least 2% of
  the outside samples rise slower than a tenth of a metre a metre), the samples
  from that ceiling up are clipped: painted dull magenta on both panels and left
  out of the statistics. The verb echoes the armed slice; the file and the
  statistics land on stderr as `[world.slice] … d=[min,max] inside= clipped=
  from d= world= |grad d| min= mean= max= off= near-surface(|d|<=…) … -> <path>`
  (`world=` is the share the unowned segments answered, `near-surface` the
  samples within three pixels of the surface), and `world.wait bakes <seconds>`
  holds a script until then. It needs a renderer (windowed or offscreen).
  `world.slice` takes a caller's path, so it is Unbindable; `world.slice.save
  <placement|near> <x|y|z> [offset <m>] [bands <m>] [res <n>]` is its
  Bindable twin, the placement form writing
  `<package>/slices/<placement>-<axis>.png` beside the booted document, where
  `near` names the placement of the spawn point nearest the calling seat's body
  (the debug world's `gallery.slice` calls it).
- Row-valued mutation verbs take one inline-JSON argument in the exact wire
  shape of the document section; a malformed row echoes its error and mutates
  nothing. These verbs are Simulation-routed, so the line is not parsed at
  submit: the row's own error echoes when its tick applies, and a line whose
  SHAPE the parser refuses is a deferred refusal, counted into `wire.errors` at
  that tick rather than answered by the submitting call.

## What lives here

- `Program.cs`—the composition root: resolves the world, the host settings
  and the command-line options BEFORE any registration, then hands them to
  `WorldBootComposition.AddWorldBoot` as a `WorldBootInputs`, which registers
  them, calls `AddWorldAuthoritativeCore` always, and adds the shape's host;
  `WorldPostBuildWiring.Install` wires the affordance vocabulary, RE-VALIDATES
  the boot document's binding vocabulary now that the registry is real (the
  FIRST validation, at `WorldDefinitionLoader.TryResolve` above, ran before
  the registry existed, so its command half was a documented no-op in EVERY
  boot shape—see `WorldPostBuildWiring.Install`'s remarks), the session-lever
  sink, and the server's echo/cue taps once, after the container builds, in
  EITHER shape. A refused re-validation prints its reason and fails the boot
  (`Install` returns `false`) before `Program.cs` ever calls `IHost.RunAsync`.
- `WorldBootComposition.cs`—the boot's composition (above): everything
  server-safe (profiles, roster, server, grants, addons, replay tape, the
  console's tick barrier, `WorldMachineHost` and `WorldScreenBinder`—the
  machine host is core state that boots and steps in every shape, and the
  binder is CORE too, since `world.faces`/`body.engage` read its bound/
  unbound state even headless—every server-safe command module including
  `ScreenCommandModule`, and the camera control application (the `player.mode`
  and `player.camera` verbs)—for command-vocabulary parity: a world's binding document commits
  that vocabulary in every boot shape, and the validator checks it against what
  the shape registers) vs. everything genuinely presentation-only (the GPU host,
  render root, overlays, the audio device, gamepads). `WorldUiCommandModule`
  and `WorldWheelCommandModule` are CORE-registered too but resolve their one
  presentation dependency as OPTIONAL and refuse BY NAME at use headless.
- The windowed and headless host blocks are OS-branched calls into the
  launcher/platform family rather than a single consolidated host file:
  `WorldBootComposition.AddWorldPresentation` calls
  `Puck.Launcher.Windows.AddWindowsHostedPresentation`/
  `Puck.Launcher.Linux.AddLinuxHostedPresentation` (windowing, allocator, the
  selected backend) around its own `AddLauncherTerminal`/`AddBackendSwitcher`
  calls; `AddWorldBoot`'s headless branch calls
  `Puck.Launcher.AddLauncherHeadlessTerminal` plus, on Windows, a standalone
  `Puck.Platform.Windows.AddWindowsPrecisionWaiter`. The two boot shapes are
  never composed together.
- `WorldSimulation.cs`—the one `IFixedStepSimulation` shell over `WorldHostStep`.
  Composition supplies a post-step: every shape synchronizes seat bindings and
  publishes seat context, so a seated seat switches pages headless too; headless
  and offscreen then update logical wheel state.
- `WorldHostStep.cs`—the one fixed step every boot shape runs, in one order:
  decide whether boot is due, submit its seats' intents, drain the host's
  pending transfers, step boot through the instance host's step thread
  (`Puck.World.Server.WorldInstanceHost.TryStepAuthority`, not in this
  project: the pump prepares the tick, the step thread advances it and closes
  the replay tape's group, and the pump waits and then publishes it to the
  console wait gate, the capture scheduler and the tick script)—or, while boot
  is paused,
  drain an administrative mutation and release a stalled `world.wait`; step
  every other instance; run the shell's post-step; finish the seat intents.
  It counts the host work a `world.wait` is clocked by. The frame reads
  `WorldClient.Tick` and `EngineTick` from delivered snapshots, with the same
  arrival-time interpolation as session views. `Puck.Launcher.HostLoop` drives
  the one `FixedStepPump` for every boot shape and for windowed lockstep.
- `WorldInstanceHost.cs` / `WorldInstance.cs` (in `Puck.World.Server`)—the
  process's running world instances. The boot world is one entry (name `boot`) beside every instance
  `world.instance.start` adds; each non-boot instance holds its own
  `WorldServer`/`WorldPopulation`/`WorldOwnedWorlds` and an empty
  `WorldMachineHost`, shares no singleton with the boot world, and advances on
  its OWN authored `simulation.rateHz` (never a shared build-wide rate) inside
  the SAME `IFixedStepSimulation.Step` call (never a second pump)—a
  per-instance accumulator banks the host's master timeline (the boot world's
  own rate-derived cadence) and steps once per crossing of that instance's own
  step width. A live `world.rate pause`/`resume` lever holds/releases the
  accumulator without touching the authored rate; a rate of 0 is the durable
  stop (never divided by, the instance stays resident and readable, and a
  buffered document mutation still applies through `WorldServer.DrainAdministrative`
  rather than self-locking). The machine host being empty is why the start echo counts a
  document's machine-sourced screens: they start dark, and that has to be read
  back rather than inferred. An instance name is also the DIRECTORY SEGMENT its
  owned worlds live in, so `TryStart` refuses a name that is not one safe
  segment and independently refuses any name resolving its store outside the
  instances root. A non-boot instance now has its own local-seat table too
  (`player.join`/`leave`/`fly`/`stop`/`where`/`pose` each take a trailing
  `instance:<name>`, applying through that instance's own
  `ApplySession`/`ApplyCommand`, with `world.instance.seats` the occupancy
  read-back, per `WorldInstanceCommandModule`, and `ReapIfEmpty` retiring an
  instance whose last seat just left); only the CLIENT, the tape, and the
  socket door still address the boot instance exclusively—that remaining
  asymmetry is wiring, not kind, and `WorldInstanceHost`'s remarks carry what a
  real flattening needs.
- `*CommandModule.cs`—the console verb modules, one per family (player,
  world, population, mutation, grants, bindings, profile, screens, collision,
  looks, placements, network, refusals, audio, HUD, state,
  storage, recording, replay, views, waits, sdf, ui, instances, chat). Modules compose against
  the protocol link, so a scripted line drives the same wire a UI would.
  `WorldPopulationCommandModule.cs` (world.players/.devices/.population),
  `ScreenCommandModule.cs` (`screen.*`—the machine host is core state that
  boots and steps in every shape, so its whole verb surface is registered
  there too: `screen.insert`/`.eject` apply through the ordered domain headless exactly as windowed, and
  `screen.source <index> camera|capture|desktop|probe|view|qr` reports missing live
  image permissions, and `world.screens`, `world.nesting` and
  `world.view-refresh` read only the screen binder, so every shape answers
  them), and
  most others are server-safe (registered in `AddWorldAuthoritativeCore`,
  the fly camera application included—see above);
  `WorldRenderLeverCommandModule.cs` (the render levers: shadows, ambient
  occlusion, far field, cadence, render scale, quality and the rest) is
  composed by both the windowed and the offscreen shapes; `WorldOffscreenCommandModule.cs`
  (`world.resize`) by the offscreen shape alone; `WorldCommandModule.cs`
  (frame rate, FPS target, cameras), `WorldShaderReloadCommandModule.cs`
  (`world.shaders.reload`/`.status`), `WorldHostCommandModule.cs`, `WorldAudioCommandModule.cs`,
  `WorldRecordingCommandModule.cs`, and `WorldSdfCommandModule.cs` are
  genuinely presentation-only (unregistered headless); `WorldUiCommandModule.cs`,
  `WorldWheelCommandModule.cs`, `WorldViewCommandModule.cs`, and
  `WorldPipelineCommandModule.cs` are core-registered but refuse by name at
  use when their presentation dependency is absent. Terminal-owned `console`
  is registered in every boot shape; `player.wheel.*` are the rows a world's
  own wheel-hold page binds.
- `WorldDefinitionLoader.cs`—resolves and validates the boot world
  document; `RecordingDocumentSource.cs` does the same for
  `puck.recording.configuration.v1`.
- [`Puck.World.Client`](../Puck.World.Client/README.md)—the per-machine
  client half: seats and device intents, the snapshot-fed entity view and
  render interpolation, the fly camera application, the
  binding-authoring layer, frame composition (`WorldFramePresenter.cs`), scene
  emission (`WorldSceneEmitter.cs`), and offscreen view composition
  (`WorldViewComposer.cs`)—the three read the root's `WorldAudioDirector`
  only through `IWorldAudioFrameFeed`/`IWorldAudioCueSink`, never the concrete
  type.
- `WorldAudioDirector.cs`—derives the emitter table from the delivered
  definition with stable ids, resolves emitter poses per produced frame, and
  publishes `AudioSnapshot`s to the mixer (see
  [`Audio/README.md`](Audio/README.md)). Stays here rather than in
  `Puck.World.Client` because it imports `Puck.World.Audio` types directly;
  the composition root passes it to `Puck.World.Client` types through the two
  narrow interfaces above.
- [`Audio/`](Audio/README.md)—the deterministic mixer core, synth voices,
  and the WASAPI output device.
- `WorldScreenBinder.cs` and `ScreenCommandModule.cs`—the diegetic screens
  (below).
- `WorldRenderProbe.cs`—the probed capacity envelope live placement is
  validated against.
- `WorldRecordingCommandModule.cs`—the recording-session command surface;
  generic frame capture lives in Hosting and is driven by Launcher.
- `Assets/`—the engine's own content: the default recording. The World ships no
  world. While the current campaign runs, the one live world is the asset
  package `worlds/debug/` at the repository root (`--world worlds/debug`): its
  entry `debug.puck`, with its defaults import the gallery's `set.puck` (which
  imports the standard's `quality.puck` presets), the gallery's player module
  (`worlds/gallery/player.puck`, which seats the standard's default character),
  and the standard package's skin, controls, camera feel and shared
  binding-bar layouts (`worlds/standard/`). The prior-art debug world
  (`experimental/debug-world/`) refined its Go and Tour pages and added Places
  beside the standard Act, View and Bar rings, with `garden.puck` and
  `night.puck` as the destinations its painting wing's portals opened onto
  ([the prior-art portal demo](../../experimental/debug-world/debug.md));
  every other prior-art world named in this bullet is quarantined under
  `experimental/src/Puck.World/Assets/worlds/`.
  The quarantined island, `worlds/puck.world.json`, is a delta over
  `worlds/standard.puck` (the standards as
  state, the safety net under everything at y = -64, and its debug texture);
  its districts under `worlds/modules/` (`modules/README.md`) and the tabletop
  games under `worlds/games/`, each an imported fragment; the corner shards
  under `worlds/shards/`, each a delta importing the island as its defaults. The island
  owns the reciprocal half of the seam: `references`/`destinations` name each
  shard (`nw`/`ne`/`se`/`sw`), and four `adjacencies` rows (`north`/`east`/
  `south`/`west`) site the invisible ownership boundary at the island's own
  ground edge beyond the dive/kart/jump/studio lobes. A shard's own mutual
  ring to its two neighbours scales its edge/spawn/ground geometry uniformly
  from the ring's authored numbers, keeping every derived-corner diamond
  closed against the island's own (much larger) edge placement; each shard
  also drops the one imported-module navigation domain and camera its
  wholesale `placements` replacement leaves dangling. See
  `src/Puck.World.Schema/README.md`, "Document composition"), the default recording document
  (`recordings/`), two shipped
  WASM addons (`addons/`: `default`, `hudbuilder`; no shipped world mounts
  either), and an example `puck.sdf.v1` document (`sdf/`).

## Cartridge authoring

Players create and edit CGB/AGB ROM source directly in the console with the
`forge.*` commands. Source is a `puck.cartridge.v1` document: tiles, palettes,
maps, variables, sprites and ordered input rules. `forge.save` persists the
source, `forge.export` writes native ROM bytes, and `forge.play` saves canonical
source and submits its path through the normal authoritative insertion. The
machine's content provider preserves the source identity and exported symbols.
See the [cartridge authoring guide](../Puck.GamingBricks.Forge/README.md) for
an executable walkthrough and the explicit first-version limits.

## The world as data

Everything durable is a document field; everything live is a console verb;
there is no `PUCK_*` configuration surface for this game. The document
families, their serialization contract, and the strict-parse rules are
[`Puck.World.Schema`](../Puck.World.Schema/README.md)'s to describe. Live editing
is one mutation vocabulary—validate the whole candidate, apply at the tick
boundary, journal, `world.undo` by replay—owned by
[`Puck.World.Server`](../Puck.World.Server/README.md). `world.save` writes the
authored document, not the effective one: a section the world omits stays
omitted, a section the session left alone is written as authored, and a moved
session lever (render levers, master volume, present target, peer-source
default, magazine selector) folds only into a section the world authors. The
host's named machine declarations are written into `machines`, and every
advancing `state` row/cell settles to its live value with its projected epoch
reset to 0, so a reload resumes exactly where the save observed it instead of
reading frozen. The live document itself is never touched. A world with
`imports` saves as a delta over them. `world.status` reports the
caller's disclosed counts and parameters; whether the account is saved or
read-only, what the run withholds, source, process accounting, sleeping
count, machine faults, drift and journal length are operator-only. `world.imports` reads back the whole
import composition graph in merge order, each import with the alias
it composed under (see
[`Puck.World.Schema`](../Puck.World.Schema/README.md)'s document-composition
section).

For a `.puck` origin, `world.save` prints changed authored nodes into the source
and retains the surrounding text, including constants, comments and templates.
It recompiles and composes the result before replacing the file. A template,
compile-time `for` or module-generated row refuses by name; edit its generator
or save a JSON target that imports the source as its defaults. A live duplicate must
receive an authored id before it can be saved as source.
An explicit new `.puck` target is printed from the snapshot. A refused save
leaves the file and undo journal intact. A file of an installed release, an
import included, is never written; the refusal says where
[your own copy](../../docs/reference/world-folder-trust.md) would go.

Booting a local authority from a `.puck` source enables `world.watch` under
the console operator. `world.watch on` watches the loaded source's compile and composition inputs,
including imported documents, missing imports and source-directory listings.
After 150 ms without another change it submits ordinary `world.reload` under
the local console or seat principal that enabled it. Each poll reads every
input's file-system stamp (existence, length and last write) and re-reads only
the contents of an input whose stamp moved, or whose last write is within two
seconds of the poll, so an unchanged tree costs one stat per input. A refusal retains the
running world and reports its source diagnostic in the editor and terminal.
`world.watch off` stops future requests; an already submitted reload can finish.
Each accepted file edit joins the undo journal. `world.undo` restores the
running value and leaves the source file on disk.
After `world.load` changes the origin, the watch adopts the new dependencies
and requests one reload, covering edits made while that load was being accepted.
Grid and snap overrides and build mode survive reload. The current placement
and snap reference survive by id; a removed id is cleared.

`world.compare hold` keeps the acting seat's displayed pixels for a before-and-after
comparison. `world.compare wipe [position]`, `split` and `diff` show that hold
beside the current view. Wipe shows the held image left of a position in `0..1`
and the current image to its right; split fits each whole image into half of
the seat; diff shows their absolute RGB difference. An `Axis1D` binding to
`world.compare` controls the wipe position without taking another capture.
`world.compare off` releases the comparison's graph resources and retains its
CPU image for reuse.
A following `world.screenshot` captures the next composed display, including
when switching comparison on or off changes its render graph root.

A windowed display draws the overlay over the comparison, so the console,
cursor, toasts and inspector stay live and on top. A hold and a measurement
capture the scene beneath both, so the overlay never enters a held or measured
frame, and each is cropped by the seat viewport of the frame it captured.
A typed comparison captures the live view and reports the number of pixels
whose RGB differs by at least two byte codes, using the same measurement as
the canaries. The text session waits for that capture before its next command.
A different seat extent requires a new hold before counting differences.
Bare `world.compare` reports the latest result. Holds and controls belong to
the session and do not enter the world document or its simulation state.

The root `state` section is the one authoring inventory for every ownership
mode: `world` rows are document cells, `body` rows are ephemeral per-body
counters/timers, and `identity` rows use the durable identity seam. Body and
identity declarations compile into fixed ordinal arrays per body; actions only
reference those names and carry no nested state declarations.

Solid creation placements use the renderer's canonical shape emission under
both contact providers. `world.contacts` reports the analytic collider census
and its placement-derived share; `world.collision.status` also reports the
compact field placement-shape count, the analytic placement-collider
ceiling, and the solid field's distance grid (cell size, corner extent, baked
corners, contact band, bake hash). Each kit independently authors `bodyContact: "Overlap" | "Solid"`
(default `Overlap`). Two dynamic bodies depenetrate only when both choose
`Solid`; collision geometry, observation, targeting, and interactions do not
silently change with that choice. The deterministic sweep-and-prune
broadphase's potential, narrowphase, and resolved pair counts are included in
`world.contacts` so crowd cost and behaviour are observable on the real path.
The fixed collider vocabulary and generic contact geometry live in
`Puck.Physics`; World retains document compilation, authority, pair selection,
grounding/walkability, obstruction reporting, and body-state writes.
A walking kit's `motion.stepHeight` (default 0) is the tallest riser its body
walks up onto instead of stopping against; the standard player module's forms
default to 0.3 m (`playerForm`), so the default character walks up onto the
debug world's test-room floor, while the 1 m reference cube still stops it.
`body.motion [body]` echoes the body's effective `stepHeight=`.

A kit carrying a `rigid` facet is a passive physical entity—a billiard ball,
a bowling pin, a domino—advanced by the rigid solver instead of a
locomotion program: gravity, restitution/friction/rolling against the world,
real angular velocity, and momentum transfer against another rigid body or a
kinematic character (which contributes its own velocity but is never itself
pushed). Every contact anchor is the struck shape's own true witness point
(never a point on the conservative bounding sphere), and a grounded box or
capsule resolves over its own support manifold rather than one witness
point, so an upright piece stands on physical coefficients alone; a struck
rigid pair's own impulse can cross more than one pair-hop within the same
tick, so a rack break or a falling line of dominoes spreads immediately
rather than one body-hop per tick. `body.impulse <x> <y> <z> [body]` applies
an instantaneous world-space impulse
and wakes a resting body; `world.rigid` reads the live census (mass,
velocity, resting) and the same `quiescent` flag the `$physics:quiescent` rule
operand reads. The shipped world's `billiardsTray`/`bowlingLane`/`dominoRun`
placements are the garden's proof fixture—see the
[server reference](../Puck.World.Server/README.md#rigid-dynamics-worldbodyrigidcs-worldpopulationrigidcs)
for the mechanics and the [schema reference](../Puck.World.Schema/README.md#rigid-dynamics-worldrigidcs)
for the authored facet.

Each tabletop game—poker, dominoes, billiards, bowling, tic-tac-toe,
hex lines, the solitaires—lives in its own file under `Assets/worlds/games/`, imported bare by
`experimental/src/Puck.World/Assets/worlds/puck.world.json` (`WorldDefinition.Imports`; see the
module composition),
and every district lives under `Assets/worlds/modules/`, imported under its alias. The island restates
each game's root placement row onto the market hall's floor (`parent: marketCourt`) and each district's
`<alias>Court` row where the district stands, so a module's own rows never carry island coordinates. The
shared substrate—channels, kits, population capacity, spawn points, the island's own ground, hud/views,
and everything no module's content touches—stays in `experimental/src/Puck.World/Assets/worlds/puck.world.json` itself; `world.imports` reads the
resolved stack back. A module addresses the world through placements, never
absolute coordinates: dominoes, billiards, and bowling anchor to marker
placements of their own, so a module composes into any host that declares the
placement it names. Hex lines (`hexlines.puck`)
is a radius-4 hexagonal disk of 61 pointy-top tiles on `hexTable` with two stone
trays, its `hexLinesBoard` topology unanchored today (a `board` facet admits only
a Grid topology, so a host restating `hexTable` restates the topology's origin
beside it) and no rules yet; its cells follow one convention: cell `(Q, R)` is a
`HexagonalCoordinate` in the Eisenstein basis, its centre on the board's XZ plane
at the origin plus `cellSize · (Q − R/2, 0, R·√3/2)` (so +X is the direction-0
neighbour and `cellSize` is the centre-to-centre spacing), and cell index `i` is
`HexagonalIndex`'s ring order.

A kit carrying a `carry` facet may pick up another kit's rigid body:
`body.carry <carrier> <target>` begins it (within an authored reach and mass
ceiling, both scaling with the carrier's own live `Scale`), `body.release
[carrier]` ends it; a carried body's own rigid integration is suspended, but
its pose is not an unconditional follow—its own collider sweeps against
static geometry and every other active body every tick, so it pushes and is
blocked rather than passing through, and whatever correction that sweep
applies is handed back to the carrier too, so the carrier itself is stopped
by what it is holding. `body.release` refuses by name when the carried
body's current pose still overlaps geometry or another body. A released body
re-enters the solver with the carrier's own velocity. `body.where` echoes
`carrying=`/`carriedBy=` while the relationship holds. The garden's `walker`
kit (Wren) is the worked example—see the [server reference](../Puck.World.Server/README.md#carry-as-attachment-worldbodycarrycs-worldpopulationcarrycs).

The garden's hound witness rules read body IDs from its own `houndIdentity`
row. Its six cells correspond to the `hound` carrier's keys (90-95), and
`boneHolder` and `reporter` admit the garden's full body-index range. This
identity data belongs to the garden rather than an imported game.

Physical chess stands on the gallery's game station, whose holodeck stands the
pieces as bodies while chess is shown
([`station.puck`](../../worlds/standard/games/chess/station.puck); its
[notes](../../worlds/gallery/game-station.md) cover play, its computer opponent,
and its scenarios; Go, Sternhalma and backgammon are among its games, [`go/station.puck`](../../worlds/standard/games/go/station.puck),
[`sternhalma/station.puck`](../../worlds/standard/games/sternhalma/station.puck) and
[`backgammon/station.puck`](../../worlds/standard/games/backgammon/station.puck)),
alongside [Mancala and Reversi](../../worlds/gallery/game-station.md#mancala-and-reversi).
The boards use the tabletop primitive (see the
[schema reference](../Puck.World.Schema/README.md#discrete-boards-cards-and-turns)),
and `world.tabletop` reads the board's frame, observation, and bound rows.

The garden also carries a hidden-hand poker table, state only, no card
bodies: heads-up fixed-limit hold'em, authored in
`games/poker.puck`. A `cards` token domain (52 identities) carries
`rank` and `suit` attribute rows, each declaring a `keysOf: cards` domain so a
hidden card's value inherits its owning zone's own visibility (see below) and
an explicit `capacity: 52`, since a `keysOf` row that authors no capacity is
priced at the 4096-cell row ceiling by every transform and sweep that
addresses it. Beside them sit the
`deck`/`hand1`/`hand2`/`community` zone family, drawn through the
`cardStream` streamDraw site, and the scalars, which live in keyed rows rather
than one 128-cell slot row each: `phase` (`street`, `next`), `table` (button,
bettor, pot, acted, raises, winner, hands, dealRequest, evalPending,
boardMask, refused, leak), `house` (the tunables: smallBlind, bigBlind,
maxRaises, autoDeal; a tunable is a document field, never a constant),
`stack` and `streetBet` keyed by seat, `betAction1`/`betAction2` (one `act`
cell each: -1 idle, 0 check or call, 1 bet or raise, 2 fold; two rows only so
each seat's row-scoped `Edit` grant covers its own), a `bets` history ring
logging every accepted action as `street * 100 + seat * 10 + action`, and
`private1`/`private2` (the seat's hole mask and strength word, readable by
that seat and by whoever its `audience` row names).

`phase.street` runs 0 idle, 1 preflop, 2 flop, 3 turn, 4 river, 5 showdown,
6 collect, and exactly ONE rule writes it: `poker-transition`, declared
first, copies `phase.next` whenever the two differ. Every other rule requests
a change by writing `next` and gates on `street`, which is what lets
`world.budget`'s exclusion trie price the deal, the three street deals, and
the three collect transfers as alternatives (one writer of the pinned cell
admits the two costliest street values, never all eight transforms summed) at
the cost of one tick of latency per transition, which a turn-based table never
notices; the row is named `phase` because the trie orders pinned cells by
their `row.key` spelling and the street must lead every rule's pin set.
`poker-deal` (street 0, `table.dealRequest`, both stacks covering the big
blind) is one `transaction`: two random two-card transfers off the deck, the
button passing to the other seat, the blinds moved from the stacks into the
pot, the bettor set to the button (heads-up, the button posts the small blind
and acts first preflop), the masks and strength words zeroed, `evalPending`
raised, `next = 1`; the two audience resets are text writes after it, since a
transaction step carries no text. `poker-check-call`, `poker-raise`, and
`poker-fold` are one rule each for BOTH seats: a `compareValue` gate reads the
acting seat's pending action through the turn cell
(`table[bettor] == 1 ? betAction1[act] : betAction2[act]`) and the bettor's
own `stack`/`streetBet` cell is written through the expression key
`$expr:table[bettor]`, so there is no per-seat rule pair. A raise pays the
call plus one big blind (two on the turn and river) and is refused past
`house.maxRaises`; a call or raise the stack cannot cover is refused too.
`poker-street-complete` (both seats acted, street bets equal) clears the
street and hands the action to the non-button seat; `poker-flop`/`-turn`/
`-river` deal 3/1/1 community cards when the street and the community count
say so, each raising `evalPending`; `poker-showdown` (street 5) widens both
`audience` rows, compares the two strength words, and awards the pot (a tie
splits it, the odd chip to the button); the `poker-collect-*` rules return
every card to the deck one per tick at street 6 and `poker-hand-over` idles
the table, re-raising `dealRequest` when `house.autoDeal` is set.
`poker-discard`, declared last, clears and counts (`table.refused`) whatever
action no handler accepted this tick (out of turn, outside a betting street,
unaffordable, over the raise cap), so a pending action can never wait for a
turn it was not submitted on. `poker-card-conservation` is the authored
"every card is in exactly one zone" invariant (`table.leak`), one
`compareValue` gate summing `$reduce:count:` over the zones against the
domain row's own count.

Hand strength is derived by the rules from one word, not read from patterns:
`poker-see-hand1`/`-hand2`/`-board` (`forEach` over the zones, gated on
`evalPending`) fold each card into a 64-bit mask at bit
`16 * (suit - 1) + (rank - 1)`, four 16-bit suit lanes with ranks 2..14 at
lane bits 1..13 and lane bit 0 reserved for the ace read low, and
`poker-evaluate-1`/`-2` rank `hole | boardMask` in sixteen bindings: the four
lanes (`bitField`), their union (the ranks present), the pairwise and
triple-wise lane intersections (the ranks held twice, three times, four
times), the straight and straight-flush runs (five shifted ANDs over the
wheel-augmented word), the flush lane (`setBitCount >= 5`), then the category
and its tiebreakers. The strength word is
`category << 28 | primary << 14 | secondary`; within one category the
tiebreakers are either rank masks (integer order is lexicographic by highest
rank; the top-k of a mask is
`x ^ parallelBitDeposit((1 << (setBitCount(x) - k)) - 1, x)`) or one
highest-rank index, never mixed, so the plain integer comparison the showdown
makes IS the poker comparison. No sort, no per-rank pattern row, no scratch
copy of the hand, and a live rank on every street for the seat that may see
it. `experimental/tests/Puck.World.Games.Tests/PokerHandStrengthLawTests.cs` feeds authored
seven-card hands through the shipped rules on a real server and pins the
exact word for every category, the near-miss controls, the ordering, a full
hand to showdown (chip and card conservation, the reveal, the collection back
to a 52-card deck), and a fold with an out-of-turn discard. From the console:
`world.state.cell.set table dealRequest 1`, then
`world.state.cell.set betAction1 act 0` (or `betAction2`) as the bettor,
`world.state table`/`phase`/`stack`/`bets` to read back, and
`world.observe seat2` (see the [console
reference](../../docs/reference/commands.md)) to inspect
what one seat may see without submitting as it: before the showdown the
other seat's hand and `private` row are absent and `rank`/`suit` show fifty
placeholders. Hidden cards are placeholders through `rank`/`suit`'s own
public, `Hidden: Placeholder` visibility: each cell resolves through its
OWNING zone's own visibility (`WorldStateDisclosure.Observer.CanRead`'s
nested zones-by-domain lookup, which is *why* the `keysOf` domain cannot be
dropped from either row), `deck` is authority-only, and `hand1`/`hand2` are
each their own seat's direct, whole-row read of its own two cards (the
row's `StateVisibility` names that seat in `readers` and widens through its
`readersFrom` audience row at the showdown; see the [Schema
reference](../Puck.World.Schema/README.md#discrete-boards-cards-and-turns)),
which is why a hand never authors its own `Placeholder` policy.

The garden also carries a 4x4x4 tic-tac-toe cube, state only—the
`Box`-topology worked example the schema's own discrete-boards section names.
`tttCube` is a `Box` `state.lattices` topology (width/depth/layers all 4,
64 cells); `tttBoard` is a plain `cellsOf: tttCube` int row (0 empty, 1/2 the
two marks). A move is two console writes plus a request bump—
`world.state.cell.set tttMoveCell $value <0..63>` then
`world.state.cell.set tttMoveRequest $value 1 add`—resolved by
`ttt-place-mark` (gated on the cell naming an empty board cell and no winner
yet; `$cell:tttMoveCell:$value` is the dynamic-key indirection that turns the
authored cell index into `tttBoard`'s own write address), which places the
mark, advances `tttMoveCount`/`tttBoardVersion`, and toggles `tttActive`.
`ttt-reject-out-of-range`/`ttt-reject-illegal` resync `tttMoveApplied` without
touching the board when the request names an out-of-bounds or already-occupied
cell, so a bad request never sticks. `ttt-check-win` (gated on
`tttBoardVersion` having advanced) folds all 76 four-in-a-row lines—each a
literal 64-bit cell mask, `(occupancyMask & lineMask) == lineMask`—through
eight-line chunks into `tttWinner` (0 none, 1 X, 2 O, 3 draw at 64
moves). `world.state tttBoard`/`tttWinner` is the read-back; there is no
dedicated verb, since the generic one already answers it.

The garden's [Solitaire collection](../../experimental/src/Puck.World/Assets/worlds/games/README.md) adds Klondike
draw-one/draw-three, Spider with one/two/four suits, and FreeCell through authored
state and rules. Its guide covers table selection, card identities, pile IDs,
and the console request protocol.

World-space creation text uses the document's optional `text` catalog. Every
font row has a stable name, a path relative to the world document, a
`sha256-64/...` content pin, explicit Unicode scalar ranges, and an optional
zero-based `faceIndex` for TTC/OTC collections. `Puck.Text` loads OpenType bytes
carrying TrueType quadratic or CFF/CFF2 cubic outlines and generates the SDF atlas
in process; all
declared fonts are packed into the renderer's single glyph texture. A
`textRuns[]` row selects a font by name with `font`, or uses `defaultFont` when
it omits one. There is no absolute-path or ambient system-font fallback.
`world.text [font]` reads the active catalog. Catalog changes are definition
topology, so use `world.load`/`world.reload`; both preflight the asset path,
content pin, rasterization, packing, and every creation run's glyph coverage
before submitting the rebuild.

Creation text emits as real emboss/engrave SDF geometry on every placement
shape: a static placement stamps it into the static program, and an animated,
inhabited, or attached placement carries it through the replay stamp pool—the
run rides the registration's root transform, so lettering follows the body or
the placed root while timeline frames move the shapes. A `textRuns[]` row may
also author `maxWidth` (word wrapping with glyph breaks for oversized words), `align`
(`left`/`center`/`right` against the block's widest line), `tracking` (em), and
`lineSpacing` (a line-height multiplier). Layout is Unicode-scalar based;
complex shaping and bidirectional script handling are not yet part of the World
contract.

Dense reading text authors as a screen instead: either a `screens[]` row or a
placement's creation-face override may use `{ "$type": "text", "lines": [...],
"font": ..., "columns": ..., "rows": ..., "foreground": "#RRGGBB",
"background": "#RRGGBB" }` (either color may instead bind to a text state cell,
`state.<row>.<key>`). It renders through the engine's per-cell
glyph-decal tier off the same packed font atlas—a fixed monospace cell grid
(capped by the engine's per-screen decal cell budget), sampled at shade time
with no per-glyph geometry cost, bypassing the screen image pipeline. Signs,
plaques, and monitors belong on this tier; short sculptural lettering stays a
text run.

Federated adjacency and remote-session projection currently deliver a neighbour's
document but not its pinned font asset bytes. Those projections omit the remote
creation text until federation gains asset transport and multi-world atlas merging;
the locally loaded world's text remains fully rendered.

## The diegetic screens

The World opens physical cameras only with `--allow-camera`. Capturing a window
or a whole monitor requires `--allow-desktop-capture`. Each option gives the
whole session that access, including live edits, HUD sources and probes.
`--devices all` grants neither. At startup, a screen requesting an unavailable
permission names the option in the console and `world.status`. The
`screen.source` command reports it on demand.

Three primitives, split cleanly: a **surface** (a `WorldScreen` slab in the
document), a **source** (the signal it carries—a `WorldScreenSource`: none, a
registered image producer, a booted machine's named output, a jumbotron view of
this same world through a placeable `WorldCamera`, a probe's output, a
remote-session projection, or decal-rendered reading text), and a **route**
(whether a player may engage it, and within what radius).

### Image producers

A `producer` source names a registered image producer by id and hands it a
settings object: `{ "$type": "producer", "id": "qr", "settings": { "payload":
"…" } }`. The document model knows no producer by kind, so adding an emulator
picture unit, a capture API or a video decoder is a registration, not a schema
change. A producer registers twice, once per half:

- its document shape, a `WorldImageProducerShape` in
  `WorldImageProducerVocabulary` (`Puck.World.Schema`), which states its content
  class and transport and checks its settings wherever a document validates.
  The validator refuses an id no shape is registered under, and a settings
  member the shape does not declare, by name.
- its runtime, an `IWorldImageProducer` in `WorldImageProducers`
  (`Puck.World.Client`), which opens an `IWorldImageFeed` for each source that
  names it. A registration is refused unless its id, content class and
  transport match the shape's, and a feed that declares another producer,
  content class or transport than its registration is disposed and refused by
  name when it opens. The binder registers the shipped five (`testPattern`,
  `qr`, `color`, `camera`, `capture`); a host adds its own as
  `IWorldImageProducer` services. `color` shows one flat `#RRGGBB` colour, a
  one-pixel image a screen stretches over its face; a session screen past the
  nesting depth shows its `fallback` colour through it. The ids `machine` and `probe` are
  closed to document producers: they name the typed arms' source instances.

A source is a render-graph instance. `WorldSourceInstances` derives one
external instance for each distinct `producer`, `machine` or `probe` source the
screens show, named by its content as `source$<producer>$<digest>`, whose
package is `source.<producer id>` and which carries the source's settings (a
machine's `instance` and `output`, a probe's `id`). The digest is 16 hex
characters of the settings' canonical form (`ImageSourceSettings.Canonical`:
members sorted, numbers written by value, no settings the same as empty ones),
so equal settings share a name however they are spelled, a settings change is
a new name and a new producer, and adding, removing or reordering screens
renames no source. Screens showing equal sources read one instance, which the scheduler renders at most once a frame, at
its producer's cadence and negotiated extent, and the instance's `SourceHandle`
is its identity. `WorldImageProducers.RegisterPackages` registers one factory
per producer under its source package, which opens the instance's feed from
the instance's settings: an uploaded producer's (`testPattern`, `qr`, `color`) is an
upload, whose instance the render-graph runtime converts once a frame at most
from the region its feed writes, through the shipped conversion its format
names. Any other producer's instance (`camera`, `capture`, a host's imported
producer) renders through an external producer that owns the feed, publishes
it when the runtime renders the instance and hands out its image through the
capture gate, and the `machine` and `probe` ids register the binder's own. A
`views.graphs` row names any registered producer's source package with its
`settings` (`"package": "source.qr", "settings": { "payload": "puck" }`, or
`"package": "source.capture"` with a `windowTitle` and `profile`), so a layout
slot shows the source as a pane and a `captures` row can capture it before
composition. A capture's and a camera's lease carries the complete image it
acquired (`GpuImageLease.Image`: the shared ring's slot, or the converted
image on the CPU and HDR routes), so a pane or graph input bound to one draws
it; a reader draws a stand-in only while the source's capture fill has not
converted, or for a feed that hands out an image view alone. While a capture is
armed, an external source resolves to its capture fill, so a capture of the
display shows the fill in its pane, never the window. An external source whose
feed has no image of its own shows its fill too, armed or not: a window
minimized since its capture opened (it delivers no compositor frame), a camera
still opening, a probe before its first frame, or a window that is gone. A
declared desktop capture retains its feed even when the platform offers no
capture service, so it also shows its fill; a live command to open an
unavailable target still refuses. The
source then answers as its fill does, so it never holds the frame, readiness
(`world.wait ready`) or a capture of the display, and `screen.state` names the
feed's fault followed by `it shows its capture fill`. A window minimized after
its first frame keeps showing that frame.

The live render graph runs every source a screen shows, its row's or the one a
presentation verb bound over the row (`screen.source <index> <kind>`, a
`screen.select` entry): the world's first view instance reads each one, and
each frame its `sdf.world` passes bind the image the runtime hands them for a
source to every screen showing it, under a lease their node holds until the
submission that sampled it has finished. A live bind publishes its source's
mapping as a row does. `screen.source <index> row` drops the live bind and the
screen shows its row's source again, releasing a camera view the bind
registered and re-binding the row's own view when the row authors one. A screen
showing a view or a session reads that view's own `sdf.world` instance
(`WorldViewInstances`), which renders at its footprint's extent.

Every `WorldScreenSource` arm is reproduced by an instance or a producer, and
each is held by the laws and canaries below. Where a row names no check for
the drawn image, none exists:

| Arm | Reproduced by | Held by |
|---|---|---|
| `none` | no instance: `WorldSourceInstances` names none, and the engine shades the screen as unbound glass | `WorldSourceInstanceLawTests`; `world.screens` echoes `unbound`; the `uploaded-sources` canary captures the dark glass |
| `machine` | `source.machine`, an uploaded instance whose `MachineVideoSourceUpload` writes the output's frame due at the position its machine host presents, on each presented frame that brings a new one, read from the host of the world instance its `world` setting names | `RenderGraphRuntimeLawTests.AMachineSource*`, `WorldCaptureSchedulerLawTests` (the exact verdict), `WorldNestedScreensLawTests` (a presented world's machine is its own instance), the `uploaded-sources`, `instrument-clock-source` and `portal-sources` canaries |
| `producer`, `testPattern` | `WorldTestPatternProducer`, uploaded | `ImageProducerLawTests.ATestPatternFeedStatesTheExactPatternItShowsAndTheVerdictHoldsIt`, `WorldSourceInstanceLawTests`, the `uploaded-sources` canary |
| `producer`, `qr` | `WorldQrProducer`, uploaded | `ImageProducerLawTests.AQrFeedStatesTheCodeItRasterized`, the `uploaded-sources` canary |
| `producer`, `color` | `WorldColorProducer`, uploaded | `WorldNestedScreensLawTests` (a face past the nesting depth shows its fallback colour's instance), the `portal-nested` and `portal-return` canaries' discriminating legs |
| `producer`, `camera` | the binder's `CameraProducer`, imported through `WorldCameraSourceFeed` | `ImageProducerLawTests.ACameraSourceDeclaresTheExtentItsSeatsSensorDelivers`, `WorldCaptureFillLawTests.ACapturedFrameAnswersFromItsConversionNeverFromItsPixels` (camera conversion refusal), the `hud-frame-slots` canary (offscreen, it opens no device); a recorded camera run is deferred |
| `producer`, `capture` | the binder's `CaptureProducer`, imported through `CaptureSlotFeed`, whose answer delegates to `WorldCaptureFrame.Answer` | `ImageProducerLawTests.ACaptureOfADesktopCaptureSourceShowsTheFillAndNeverTheDesktopPixels` and `AFilledExternalSourceHandsOutItsFillAndNeverAcquiresItsFeed`, `WorldCaptureFillLawTests` (CPU conversion, quiet sources, GPU publication, source loss, a source with no image showing its fill); the `uploaded-sources` canary opens monitor 0 offscreen and captures its fill |
| `view` | an `sdf.world` instance of its own, rendering the residency `WorldScreenBinder.TryResolveView` creates for it; in a presented world, a view of the residency that world renders through, named under its level (`WorldViewNames.NestedCamera`) | `WorldViewPaneMappingLawTests.Views`, `WorldNestedScreensLawTests`, `WorldPresentedSourcesLawTests` (a presented world's cameras read each other at their previous frame), the `view-screens` and `portal-sources` canaries |
| `session` | an `sdf.world` instance (`WorldViewNames.Session`) rendered through the destination's own frame source, or its endpoint's shared one; the destination's own screens show to `views.nestingDepth` (`WorldNestedScreens`, `WorldViewNames.Nested`) | `WorldScreenMappingLawTests.EachSourceKindNamesItsInstance`, `WorldSessionFollowLawTests`, `WorldNestedScreensLawTests`; the `uploaded-sources` canary shows and captures one, `portal-nested` a third world two levels deep and `portal-return` a destination's return portal |
| `text` | no image: the decal tier draws its lines (`WorldScreenDecals` over `WorldScreenTextDecal`, through `TextSourceAt`, or a presented world's own rows and font catalog in its session emitter) | `WorldTextAuthoringLawTests` (`TextScreenSourceValidates`, `TextScreenRefusesWithoutCatalogUnknownFontGridAndColor`, `TextCreationFaceSourceValidates`), `WorldPresentedSourcesLawTests` (a destination's text through its own fonts); the `uploaded-sources` and `portal-sources` canaries check its glyphs' ink |
| `probe` | `source.probe`, an imported instance over the probe's output ring (`ProbeSourceFeed`), keyed by its world (`WorldScreenBinder.ProbeKey`); every world the presentation shows runs its probes on a host of its own (`WorldProbeHosts`), and a probe whose host or run cannot start stands its capture fill in, naming why | `WorldSourceInstanceLawTests`, `RenderedProbeKernelHostLawTests`, the `probe-sources` canary |

A producer a host adds needs no schema, planner or runtime change:
`ImageProducerLawTests.AThirdProducerRegistersWithNoChangeToTheDocumentModel`
registers a third, fake producer whose documents validate and round-trip, and
`AThirdProducersSourceIsAnInstanceTheRuntimeInstallsThroughItsRegistration`
installs its screen's source instance through its own registration.

The engine ships five producers, each with its settings record in
`WorldImageProducerSettings`:

| Id | Settings | Transport | Content class |
|---|---|---|---|
| `testPattern` | `width`, `height` | uploaded | deterministic |
| `qr` | `payload`, `ecLevel` (`M`), `quietZoneModules` (4) | uploaded | deterministic |
| `color` | `color` (`#RRGGBB`) | uploaded | deterministic |
| `camera` | `sensor` (`Color`), `seat`, `profile`, `controls` | imported | external |
| `capture` | `windowTitle` or `monitorIndex`, `profile` | imported (a staged copy under Vulkan for an HDR display) | external |

A capture selects its format and encoding from its display when it opens. An
HDR toggle, a move to a display that differs in it, or failed display discovery
ends the feed, which the consumer reopens with fresh metadata; unknown discovery
refuses the open. An SDR
display is captured in B8G8R8A8 sRGB, which either host copies on the GPU into
shared targets the screen samples (a Vulkan host imports the textures a headless
Direct3D 12 device made, as it does a camera's), with no readback beyond the
divided-cadence frames that light the room. A render device that refuses the
targets takes the CPU route, which converts through `source-rgba`. An HDR
display is captured in half-float scRGB, which a
Direct3D 12 host copies into half-float shared targets and converts on the GPU
through `source-scrgb`, and a Vulkan host converts on its CPU tier through
`source-transfer`, both into working values at the host section's
`paperWhiteNits`, so its highlights keep their luminance above SDR white. On an SDR output those highlights clip at the display encode,
as any working value above 1 does.

Every feed carries an `ImageSourceDescriptor` (`Puck.Abstractions.Sources`),
the one contract for an image entering rendering from outside a pass: its
producer, transport, extent, pixel format, color encoding, cadence, stamp and
content class. `screen.eject` blanks a screen showing external content (a
camera, a capture, a probe) and gives a screen back its row's source when that
is not external. A deterministic feed states the exact image it shows
(`IImageSourceReference`), which the exact verdict `ImageSourceVerdict`
compares a read-back against.

**External content never reaches a capture.** Every external image, whether a
camera, a desktop capture or the output of a probe that reads one, resolves through
`WorldCaptureGate`. While the gate fills, or while the feed has no image of its
own (`WorldCaptureGate.FillsFeed`), the image resolves to its declared
capture fill (`ImageSourceDescriptor.CaptureFill`, opaque `#202020` by
default), and the producer's frame is never acquired. A fill is a 16×16 placeholder of diagonal stripes in the fill color and a contrasting one, so a reader tells withheld from broken,
converted through `source-rgba` (`WorldCaptureFills`). A probe is classified by its inputs (`WorldCaptureFills.IsExternalProbe`): one fed only by in-world views and recorded tracks, or by such probes, is derived content a capture shows. Its converter builds
off the frame thread, so a fill first converted on the frame a capture is
armed for would have no image on that frame; each fill therefore converts as
soon as a screen shows or a HUD frame names an external source, before any
capture is armed, and no fill converts while none does, since the gate then
resolves nothing to one. The gate
covers screen slots, camera views filming those screens, and HUD `Frame`
elements. An offscreen host, which serves scheduled captures, fills every frame. A windowed host fills while a capture is armed on the
render graph and not yet served. An image resolved outside a fill is tainted,
and so is every render-graph instance whose latest output read one: a frame
produced while a capture is armed renders every tainted instance the capture
reads again, whatever its refresh, and the capture waits for a frame whose
inputs are all untainted, so a slow view, a camera view among them, never
carries external pixels into it. Simulation never
reads the gate, and no external pixel reaches simulation state, a replay or the
state hash.

The machine, view, probe and session arms stay typed, because each names a row
of the document (a machine instance, a camera, a probe, a destination). A new
emulator joins as a machine engine in `WorldMachineCatalog`, again with no
schema change. Text is a decal, not an image.

A screen row's `filter` chooses how its face samples the image: `Nearest`, the
default and omitted from the document, keeps each source pixel crisp, as an
emulator wants, and `Linear` blends between them, as a camera or a desktop
capture wants. The row's mapping carries it, the SDF screen shading draws the
face from that mapping, and a hit maps to the same source pixel under either.

A route's `input` names where a pointer hit on the screen's source goes:
`Presentation` (the default: hover and highlight, which only a displayed pane
receives until GPU picking reaches a screen's surface) or `Simulation`,
where a pointer ray arriving as
`source.pointer.origin`/`source.pointer.direction` command values is mapped in fixed point from the row alone
(`WorldScreenMappings.Of`: the whole source filling the face, or inset in the
bezel of a screen whose `material` is `Crt`). The
validator refuses `Passthrough` by name, because only a source the local user
opened may send input to a host window. `world.screens` echoes each screen's
destination as `input:<destination>`. The mapping and its laws are described in
[frame rendering](../../docs/rendering/sdf/frame-rendering.md#presentation-picking).
The seat cursor accepts OS input and two binding destinations. A held
`player.pointer.move` axis moves it within the seat viewport. A held
`player.pointer.press` drives the same primary contact and drag capture as
a mouse button. The surface action is independent of capture.
On a windowed host, `WorldPointerRayCapture` casts the seat cursor through its
seat's camera each frame and holds the two commands on that seat's lane, the
seat folds them into its intent's `SourceRay`, and a rule reads the mapped hit
as `$pointer:<seat>:<screenIndex>:x|y|on`, a press on it as
`$pointer:<seat>:<screenIndex>:press:<channelName>`, and whichever
participant points there as `$pointer:any:<screenIndex>:…`. A typed
`source.pointer.origin <x> <y> <z>` or `source.pointer.direction <x> <y> <z>`
is held on the seat's lane in the same way, until it is typed again,
`source.pointer.clear` ends the ray, or the seat is vacated. `body.channels`
echoes the ray and its hit on every `Simulation` screen.

**A window captured into a pane takes input only when the local user opens it.**
`source.passthrough open <instance> <windowTitle...>` opens the window capture a
shown `views.graphs` pane draws (a `source.capture` row naming a window) as a
passthrough source, once the captured window's title contains the title the
user typed, so the user names the window that will take their input. The pane's
published mapping then takes the `Passthrough` destination with the local-user
opener, which `world.view.panes` shows. On a windowed host,
`WorldSourcePassthrough` offers every raw window event to its
`SourcePassthroughRouter` before the game sees it: pointer events over the pane
reach the window at the pane's mapped client point, a click there gives the
window the keyboard, keys and text then go to it instead of the game, every
release goes where its press went, and Control+Alt+Escape returns the keyboard
to the game. The World hides the system cursor over its window and draws its
own, which follows only pointer motion the game sees; over the captured window
that motion is the window's, so the World shows the system arrow there instead,
until the pointer leaves the pane's image (`INativeWindowCursor`, set from
`WorldSourcePassthrough.HoldsPointer` after each batch of events). A row's
`fit: Contain` shows a capture at the captured window's own aspect ratio,
centred in its slot with bars beside it; its mapping is in the window's own
pixels (`IWorldViewScenes.TrySourceExtent`), so a click lands where the window
is drawn, and a pointer on a bar is the game's. `source.passthrough close <instance>` closes one, and
`source.passthrough` with no argument echoes where the keyboard is and each
open source's window, captured frame, client area and DPI scale. Only the
host's own console may run the verb, as typed text; the local operator
attachment (`world.control`) is that console too. The local user's own press
on the framed picture of an engaged window capture's screen opens one too: a
physical click, or a local pad's bound press. No seat, peer, addon, schedule,
script or world document can open a passthrough source or send it input: a
binding page names which pad control means which pointer act
(`source.passthrough.pointer`, `.scroll`, `.button.<left|right|middle|back|forward>`,
`.arrow.<up|down|left|right>`), and those verbs act only for a local pad's
own control, refusing a typed line, an authored command, a wheel sector,
`player.signal` and a probe by name. The pad's stick moves the system cursor
across the framed picture at the screen route's `padPointer` feel, and
`source.passthrough` echoes the pad (`pad p<n> screen <n> … stick … scroll …
buttons … keys … feel …`, or `pad idle`). While a seat frames such a window,
Control+Alt+Escape leaves in one step, whoever has the keyboard: it returns the
keyboard, closes the window's source and leaves the seat's engagement. A source that stops showing the window it was opened on (its instance
stops, its capture reopens onto another window, or a row of the same name
replaces it) is closed before the next event routes. A source whose pane is
only not published for a while stays open: its window receives nothing while the
pane is unshown, and an event arriving then first takes the keyboard from it and
releases what it holds. Once the same instance's pane is published again a click
on it reaches the window again.
Closing a source, by the verb or on removal, releases every key and button its
window holds and returns the keyboard to the game. Delivery is Windows-only:
the capture feed's `Win32PassthroughWindow` sends window messages to the
captured window, described in
[Device input](../../docs/reference/input.md#keyboard-focus-and-passthrough-sources).

**A captured monitor is the whole desktop.** A `capture` naming a
`monitorIndex` opens the same way (its target's title is `Desktop`), but its
feed's target is `Win32DesktopPassthrough`, which reaches Windows through the
system's own input (`SendInput`), so the taskbar, Start and every window take
it. A press on the picture is replayed at its release where the picture shows
it (the cursor goes there, presses, drags, releases and comes back), a wheel
turn likewise, a move reaches nothing, and the desktop takes no keyboard: keys
go wherever Windows sends them. A press whose point shows the World's own
window, mirrored in the picture, is sent nowhere. Over a framed desktop the pad
is the desktop's mouse, moving the system cursor across the monitor, and the
leaving chord is claimed system-wide; leaving, however the seat leaves, brings
the World's window to the front. The pad never holds a press on the World's
own window frame, which Windows would answer with a modal loop on the World's
window thread that only the pad's unsent release could end: a click there runs
the caption button's command at once. The prior-art debug world's [desktop computer](../../experimental/debug-world/desktop.md) is
the worked case.
A headless or offscreen boot has no window and no such verb.

**A physical camera is an input device, seated like a gamepad, never named by
hardware.** Each enumerated device gets a reconnect-stable `InputDeviceId`
(`InputDeviceId.FromKey` over the platform's device id) and a roster token
(`camera<N>` by first-seen order, beside `keyboard1`/`gamepad<N>`)—
`world.devices` lists every device and the seat it drives (a gamepad's entry also
ends with its battery and plugged-in accessories, e.g. `gamepad1 'PlayStation5'=p2*
battery 94% headset`, and a controller that does not work follows with the reason); `player.assign
camera<N> <slot>` moves one between occupied seats, but refuses an empty target
because a passive sensor cannot create player presence. A newly seen camera
attaches to the lowest occupied, camera-less slot by default (seat 1 first); it
never creates a seat. A `camera` frame source (a `screens` row, a
probe socket, a HUD `Frame` element) names a **seat**, never a device: `{
"$type": "producer", "id": "camera", "settings": { "sensor": "Color", "seat": 2
} }`; `seat` absent means the
enclosing seat scope (an identity's own HUD panel, a seat-scoped probe socket)
or seat 1 at world scope. `WorldScreenBinder` resolves `(seat, sensor)` to a
live feed every frame (`roster.TryGetSeatDevice` → the device → its sensor's
feed). Physical-device discovery runs on a worker with at most one scan in
flight; the renderer adopts completed snapshots and retires vanished devices
without waiting for discovery. Another scan becomes due two seconds after the
previous result was consumed. A seat with no camera, or whose camera lacks the
requested sensor, reports that fault through `screen.state`/`screen.camera` rather than
refusing the bind—reassigning a camera moves every consumer to the new
device with no reopen, on the next produced frame. A scan that fails (the
platform enumeration call throws) is never read as "every camera unplugged"—
the device table is left untouched and removals resume only once a scan
completes again, and the failure narrates once per failure episode on stderr
rather than on every retry.

Camera demand—which (seat, sensor) pairs need an open feed, at what profile
—is a live set, fully recomputed every produced frame from the actual
consumers: camera-bound screen slots (a slot's camera feed names its seat and
sensor), retained probe sockets, and retained HUD `Frame`
elements naming a camera; the richest requested profile wins when more than
one consumer names the same pair. Nothing is declared once and remembered—
`screen.source <i> camera …` moving away from a camera, `screen.eject`, a HUD
panel losing its `Frame` element, and `player.assign` reseating a device all
resolve within the same one-publish seam: the next produced frame's demand
recompute drops what is no longer wanted and picks up what changed, closing a
device's graph once none of its feeds are demanded any more (lazily reopened
on the next demand, exactly like the first open).

**A booted MACHINE is authoritative server state, not presentation-fed.** `Puck.World.Server.WorldMachineHost` owns
boot, exact-tick advancement, links, and hardware access for named machines in
every boot shape, including headless. Screens and speakers consume their named
outputs. `machine.operation` carries expected generation and named-machine Control
authority; `screen.insert`, `forge.play` and `machine.swap` (a file from the
machine's authored `contentFolders`, which `machine.content` lists) use that
executor for named producers, and the host admits from any of them only content
the machine already names or a file directly in one of its `contentFolders`; a
screen showing no declared machine mounts nothing. `screen.eject` detaches the display. The prior-art debug
world's device row ran one of each machine
([prior-art devices guide](../../experimental/debug-world/devices.md)). The screen operations (insert, eject,
select, options, link, unlink) remain their own ordered payload kind beside the
generic provider operation. Generic provider operations are refused during recording until the tape
can capture their execution. A screen showing a machine output reads it as a
render-graph source instance (package `source.machine`), an uploaded source:
on each presented frame that brings a new machine frame its upload
(`MachineVideoSourceUpload`, made by the binder's `MachineSource`) copies the
output's frame due at the position the world's machines present
(`WorldMachinePresentation.PresentedTicks`, from the machine table the collect
publishes, never the host) into the
instance's region (`IMachineVideoOutput.WriteFrame`, in the `Format` the output
declares: RGBA8, or an indexed image and its palette), the instance converts it
once however many screens show it, and the world's `sdf.world` passes bind the
converted image to every screen showing it. A machine touches no GPU object,
so nothing of a machine's is retired on device loss. The source is
deterministic and states the image it last wrote, so a `captures` row naming
the screen (`screen`) is held to it exactly (`sourceVerdict`). Device loss retires every probe's shared ring, keeping its request so the
next publish provisions a fresh one, and the Vulkan host's headless camera
device is disposed only after the last image made on it is released
(`DisposeAfterDependents`), however late a submitted frame's lease releases
it. It recreates its own slot for a
screen index removed and later restored by `world.reset`/`.load` exactly as
`WorldMachineHost` does (bounded to the indices declared at boot, which the
world's residency binds every frame through the binder's `ISdfScreenSources`). It still
OWNS the genuinely presentation sources bound through `screen.source <index>
<kind>` (`camera`, `capture`, `desktop`, `probe`, `view`, `qr`; it ejects a
present machine first, through the ordered domain, and `row` returns the
screen to its row's source)—a jumbotron view it renders
itself, any other a source instance it shows over the row—and `screen.eject`
(which routes to whichever half—machine or presentation source—actually holds
the slot). A camera source row picks its
`sensor` (`color` default, or `infrared`—its own shared feed; two-sensor
worlds prefer the device's Windows Face Authentication Profile V2 and its
driver-declared simultaneous native format pair. On Windows, Puck first asks
the frame server for both native GPU surfaces: YUY2 (BRIO) or NV12 (Surface)
color and L8 IR are converted by D3D11 compute with the native format's declared
matrix, range, and chroma siting into private RGBA textures, copied into two
shared three-slot rings, and sampled directly by either renderer without host
pixels.
Each copy signals the ring's Direct3D 12 shared fence, and the frame that
samples the slot waits for that value on the GPU (on a Vulkan host through the
fence imported as a timeline semaphore); a device that cannot share the fence
waits on the CPU before it publishes, and `world.screens` shows which as
`order:fence` or `order:cpu-wait (reason)`, as it does for a desktop capture on
its GPU route.
Each sampled slot stays acquired until the SDF frame-ring fence proves that GPU
submission retired, so camera and renderer cadence cannot race an overwrite;
closing a graph likewise defers the ring's destruction across those frames.
The pair is admitted only after both GPU surfaces prove live; synchronous target
provisioning failures and worker-side startup failures before every stream's
first frame both reopen the same sensor set once on the CPU-pixel graph instead
of retrying the failed GPU tier forever, and every open runs off the render
thread. A legacy face-auth provider available only
to the Windows biometric broker does not constitute a public dual-camera graph.
Alternating IR strobes the illuminator across the declared transport rate, so
half the frames arrive ambient and only the illuminated half ever publishes
(a Surface declares 60 fps IR, so 30 lit frames reach the feed); a device
that cannot stream the public pair keeps the first-bound sensor and faults the
other by name, and an absent IR source faults that feed loudly)
and may author `controls` (one physical camera device has one state across its
color and IR streams, so the first controls-bearing camera row authored for a
given SEAT wins regardless of sensor—two seats' cameras carry independent
states; the standard
UVC pan/tilt/zoom/exposure/focus/color surface plus the vendor-extension
`fieldOfView` in degrees and raw `vendor` selector/value rows,
`WorldCameraControls`): the values land on the physical device once its
stream is live (vendor-extension writes are firmware-ignored on an idle
filter), an `UpsertScreen` mutation (`world.row.set screens …`) moves the
device live through the ordered domain, and `screen.camera` lists every known
device (token, name, sensors, tier, and the seat it drives) with each live
sensor's own section—negotiated extent, native transport subtype/rate,
coordinated capture mode, device range, mode, current value, the resolved
seat's authored value, and raw vendor read-backs—over the pipe (the device
stays authoritative: values clamp to its reported envelope, members never authored
leave driver defaults untouched, and removing an applied member restores its
default). A QR is the one source with no
per-frame cost at all: `QrEncoder` resolves the module grid and `WorldQrFeed`
rasterizes it once at author time, then re-uploads the unchanged buffer only
after a device loss. `world.identify <screenIndex>
[ecLevel]` (`WorldIdentifyCommandModule`) is a composition over that same live
path rather than a source of its own: it mints the RUNNING world's identity—
`puck:world/<documentId>?schema=<schema>&hash=sha256-64/<hex>`—and hands it
to `WorldScreenBinder.TryQr`, so a phone pointed at a live session carries the
world's identity away. The hash is recomputed from the LIVE definition's
canonical bytes on every invocation (mutations included), never read from the
boot-time load pin, so the code never claims an identity the running world no
longer has; the echo says `hash-covers=live-definition` and carries the payload
in full. It is deterministic in the definition alone—same document, same
payload, every run. An
unbound slot shows dark glass, and a missing device is loud
data in `world.screens`/`screen.state`, never a crash. A machine screen is
engine-neutral (`Puck.Abstractions.Machines`): `WorldBootComposition`
registers the SM83 family (`gaming-brick`) and the ARM7TDMI machine
(`advanced-gaming-brick`) onto `WorldMachineHost`, and `body.engage`
composes a control application onto the machine—the same `PlayerIntent`
currency, translated once into a neutral pad image through the named kit's
`pad` map, folded server-side (`WorldEngagement.FoldTick`) and read directly by
`WorldMachineHost.Advance` inside `WorldServer.Step`; the authority to compose
rides the grant table's `Control` capability. See [`Puck.World.Server`](../Puck.World.Server/README.md) for the full contract.

A screen can author `route.interaction.enter` to compose the application and
`route.interaction.leave` to release it. The same declaration chooses whether
the seat keeps controlling its own body while engaged.

When a captured seat selects the screen's authored picture view, its camera eases in on the screen's
picture, square-on, derived from the row's own frame, with nothing between the
camera and the glass drawn, until each source row is a whole number of window
pixels; as it settles a CRT screen's treatment, atmosphere and tone map fade out, the
view renders at native scale and the root shows only its picture, and the window shows
the picture as a desktop emulator does, on the matte its route's `display.fill`
colours. Leaving fades the in-world look back in
(`WorldEngagement`).
The same button sits a seat at a tabletop whose board facet authors an `engage`
block: the seat is captured on `placement:<id>`, its camera eases to a view of
the whole board from its side, its controls switch through the `engagement`
context family's `tabletop` state, and the world's rules play the game from
its channels and `board(pointer|side|engaged, …)` (a game station,
[`game-station.md`](../../worlds/gallery/game-station.md);
`WorldEngagement`).

A THIRD registered engine, `tune-instrument`
(`Puck.HumbleGamingBrick.Forge.Tune.TuneInstrumentEngine`), is a diegetic, player-operated
instrument: its content is a `puck.tune.v1` document rather than a
cartridge ROM, compiled to the same jukebox cart `Audio/TuneMachineSource.cs`
plays passively and booted on a real `Puck.HumbleGamingBrick.MachineHost`, so
`body.engage` reaches it exactly like any other screen machine. While a seat
holds the application, `WorldServer.InstrumentClockBoundary` folds the
instrument's own authored tempo into the world's `MusicClock` boundary each
tick—holding the application is the whole gate, and there is deliberately no
session lever beside it (`WorldSessionLever`'s own remarks: a knob the
simulation reads is a mutation, not a lever). `instrument.state` reads which screen (if any) the routed seat is engaged
with, whether it carries the capability, and its tempo. See
[`Audio/README.md`](Audio/README.md) for the instrument host itself.

A placeable camera's view can also be EXPORTED—read as a GPU texture by a
consumer outside the render engine (a probe kernel, see `## Probes` below)
rather than only sampled by a screen.
`WorldScreenBinder.TryGetViewExport`/`ReleaseViewExport` register/withdraw a
named camera's view for export, sharing the SAME view instance a
`screen.source <index> view` binding uses (so a camera already filmed by a
screen gains export at no extra render cost); an export-only camera is a view
the display shows directly, so it renders at its refresh, at its declared
extent, even with no screen wired to it.
In the normal case (every reader runs on the render device through
`GpuDeviceProbeKernelHost`) nothing crosses devices: the exported image is a
device-local image of the render device alone, read on the same queue behind the
`export copy` pass. Only when a camera-triggered probe on a Direct3D 11 camera
graph retains the view does the export use a shared Direct3D 12 texture and
shared fence (the render device's own on Direct3D 12, or one made on the
binder's headless Direct3D 12 device and imported on Vulkan). The view's node
renders into images of its own, which its screens sample, and copies each frame
into the one exported image in its `export copy` pass. A shared lease admits
concurrent readers of the completed image and defers the next copy until all of
them retire. Nothing drains a queue.

## HUD frame elements

A HUD `Frame` element (`WorldHudElementKind.Frame`) shows a live frame inside
the banded overlay. It uses the same `WorldFrameSource` vocabulary a screen
samples (a `producer`, a `view`, a `probe`) and never a pipeline of its own:
a camera, a capture, the world map (the standard's `minimapPanel`) or any
other image producer.

While the HUD's structure names a producer or probe source,
`WorldScreenBinder.NameFrameSource` joins it to the source instances the render
graph runs (`WorldScreenMappingSet.ReconcileFrames`). It is the same instance a
screen showing that source reads (`WorldSourceInstances.InstanceOf`), so a HUD
frame and a screen showing one source show one image, opened by the same
producers. The overlay instance reads each of them by name
(`WorldSourceInstances.Frames`, `WorldRootGraph.AppendOverlay`), and
`TryAcquireFrame` samples it on the render thread once per produced frame.
`ForgetFrameSource` lets it go when the structure no longer names it. A view
is a view instance of its own, registered while a visible panel retains it.

Every one of these calls takes an explicit enclosing seat alongside the
source: the owning identity panel's slot for a player-scope panel, or seat 1
for a world-scope one. A bare `camera` source (no authored `seat`) means "this
panel's own seat", so its instance names that seat
(`WorldSourceInstances.InSeat`). A camera's device opens only while a visible
panel retains the source (`RetainFrameSource`/`ReleaseFrameSource`): that
table is one of the inputs `ReconcileCameraDemand`
(`WorldScreenBinder.FrameSources.cs`) recomputes camera demand from on every
produced frame, alongside every camera-bound screen slot and retained probe
socket (see the seated-camera section above). `WorldOverlayFrameSources` (`Puck.Overlays.IOverlayFrameSources`)
is the integer-keyed adapter the compositor addresses: `WorldHudFeed.BuildPanel`
resolves each of a `Frame` element's ranked source candidates to a key on the structure rebuild (world
panels at seat 1, a joined seat's own panel at its own seat), and the
compositor calls `TryAcquire` each produced frame to bind the element's
overlay slot. Two elements naming an identical (source, seat) pair share one
key, one feed, and one slot—keying on the pair, not the source alone, is
what keeps two seats' otherwise-identical bare camera panels (both authoring
no `seat`) from collapsing onto the same feed. A `portrait` panel—a mirrored,
rounded picture-in-picture of the color camera—is the shape such an element
takes.

## Native capture

The world records itself to WebM/Matroska through the recording graph in
`Puck.Recording` (`puck.recording.configuration.v1`—resolved at boot from `--recording`
or `Assets/recordings/default.recording.json`, which ships clean without overlays or
audio; `Assets/recordings/showcase.recording.json` ships a `Sim`-clock clean preset).
`capture.start` (`[<path>] [document <config>] [clock wall|sim] [clean]`) arms Hosting's
generic frame-capture controller with a `RecordingSession`; Launcher supplies
the exact final root surface immediately before presentation, and the active
presenter reads GPU surfaces back to CPU pixels. A document may compose
capture-only overlays that never appear in the game window. While idle the
controller performs no readback or sink work.

Playback time is WALL-CLOCK time by default: the shipped `default.recording.json` sets
`clock: "Wall"`, so blocks are stamped from QPC when the frame reaches the
sink. Passing `clock sim` (or choosing `document showcase`) stamps from the engine tick
clock instead, strips audio rows, and engages `PresentPacingControl` tick lockstep for
the capture before restoring prior pacing on `capture.stop`. The two clocks diverge under capture:
GPU readback is synchronous per captured frame and can reduce live throughput; `world.fps`
exposes that impact while `capture.status` reports frames the recording queue dropped separately.
A `Timecode` overlay reads its own clock and is not rebased, while the
container timeline is, so the burnt-in number leads playback position by the
arm-to-first-packet latency.

## Probes

A document's optional `probes` rows (`WorldProbe`, boot-authored only) each
declare a registered `puck.probe.manifest.v1` kind and plug one `WorldFrameSource` into
each of the kind's typed sockets (`inputs`, by socket name)—or, in place of
every socket at once, a recorded `puck.probe.track.v1` track—and carry the
bindings that route one of its channels to a command axis (a `probe.<name>`
source, an ordinary bindable stick-like input any binding overlay may map), a
presentation float (a `views.post` pass's config field, or another probe's
kind config field—patched live into its running kernel), or the existing
camera control surface. A socket's class is `frame` (any one frame source) or
`strobePair` (a strobing infrared sensor's lit frame and the unlit frame kept
before it—bound only to a `camera` source with sensor Infrared); an
`optional` socket may be left unbound (a null input to the kernel). A socket
source is the same `WorldFrameSource` vocabulary a screen samples: the
`camera` producer (a declared sensor and seat—`seat` absent means the enclosing
instance's own seat, the same convention a `screens` row and a HUD `Frame`
element follow; every camera socket in one probe must resolve to the same seat,
because one kernel run has one host graph; `profile` is honored while source
`controls` are refused in favor of probe control bindings or camera-screen
authoring), `view` (a named `cameras[]` row's offscreen render, exported at the
camera's extent into an image that holds the last complete frame while a
kernel reads: a device-local image of the render device read on the same queue
by `GpuDeviceProbeKernelHost`, or — only when a camera-triggered probe on a
Direct3D 11 camera graph retains the view — a shared Direct3D 12 texture and
shared fence, imported on Vulkan from the binder's headless Direct3D 12 device;
a camera extent edit makes the export again),
`probe` (another declared probe's
own texture output, read back as a ring). Any other producer is part of the
shared frame-source vocabulary but is refused on a probe socket until a kernel
input host exists for it. The kind's `trigger`
socket decides which host a run attaches to: bound to a `camera` producer
source, the kernel runs on that sensor's own camera graph (`Win32D3D11ProbeKernel`,
`<stem>.<entry>.dxbc`); bound to a `view` or
a `probe` source in a row that binds no camera, it runs on the render device's
own kernel host (`GpuDeviceProbeKernelHost`), which the binder opens on the
render device and signals once a frame on Direct3D 12 (`<stem>.<entry>.dxil`)
and Vulkan (`<stem>.<entry>.spv`) alike, cycling the kernel on the render queue
whenever its trigger publishes a frame (the shipped `average` kind measuring a
view is the smallest such probe). A kind that
declares an `output` writes a texture each cycle, at the extent its own
`output.of` socket's source renders at, into a ring the binder provisions
(device-local images on the render device for a rendered probe, or shared
textures and a shared fence when a camera graph's Direct3D 11 device writes
it); a screen shows it as a `probe` source
(`screen.source <index> probe <id>`), an imported source instance handed out
through the capture gate like a camera's, whose order `world.screens` reports,
and another probe's `probe` socket may read it back as an input in turn.

`WorldProbes` services every declared row from the host loop's per-frame
capture in both boot shapes (headless, every camera/view/probe socket faults
by name for want of a live feed and a parameter binding finds no composed
pass; a track-input probe and every axis binding run in full), resolving each
socket against the binder's live state and (re)attaching the kernel to its
host (the trigger sensor's open graph, or the render device's own host) whenever any socket's generation—or the output
ring's—changes; a socket whose source is not ready yet (an unpublished ring,
an unopened camera) idles the whole probe with that fault and retries every
frame until it resolves. A camera socket retains its own (seat, sensor,
profile) demand while its instance lives, then releases it on retirement, the
same ownership shape a visible HUD `Frame` element uses—no `screens` row
need ever name the sensor for a probe to read it. A probe is not a device and
never occupies a seat: an axis binding addresses its own instance's seat's
lane directly (`InputSignal.Slot`), its `probe:<seat>` device id is only the
router's held-state key, it never counts as player activity, and it loses its
carried sample whenever the terminal takes focus, exactly as a gamepad does.

A row is seat-relative when at least one of its camera sockets carries no
`seat` of its own—it is then instanced once per occupied local seat, each
instance carrying its own reading ring, kernel run, packed constants, and
bindings, and resolving its seat-less sockets against its own seat, exactly
the way the identity HUD panel is already instanced per seat. A row whose
camera sockets every one name a seat (or that has no camera sockets, or plays
back a recorded track) stays a single instance for the whole boot, exactly as
before seat-relative instancing existed. Instances follow the roster's
occupancy: a seat joining creates its row's instances on the next serviced
frame, a seat leaving retires them (ending the run, releasing the output ring,
releasing retained view exports, and releasing every binding's held router
state) with no reboot. An axis
binding declared on a seat-relative row may not author its own `seat` (refused
at document load—it always takes its instance's); one declared on a
single-instance row still authors `seat` as before (absent defaults to seat
1). A `probe`-target parameter binding or a `probe` socket naming a
seat-relative probe resolves to the enclosing instance's own seat's target
instance, or the single instance when the target is not seat-relative.
Shipped kinds are
the lit-frame blob centroid `ir-blob` (bright-mass centroid/coverage/mean
luminance of the above-threshold pixels over the FaceAuth infrared stream),
`ir-marker` (an oriented rectangle over the strobe pair's bright mass, whose
four corners another probe's sockets can bind), `faerie` (relights the color
frame from a light orbiting an authored anchor, with the infrared strobe
pair's lit-minus-unlit response as the height field) and `average` (the
smallest texture-writing kind); the
[shader reference](../../docs/reference/shaders.md#probe-kinds-puckprobemanifestv1) describes each kernel—GPU-tier
only today.

`probe.status` echoes every live instance's run state (or fault), tier, rate,
cycles/drops, latest capture age, channel values and confidence, every
binding's conditioned value and write count, and (for a camera socket) the
resolved device token (`camera<N>`, or `seat<N>-unassigned` when the socket's
seat carries no camera)—a query, always echoing even under `wire.ack quiet`.
A seat-relative row's instance is listed as `<id>$<seat>`, a generated name no probe id may spell; a single-instance
row's is listed by its bare `<id>`. `probe.record <probe>[$<seat>] <path>
<seconds>` arms a live recording of one instance's fresh readings to a
`puck.probe.track.v1` document, sampled once per host frame (an instance
faster than the host frame rate records its latest reading per frame); each
sample carries its own capture time, and playback follows those times, so
completion narrates on stderr with the sample count and the recorded cadence
replays as recorded. The `$<seat>` suffix is required to name one instance of
a seat-relative row (omitting it is refused as ambiguous, naming the live
instances) and optional on a single-instance row. The recorded document plugs
into a track-input probe in place of a live device—the hardware-free proof
leg every probe admits. `probe.set <probe>[$<seat>] <field> <value>` patches
one float config field of a declared probe's kind live—the same constants
write a `probe`-target parameter binding performs, bound only by the field's
own declared range; a parameter binding targeting the same field overwrites a
`probe.set` write on its own next changed reading. With no `$<seat>` suffix a
single-instance row's one instance is written and a seat-relative row's every
live instance is written; with a suffix, only that one instance.

The old debug world declared two probes (prior art in `experimental/debug-world/probe-beacon.puck`): `beacon`, a
track-input row of the `average` kind that plays `experimental/debug-world/probes/beacon.probe-track.json`
(32 readings at 4 Hz, looping every 8 s), and `meter`, an `average` kernel reading the
offscreen camera `beacon-eye`. Three `parameter` bindings write the track's channels into
the meter's `tintR`, `tintG` and `tintB`, and the meter's output is the face of the
`beacon-screen` placement on the camera course's cool-bay wall, so the picture breathes
between colours with no device attached. `probe.status` shows both probes, the latest
reading and each binding's value and write count. The playback clock is the wall clock,
so a probe's reading is not reproducible: an `axis` binding feeds a channel into the
authoritative tick and makes `puck test --reproduce` refuse the world, while a `parameter`
binding writes presentation only. A probe that steers state belongs in an operated world.
A district that needs a camera reading authors its `probes` rows the same way and proves
them with `probe.status`, `body.channels`, and `wire.errors`; the kernel's own numbers
are pinned hardware-free by
`tests/Puck.Platform.Windows.Tests/ProbeKernelTests.cs`. A quarantined example track
(`experimental/src/Puck.World/Assets/probes/tracks/brio-head.probe-track.json`) records a
live head.

## Graphics options

All render levers are live verbs with no-arg echoes of the current value:
`world.quality`, `world.tolerance`, `world.shadows`, `world.ao`, `world.render-scale`,
`world.temporal`, `world.indirect`, `world.upscale-sharpness`, `world.sky-quality`, `world.sky-field-scale`,
`world.target`, `world.view-refresh`,
`world.debug-view`, `world.sky-layer`, `world.fps`. `world.quality low|medium|high` applies the
world's own `render.low`, `render.medium` or `render.high` preset, each a
shadow tier, a shadow-slot policy, an ambient-occlusion switch, a
temporal-reconstruction switch, a dynamic-resolution switch, a share of the
world's tolerances, a render-scale floor tier and a sky tier. Its four shadow-policy fields apply together as one
settings change.

`world.tolerance` is how far the views may stand from their reference:
`world.tolerance form|edges|light|value|lag <amount>` sets one member of the world's
`render.tolerance` for the session, `world.tolerance scale <share>` the share of
them the device runs, and `world.tolerance world` hands the members back to the
document's. Its echo prints what each member decides at that scale: the share
of the display's rows a bake and a draw's detail are chosen for, the grid the
views shade, the cell a smooth light term serves, the frames a held tile
waits, the rays and taps a sampled light term reads and the least reflection
that traces a ray. `world.reflections on|off` says whether the temporal views
trace reflections at all; which pixels trace is the tolerance's. The world-wide render-scale ceiling is that grid, so `world.render-scale
<fraction>` with no view sets the edges it follows from. `world.tolerance
reference [on|off]` renders every view with no tolerance, which is what
`puck look --reference` measures a still against. `world.sky-quality low|medium|high` sets the sky's tier: a sky
layer whose `tier` lies above it writes no entry and counts no work, and below
`high` each kind draws its reduced form (clouds take one thickness tap and three
octaves at `low`, shaded flat; stars stop twinkling at `low`). The render
section's `skyQuality` sets it at boot, and `world.save` folds it back.
`world.sky-field-scale 1|0.5` independently selects the field grid: one half
uses ceil-half dimensions and the composite reconstructs those field texels.
Scene resolution and point sky layers keep their own grids. The field images
retain their full allocation capacity, so this lever reduces evaluated and
written texels without reducing the retained bytes reported by `world.budget`.
The `render.skyFieldScale` boot value and a preset's `skyFieldScale` default
to one; preset application and `world.save` retain the selected fraction. The names are
the engine's one quality vocabulary (`QualityTiers`), and a preset the world
does not author is refused by name. The shipped worlds share one table,
`worlds/standard/quality.puck`: the standard and the gallery's set import it, and a world on
other defaults imports it by name, so every presenting world answers each tier
without moving its own boot levers. Render scale applies
to both seat views and named cameras as each view's ceiling. A layout
transition's `renderScale` multiplies only the grid rendered inside
that ceiling, which allocates and rebuilds nothing, so it has no effect at the
native tier, where a view reconstructs nothing. `world.temporal on` reconstructs
the world's own views over time at any render scale: each jitters its samples,
resolves them over its history, and under `world.cadence on` stands once a still
view has converged; `world.upscale-sharpness` then sharpens what it resolves.
The world's own views are every view the presentation lays out: seat views, the
operator pose, and layout slots that name a camera alike, so a named-camera slot
reconstructs too and its settled still converges over a jitter period. The
camera views a screen films and session views never reconstruct over time: their
nested quality (`WorldRenderSettings.NestedRestriction`) does not ask, and gives up
only what the world's `render.nested` table says at the view's presented size. The render section's `temporal`
member sets it at boot, and `world.save` folds it back.
`world.temporal` reports the primary view's installed jitter period and frame count.
Under lockstep an ordinary still takes the initial render and a full period at that grid.
Use `world.counters gpu pass sdf.world$resolve` to inspect `history-moving` and
`history-still`. Divide steps by texels in each row for the proportion of moving
receivers at the weight cap or stationary windows with a full cycle. A zero
denominator means there were no eligible pixels.
`world.shadows off|low|medium|high` selects the shadow tier: `off` renders and
holds no cascade, and `low`, `medium` and `high` render every cascade at 512,
1024 or 2048 texels a side, each a quarter of the memory and fill of the tier
above; a change of tier rebuilds each view's graph once. The world's
`render.shadows` tier boots it, and `world.save` folds it back.
`world.indirect off|medium|high` selects the indirect-light tier the
irradiance volume traces at. It boots at `render.indirect.tier`, Medium
when absent; an explicit `off` disables it. The shared quality presets select
Off at Low, Medium at Medium and High at High, and a preset can author an
`indirect` override. `world.save` folds the live tier back into its authored
home.
`world.render-scale [view]` echoes the selected view's ceiling, saved quality
floor, grid, budget and signal. With no target it echoes the primary view;
ceiling and floor changes write the defaults that named rows inherit, while
pin and automatic-mode changes apply to every player view (`world`, `world$2` on).
A camera or session view keeps its native extent until a lever or a `views.quality`
row names it.
A named tier or numeric fraction/percentage sets the scalar allocation ceiling.
`world.render-scale [view] floor <tier>` authors the floor through
`views.quality`, whose rows name view instances; `*` supplies defaults.
A row can select a `tier` from the world's quality presets or override its
`renderScaleFloor` directly. Quarter is the default floor, and a preset's
`renderScaleFloor` applies when `world.quality` selects that tier. Ceilings and
floors survive `world.save` exactly; `renderScale` has only a scalar form.
`world.render-scale [view] auto` releases a pin and enables adaptation;
`auto off` stops it. Defaults and shipped presets leave adaptation off.
`world.render-scale [view] pin <scale>` is bindable and holds a grid for a
sweep. A player pin of exactly 1 selects native output with the current temporal
mode even when the adaptive ceiling is lower. Other pins must be within the
floor and ceiling and follow changes to these bounds. Pins enter neither
saves nor replay. Auto restores the adaptive ceiling when it releases the pin.
Each view uses the same resolution policy: fresh GPU frame time against the
display period, then fresh present timing, then counted march steps against
the budget from committed floor evidence per output pixel. A sample within
10% of its budget holds the grid; otherwise it moves by at most 1/16 of itself
down or 1/32 up. The grid moves inside its ceiling without allocating or
resetting history. An adaptive native view allocates at three-quarter, since
a native view reconstructs nothing. The scheduler supplies the only grid
quantizer; readings from another grid do not move the policy. Between grids
that bracket the budget the policy holds the cheaper one, reporting the
measured dearer grid as `over=`.
Named tiers are
facades over continuous values. Do not assume a lower render scale is
monotonic for a large instance field—read both `world.counters gpu` and
`world.fps` at the intended population and view layout. `world.budget` is the DERIVED cost
sheet, not a lever: the live render program's packed words/instances against
their frozen envelopes, the Lipschitz step scale and march multiplier, its segments, the far
distance with its reach multiplier, horizon-ray step tax, far-plane fog
remnant and the atmosphere kinds the composite may evaluate at a pixel, the field lattice program's node/cadence counts and exact
full-cell/body-slot pass costs, and the state row count—
how an authored choice's price becomes legible instead of a silent frame tax.
Navigation adds its compiled cell count, fixed A*/shared-tree workspace bytes,
authored search caps, live follower count, and this tick's expansions to that
sheet, plus the simultaneous-replan ceiling across current followers. Shared
domains contribute their aggregate per-tick budget once, not once per follower.
`world.navigation` lists each surface/volume/medium domain and
`body.targets <body>` includes the selected route's status and waypoint. Both
`world.navigation` and `world.budget` are server-safe under `--headless`;
the latter names the absent renderer while retaining all authoritative costs.
In a rendered host, each live infinity root adds its planned view count against
the cap and its named depth or capacity fallbacks. Cameras sharing that root
share its plan entry; removing the root withdraws it. The ordinary render
budget reports those instances' allocations and completed dispatch counts.

`world.counters [<source-or-prefix>] [--json]` is the one work-counter
readout, registered in every host shape. It discovers every
`IWorkCounterSource` registered in the World's container and prints one section
per source, sorted by name: the source's dotted name, then a `<kind> <value>`
line per kind it counts. The boot server registers its own sources:
`state.arena` and `state.search`, whose totals carry across a definition
rebuild (`world.reload`, `world.load`, `world.reset`) that replaces the arena
and search behind them, so a reading never goes down, and `state.rules`. Every
authoritative shape registers `physics.sweep`: the certified sweeps that prove
each moving body's travel, the bounds queries they spend, and how many ended in
contact or exhausted their budget; and `physics.contact`, the analytic solver's
resolves, the exact collider queries its bounds culls keep, the convex (GJK and
EPA) queries among them with the support evaluations they spend, and the pushes
they return; and `world.events` (`WorldEventWork`), what collecting each tick's
world events costs: the bodies a collision listener observes, the broadphase
bodies, candidates and exact pair tests collision sensing spends, the overlaps it
holds, the region tests and the edges emitted. A
rendering shape adds the shader compiler's `shaders.compiler` (requests, cache
hits and each native tool's runs) and the process's SDF kernel loads,
`shaders.sdf-kernels` (loads and the bytecode bytes they read); each backend adds its
`pipeline-cache.<backend>` and `memory.<backend>` (device-local bytes
allocated and released at their allocation sizes, and the peak held; swapchain
images are never counted), and Vulkan adds `procedures.vulkan`. The
client registers `presentation.mirror`, the cells its state mirror read. A
presented host registers `sdf.transforms`: pacing counts of the dynamic-transform rows packed,
the bytes compared and the rows owed, summed over the main frame source and the
frame source each session view composes for itself. A released session view's
totals stay in the sum. It also registers `sdf.mesh-inputs` (`SdfMeshInputs`)
over every residency sharing the presentation's mesh library: the groups planned
again because a sampled field they read published another snapshot or an operand
they read moved a step, and the newer plans that replaced a successor still
waiting on its group's bake; and `sdf.mesh-skin` over the same library
(`SdfMeshSkin`): each skinned mesh a bake group starts drawing and its vertices
by vertex-stage path, riding the draw's slot, riding one moving member rigidly,
or blending two; and `sdf.mesh-cache` over the same library (`SdfMeshCache`):
what its bakes asked of the mesh store beyond a hit, which is the lattices they
dispatched and the groups that began a bake, each with live geometry (a mesh
that reads an operand's pose or a sampled field that moved) counted apart, and,
under a `--mesh-cache` policy,
the tiers a stored-only boot drew another stored tier in place of, the stored
entries it could not read for want of memory, and the tiers a ladder boot baked beyond its
demand. A boot of a whole shipped cache dispatches only live lattices, bakes no
other group and misses no tier. It
registers `sdf.mesh-gi` too, the world
residency's irradiance volume (`SdfMeshIrradiance`): its trace scene builds,
the geometries they built and took from the scene they replaced, the triangles
they built, static draws, top-level entries, exported prefix bytes, the peaks
of entries and prefix bytes, and the probe sweeps traced. The process source
`sdf.instances` reports packed records by cause and topology builds by reason,
changed owners' rows and staging peaks; the
arrival plan
defines their reading. The
`allocation` section names the GC mode and the fewest managed bytes one read of
every count allocated (`world.counters.read`, measured with
`AllocationWindow.Measure`); only zero or not zero is meaningful. A render host
adds the `gpu` section. Its header names
the device as its backend reported it at creation — `backend`, `adapter`, PCI
`vendor` and `device`, the driver version as displayed (`driver`) and as
reported (`driver.raw`), `api`, on Vulkan `driver.name`, `driver.id`,
`conformance` and `pipeline-cache.uuid`, and on Direct3D 12 the `runtime` its
device was created from (`os <version>` or `agility <version>`) — or says `device unavailable` before the device is brought up.
The identity is recorded, never branched on. Once the device is up, a
`capabilities` line (and a `capabilities` object under `--json`) records what
it can bind: `descriptor-sets` or `root-signature-words`,
`push-constant-bytes`, the `stage.*` descriptor limits, and on Direct3D 12
`binding-tier`, `root-signature`, `shader-model`, `heap.views`,
`heap.samplers` and `heap.samplers-static`; it is recorded the same way. Then come each render node
(`world` for the SDF engine, then every render-graph instance by its instance
name, such as the scene `main`, the windowed root `main$overlay` and each
`views.graphs` pane, then `view:<name>` for each offscreen view) with its newest
completed submission's per-pass counts and its created objects, or
`work unavailable` until a submission completes. A filter selects whole dotted
segments (`world.counters gpu`, `world.counters state`); a filter that selects
nothing is refused and lists the sources. `--json` prints one line:
`{"sources":[{"name":…,"counts":{"<kind>":<value>}}],"gpu":{"device":{…},"capabilities":{…},"nodes":[…]},"allocation":{"gcMode":…,"windows":{…}},"kinds":{"<kind>":{"unit":…,"class":…}}}`.
The `kinds` legend gives every reported kind's unit and class
(`deterministic`, `per-backend-deterministic` or `pacing`), which
`puck bench counters` reads to tag each count.
A headless host has no `gpu` section. Totals only go up; read twice and subtract
for a window. A peak kind has `"peak":true` in the legend and holds the largest
value one staging or build raised since `world.counters <source-or-prefix>
clear-peaks` cleared the selected sources' peaks. Clear peaks at a window's
start and read them directly at its end; clearing leaves totals unchanged.

`world.sdf.dump <path>` exports the live packed GPU program as little-endian
32-bit words, replacing the destination file. Use it to inspect the instructions,
materials and acceleration tables actually uploaded, rather than the reserved
capacity. It requires an initialized renderer and does not change the world.
Dynamic transforms and the per-frame grid are separate buffers and are excluded.
The dump follows the current `SdfProgram` layout; it is a diagnostic snapshot,
not a loadable or durable asset format.

`render.farDistance` is the depth every view's geometry ends at (default 40 when
unauthored; 1..8192), re-read on every definition revision like the lighting
below—geometry beyond it is never drawn, so an infinite ground plane shows
a horizon curve there unless the `render.atmosphere` fog absorbs it first.

The lighting, sky, atmosphere and environment sections are re-read on every definition
revision. `render.lighting.lights[]` holds an arbitrary-length sequence of typed
lights. An absent list contributes no direct light.
`render.lighting.curvature` adds cavity darkening, ridge light and
an ink outline through the `inkLow`/`inkHigh` curvature band.

`render.sky.layers[]` is the authored-order stack of repeatable `gradient`,
`skyDisc`, `stars`, `clouds`, `aurora`, `noise`, `pattern`, `panorama`
and `panel` layers, with opacity, blend, visibility, masks, transforms and
quality tiers. A `skyDisc` is a glow, a flat disc when it states an `edge` (the
share of its radius the rim fades over, in `(0, 1]`; an add blend draws a bright
disc, an over blend an opaque one), or the image a `texture` screen shows, whose
rim is the `edge` or a fiftieth of the radius. `render.atmosphere` controls the air outside that stack: a
`fog { density, color, anisotropy, height { base, falloff } }` in-scatters the
sky or its authored colour, and the light of the directional lights by its
anisotropy's phase when positive (zero by default); a `haze { amount, anisotropy, height }` scatters the sky and
directional lights. A `medium { surface, extinction, radiance }` fills the
space below a level surface. An absent atmosphere gives clear air. A bounded volume's
`scatter` is the share of its extinction that scatters directional light.
Lighting-visible layers supply the shared environment map and second-order
spherical harmonics. `render.environment.ambient` scales the sky irradiance
through AO; `reflection` scales map reflections with analytic rectangular
panels. Both gains default to one and skip their shading work at zero.
A `panel` defaults to lighting-only visibility and additive blending; its
colour, intensity and blur use the same bindings and key clocks as the sky.
The [frame rendering guide](../../docs/rendering/sdf/frame-rendering.md)
describes the environment's refresh threshold and counted work.

A directional's
`shadow` is `always`, `auto` or `never` (the default). `always` and `auto`
require a unique light `name`; `never` consumes no shadow slot. Each delivered
tick selects `always` lights first, then `auto` lights by their tick-state color
and weight's luminance. Among equally ranked lights, current slot holders win;
authored order breaks ties among non-holders and on a fresh selection. A pure
reorder keeps the holder, and selected names retain their slots when ranking
or list order moves.
`world.lighting` echoes both sections and reports each selected light's slot
and reason, including an `auto` light's rank. It also reports active handoffs
and queued crossings with their capacity, identity or slot reason.

The boot render settings and each quality preset carry four shadow-policy
fields: `shadowLights` (K, 0..4), `shadowFadeSlots` (F, 0..2),
`shadowFadeTicks` (nonnegative engine ticks) and `shadowOverflow` (`queue` or
`instant`). The boot row defaults to 1/0/0 with `instant`. Only authored lights
can occupy a shadow slot. A load refuses positive K
and positive fade ticks with no F, positive F with zero fade ticks, and a
queue policy that cannot progress, at every reachable tier including `auto`.
The shipped quality table currently selects K = 0/1/2, F = 0, zero fade ticks
and instant overflow for low/medium/high. Final sky defaults remain the
[rendering and water work list](../../docs/plans/rendering-and-water.md).

The allocator detects a crossing at a delivered tick and holds at most F CPU
handoffs. Each reports the outgoing and incoming light indices, stable slot
and progress computed from the presented tick and `shadowFadeTicks`. Reading
never advances a fade, so repeated frames at one frozen tick agree. With
`queue`, a crossing waits for its slot's active handoff (`SlotInHandoff`),
its desired light's participation in another handoff (`IdentityInUse`), or
busy fade capacity (`FadeCapacity`). Current targets are recomputed only at
delivered boundaries, and a still-needed crossing starts at the first
delivered tick its blocker clears. Queued targets take newly free fade capacity
before fresh crossings, oldest first, with slot index breaking equal-age ties.
`instant` resolves overlap and exhausted
capacity atomically, releasing all old participants. F = 0 or zero fade
duration also chooses instant behavior. A seek, reload,
structural revision, backward delivery or policy change installs without fades.
Names still selected keep the slots they held; new names take freed slots in
rank order. Reusing a light-table index for a different name is a crossing.

The frame carries the full K selection and active handoffs. The first two
stable slots' directional lights cast cascade shadows
([the shadow cascades](../../docs/rendering/sdf/lighting-and-shading.md#the-shadow-cascades));
directionals outside them shade unshadowed. During a handoff, the outgoing
light's shadow deficit fades out with its weight, and the incoming light lights
unshadowed until it takes the slot, each retaining its radiance. A handoff
allocates nothing.

The sky's twinkle and cloud motion and each bounded volume's advection and
pulse run on the presented engine tick of the world the frame draws, the tick
the state mirror presented its bound state at, reduced exactly on the host, so
a frame at a given tick draws the same sky on every run and a routed or
session view shows its destination's time. The top-level `timeline` section
names presentation clocks: `{ "clocks": [ { "name": "day", "periodSeconds":
1200, "spanSeconds": 86400, "startSeconds": 25200 }, { "name": "tide",
"state": "tide" } ] }`. A tick clock's period is a whole number of engine
ticks and its span is what one period reads as (in `.puck`, `periodSeconds:
20min, spanSeconds: 24h`); a state clock's phase is its Fixed or Int row's
fractional part, read eased like every binding.

Any colour, scalar, angle, direction or vector a presentation section
authors (the lights, the sky, the theme, markers, camera programs,
`views.graphs` parameters) may instead be keyed on a clock:
`{ "clock": "day", "keys": [ { "at": 0, "value": 0.2 }, { "at": 43200,
"value": 1, "ease": "Smooth" } ] }`, written in `.puck` as a block,
`intensity { clock: day  keys [ { at: 0h, value: 0.2 } { at: 12h, value: 1,
ease: Smooth } ] }`; a clock is a declared name, written bare wherever a key or
a section names it, and a quoted one is refused naming the bare spelling. A key's `at` is a time on its clock's span, ascending, in
`[0, span)`; the last key wraps into the first. Between two keys the value
blends by its type—a colour in linear light, an angle along the shorter arc
across a whole turn, a direction along the great circle, a scalar or vector
linearly—and the earlier key's `ease` (`Linear`, `Smooth` or `Step`) shapes
the time. `render.lighting` and `render.sky` may also be keyed whole: a
section's `clock` and `keys` hold partial records that address a light or a
layer by its `name`, of its own kind (`keys [ { at: 0, layers { sun:
skyDisc(intensity: 0) } } ]`), each field keyed through the keys that state it. A
key states values only: a count, a seed, a kind, a name, a light's shadowing,
the sun disc's light slot and edge and a gradient's stop count are structure and
refused by name, as is a field keyed both by its own keys and by the
section's. Values that must hold an order (a gradient's stop elevations, the
ink band's `inkLow` below its `inkHigh`) key on one clock and bind no state
row, and are judged over every phase of that clock, between keys as well as at
them: a pair that may meet anywhere is refused by name. A cloud's `drift`, `shear` and `spin` and a twinkle's `rate` are
rates the tick integrates in closed form, so a key changing one never jumps
the layer; a rate keys only on a tick clock and binds no state row. Keys are
presentation: a clock reads the tick or a state row and nothing keyed feeds
the simulation. A presentation-tier projection carries the tick clocks, which
the recipient evaluates at the tick it presents, and each state clock a value
keys on as an anchor of its phase, re-sent only at the ticks the recipient's
prediction misses the authority's phase. `world.timeline` echoes each clock's source, its period and
start in engine ticks, its phase and reading at the authority's tick, and how
many keyed values the presentation has resolved, which rises only while a
clock a key reads moves.

`world.timeline hold <clock>` keeps the current presented reading;
`world.timeline at <clock> <engine-tick>` scrubs to an exact unsigned engine
tick and holds it. `world.timeline rate <clock> <multiplier>` selects a finite,
nonnegative rate without moving the current reading, and `world.timeline run
<clock>` resumes from it. A state clock samples the delivered row at the
requested tick and holds that phase; this is a preview of the row's current
prediction, not a stored simulation history. The controls affect presentation
keys and their integrated rates. The simulation, its state rows and its tick
continue normally. Clock previews never save or enter replay.

`world.sky-layer solo <index>` auditions one authored sky row; `solo off`
restores the stack. `world.sky-layer mute <index> on|off` toggles a row, with
mute taking precedence over solo. Indices are the zero-based `sky[index]`
rows in `world.lighting`. These render levers apply across World views and
session screens and never save. Solo draws only the selected row if it is
unmuted. Atmosphere remains the
separate fog, haze and medium authored under `render.atmosphere`.

`world.debug-view sky-cost` shows evaluations in red (one quarter per layer or atmosphere
evaluation), procedural hashes in green (one sixty-fourth per hash), and
texture loads in blue (one sixteenth per load), clamped at one. Field-run
cost is filtered with the field's pixels and combined with the output
pixel's point and atmosphere work. It is cost attributed to a pixel; `world.cost sky`
reports exact completed pass totals. `world.debug-view off` restores the image.

Sky edits use the ordinary authoring loop: `world.compare hold`, edit the
sky's `.puck` rows, `world.reload`, then `world.compare diff`, `split` or
`wipe`. `world.save <path.puck>` writes the live sky back through the source
printer and preserves unrelated authored text. The CPU sky-edit law drives
those commands with the reference environment map; rendered comparisons and
the held-clock submission gate remain GPU verification legs.

Every scalar or angle a presentation section authors declares one domain
(`WorldValueFields`): a light's weight, radius, power and angular radius, the
curvature gains and ink band, a stop's elevation, the sun disc's radius and
intensity, the stars' brightness and twinkle, the clouds' coverage, softness
and scale, the atmosphere's fog density, height falloff, haze amount and
anisotropy and medium extinction, the theme's glow and scrim alphas, a marker's
chip and ring alphas, and a camera program's operands (blend weight, path
fraction, orbit angles, field of view, select key). The validator refuses a literal or a key outside
its field's domain by name, and a load refuses a field bound to a state row
whose starting value, the one the binding presents (the eased follower, or the
stored value for `.$target`), lies outside it. A row a rule or a console write later
moves outside the domain refuses nothing: a finite value beyond a closed end is
clamped to it, and a value that is not finite or lies at or beyond an open end holds
the last value the binding presented from a valid one. A cloud's softness, a layer's
or a volume's, lies in `[SdfSky.MinCloudSoftness, 1]`: its floor, 1e-6, keeps the
kernel's `smoothstep` band two distinct edges wide at every threshold, so a
softness written to 0 presents 1e-6. A camera's field of view lies in
`[CameraSnapshot.MinFieldOfViewRadians, π)`, the angles a camera is built with. A
held value is the one thing that makes the mapping depend on history: a
presentation rebuilt from state alone (a seek, a replay, a capture) has no last valid
value yet and presents the field's engine default until the row is valid. Each
binding is reported twice at most per excursion, once when it leaves its domain and
once when it returns, on stderr, the console and a toast, as
`[world.value: render.sky.layers[3].softness reads 0 from state.cloudSoft,
outside [1E-06, 1]; presenting 1E-06]` and `[world.value: … within [1E-06, 1];
recovered]`.

## Engine boundaries worth knowing

- `SdfProgramBuilder.MaxInstances = 65536`: the bake's instance mask width
  scales with DECLARED instances, which is why this project emits active
  avatars only and probes capacity floors at construction.
- Every camera a screen, a HUD frame or a probe export shows is a view instance
  the render graph renders at its refresh: do not show a rendered view per
  population entry.
- XInput caps at 4 Xbox-family pads locally; HID pads are uncapped.

## Verifying

`Puck.World` is greenfield (`AGENTS.md` rule 3): verify by RUNNING the game
and driving stdin verbs—no gate stages, no `--validate` flags, and no
golden corpus. Byte-identity observations (the canonical save round-trip,
`git diff` on shipped worlds) are useful evidence but never acceptance
criteria for feature work (if a shipped world's
JSON moves as a side effect of a landing, note it and move on; goldens become
worth building when the data settles).

A typical assertion session over a pipe:

```bash
printf 'world.status\nbody.where 0\nworld.grants console\n' |
  dotnet run --project src/Puck.World -c Release -- --world worlds/debug --exit-after-seconds 6
```

A body verb's trailing `[body]` is a body index (a local seat or a population
entry) or `placement:<id>`, the body inhabiting that placement:
`body.state placement:attach-figure` reads the attachment lab's figure.

`world.screenshot <path.png>` is the cheap pixel assertion, but it REQUESTS a
capture of a following composed frame. A tick wait lets rendering progress;
confirm the capture completion before reading the file. Its stdout echo says `pending <path>`
precisely because no file exists yet; the resolved path arrives on **stderr**
when the frame lands, named by whichever node served it: in a windowed World,
`[capture] main$overlay -> <path>` from the instance that draws the overlay over
the scene; offscreen, `[capture] main -> <path>` from the node of the render
graph's root, which draws the `views.post` passes over the world, or
`[capture] world -> <path>` from the world's own instance when the world is
the root because nothing is drawn over it. The root reads the frame the display shows; an
overlay that draws nothing this frame publishes the world's image in its place,
and the capture reads that. Arming a second capture while one is still
pending is REFUSED by name—the earlier path would never be written—and a
request still outstanding when the run ends is refused as `[capture] refused
<path>: the run ended before any frame served it …` before the render root is
disposed. A rendered host steps no tick past the one a capture was armed
after until a frame serves it or its hold budget refuses it, so a
`world.wait <ticks>` after it has the capture behind it. A
scripted caller can therefore distinguish a reported write from an unserved
request. In-process callers receive a `FrameCaptureRequest` from
the render root (`RenderGraphRuntimeNode.RequestCapture`) and await its `Completion` for success or
failure. See [the render contract](../Puck.SdfVm/README.md#capture-completion).

That capture is a settled still: it holds presentation and lets temporal views
converge over the held frame, so it cannot show flicker, ghosting or trails.
`world.screenshot <path.png> presented [<frames>] [region <x> <y> <w> <h>]`
reads the frames the display presents instead, as composed for it and holding
nothing, 1..120 of them (`<path>-000.png` onward for a burst), and prints a
report on stderr once the last PNG is written: per frame its presentation
index, the presentation its image was rendered on, its tick, and the pixels and
luma that changed from the frame before, over the region or the whole frame.
The host's clock runs on during it; `world.wait captures <seconds>` fences it.
The MCP form is `puck_capture_frame` with `mode: "presented"`
([Puck.Mcp](../Puck.Mcp/README.md#tools-and-results)).

A settled still is exact to its tick. It records the tick it is held at and that
tick's state hashes, and once it lands stderr carries `[still] <path> tick=<T>
hash=<capture hash, as world.state.hash reads it> pose=<pose hash> shown=<tick
the frame shows>` (`WorldCaptureScheduler.Stamp`); the operator attachment's
answer carries the same stamp. `world.screenshot <path.png> slots` also cuts
the frame at each slot of the active layout and writes `<stem>-<camera>.png`
per slot (`WorldSlotStills`), so a four-camera layout (`view.override layout
motion`) gives four stills of one tick. To land stills and inputs on chosen
ticks, pin console lines to boot ticks with `world.at`
(`WorldTickScript`): `world.at <tick>|+<n> <line>`, or a whole script in one line,
`world.at {"start": "+30", "steps": [{"at": 0, "run": "body.pose 0 0 0 0 0 0"},
{"at": 45, "run": "world.screenshot <path.png> slots"}]}`. Each line runs in the
drain right after its tick completes, whatever ingress armed it, so a script
armed over MCP lands on the same ticks as one piped on stdin. `world.wait until
<tick>` holds a session until an absolute tick has completed, and `world.at`
alone reads back what ran. Two presentation levers make the stills of a repeat
match: `world.lockstep on` has the windowed host step at most once a frame,
present the completed tick and advance presentation animation by the ticks
completed since the last captured frame, as the offscreen host does
(`PresentPacingControl.TickLocked`, `WorldFramePresenter.HistoryFree`), so gait
and followers advance with the ticks rather than wall time. Startup `--lockstep`
applies that clock before the first frame; combine it with `--paused` to prepare
a fresh World at tick zero. Its default lighting convergence gives repeatable
stills. `--budgeted-lighting` instead keeps ordinary asynchronous lighting budgets
at the same quality settings, independently of the clock. That mode supports
controlled tick-throughput measurements, not identical per-tick lighting pixels. Hosted machines
finish each tick synchronously before their video is read, keeping screen
images and the light they emit independent of worker completion timing; a frame held for a
settled capture also culls by box and rates no work; and `view.reseed <body>`
(`WorldCreationInstances.Reseed`) restarts a body's gait drivers, foot plants and
followers as for a new occupant, which a `body.pose` teleport deliberately does
not. The procedure is in
the `world-operator` skill's
[captures reference](../../.claude/skills/world-operator/references/captures-and-scripts.md#tick-exact-debug-capture).

`--unbounded-presentation` boots a window with immediate presentation that begins paced
(`PresentPacingControl.UnboundedCapable`). `world.unbounded on|off` then removes or restores the present timer and the
refresh wait
(`PresentPacingControl.SetUnbounded`) while the World runs. It refuses on a window booted without the flag, naming how
to boot one, and while a benchmark play holds the mode. A pass or tree timing at a pose is read with the switch on,
since a paced queue idles between frames and the passes cost more for the frames after an idle gap.
`puck_world_start` takes the flag as `unbounded`, with `windowed`.

`world.flag <exhibit|near> [note…]` is a player's "this looks wrong" mark, for
the gallery and anything else a document names by a token; `near` names the
spawn point nearest the flagging seat's body, so one key flags whatever exhibit
the player stands at. It writes
`<package>/flags/<exhibit>.json` beside the booted document (the exhibit, the
note, the tick, the flagging seat, its authoritative pose as `body.where` reads
it, and its render camera) and arms a capture of the next composed frame to
`<package>/flags/<exhibit>.png`, announced on stderr exactly as
`world.screenshot`'s is. The caller never names a path: the exhibit is a
file-safe token, the folder is the package's own (the debug world git-ignores
`worlds/debug/flags/`), and a later flag of the same exhibit overwrites the
earlier one. Only the host console and a local seat may flag. Headless, or
while another capture is pending, the record is still written and the echo says
no capture was armed. It is bindable, so a binding row or a document-authored
command (the debug world's `gallery.flag`) may call it.

Canary manifests quarantined under `experimental/tests/Puck.World.Canaries/`
describe most load-bearing seams—`sdf-decode-sign-refusal`
(all twelve builder-mirrored sign fields) and `world-seat-binding-recompose`
(a forced seat recompose against a registered command, cleanly, with no
binding-narration) among them; a canary is a `puck test` path once it is live
again. See the [canary proofs](../../docs/reference/cli.md#canary-proofs) and the
manifest loader for the `stream` override that lets a `world.grant` claim bind its
stderr-narrated confirmation. Strict-parse and mutation-all-or-nothing are
proved in-process by
`tests/Puck.World.Schema.Tests/StrictParseLawTests.cs` and
`tests/Puck.World.Server.Tests/MutationAllOrNothingLawTests.cs`,
and cited repository paths are checked by `puck docs check`.
`four-corners-sharded` is the stronger five-authority federation proof: four
ground worlds plus the floating island, each its own real process on its own
dynamic loopback endpoint, with one human-driven body ringing all four
ground authorities purely through the router that follows a body wherever it
now lives. Ordered-domain submission order, the headless boot, the HUD
document, and engagement dissolution have no committed battery at all—validate
them by running the app. Principal/grant enforcement and engage/disengage authority
are proved by `AuthorityAdministrationLawTests`, `EngageAuthorityLawTests`, and
`ControlApplicationLawTests` in `tests/Puck.World.Server.Tests`.

The [discrete state contract](../Puck.World.Schema/README.md#discrete-boards-cards-and-turns)
covers tabletop/card rules and turn-based tactics. `world.state.transform`
submits a closed atomic operation; `world.state.act <phase-row> <sequence>`
adds its phase guard. `world.topologies` reads topology declarations,
`world.state` reads authority state, and `world.state.observe` requests the
calling principal's explicitly disclosed literal observations.
`world.state.similar <row> <key> <table> [top]` ranks a vector table's cells
against a query vector by cosine similarity and dot product, reading through
the caller's visibility and writing nothing. The headless
[tabletop fixture](../../experimental/tests/Puck.World.Canaries/tabletop-state/fixture.puck)
includes legal/blocked moves, ray flips, ordered card transfer, and replay.

[Decision policies](../Puck.World.Schema/README.md#decision-policies) let a world
rule select eligible actions by highest score or weighted chance, with authored
reconsideration, commitment, and interrupts. Inspect them with `world.decisions`;
`world.rules` identifies policy-bearing rules and `world.budget` includes their
worst-case work (`world.budget.rules` breaks the total down by rule). To
debug one rule, `world.rule.trace <rule>` captures its next evaluations—
bindings, each gate conjunct's values and verdict, each effect's value and
outcome—and prints them after a `world.wait`. The Schema reference includes a
complete rule example.

## Documentation

📚 [Worlds and federation](../../docs/overview.md) · 🛠️ [Contributing to Puck](../../docs/contributing.md)
