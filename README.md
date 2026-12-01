# Puck

![Puck product mark](branding/assets/puck-logo-200.png)

Puck is a C# engine for worlds that are defined as documents, simulated
deterministically, drawn from signed-distance fields, and joined to one another
as peers. A zone, a dungeon, a card table, a player's character and the server
many players share are all the same kind of thing in Puck: a world, written in
a `.puck` document, compiled, and run by whichever machine is its authority.
The engine is built toward a massively multiplayer game at the scale of World
of Warcraft, where every zone, character and server is its own world and
players see, cross and act between them.

<p align="center">
  <img src="docs/assets/readme/gallery-jitter-tumble.jpg" width="100%"
       alt="A low view across the gallery's ground floor at dusk: a cloud of tumbling blue and orange cubes hangs above a shape-catalogue console, with a bough of the central tree sweeping overhead, a glowing portal arch and rainbow lattice railings behind, and the tiled floor reflecting it all.">
</p>
<p align="center">
  <img src="docs/assets/readme/gallery-tree-nave.jpg" width="49%"
       alt="The gallery's nave seen from a balcony: a great tree with a spiral stair climbs through three floors of teal arches under a glass roof, above exhibit displays showing a cloud of tumbling cubes, a sunlit gold sphere, a tiled slab, a flow volume and a sine-relief box.">
  <img src="docs/assets/readme/gallery-mirror-portal.jpg" width="49%"
       alt="A row of portal frames along a top-floor wall, each showing the gallery from its own angle; the nearest shows the Moth standing before the tree's canopy.">
</p>

Every picture above is rendered by the engine in its gallery, a world that
exists to prove that Puck's systems compose: each cloud of cubes is one
signed-distance program, the tree and the building are signed-distance shapes
baked to meshes, and each portal frame is a second view of the world drawn
inside the first.

## What makes Puck different

**A world is a document.** Worlds, creations, rules, shading, camera moves and
cartridges are written in the Puck language and compiled to a canonical JSON
document (`puck.world.definition.v1` for a world). Documents import and compose
one another, and `let`, `template` and `for` lower to the same canonical form
as the hand-written spelling, so the clearer spelling never costs more at run
time. The same document is what the runtime validates, the console edits live,
and the browser-based studio previews.

**Simulation is deterministic.** Authoritative state uses fixed-point
arithmetic from `Puck.Maths`, randomness comes from seeded streams whose state
is saved, and input arrives as per-tick command snapshots. At a fixed code
version, the same document and the same input produce bit-identical state on
every run, machine and GPU backend, which is what makes replay, lockstep
checks and handing a body from one authority to another possible.

**Shapes are signed-distance programs.** A creation is a program of
distance-field operations: primitives, smooth blends, folds, warps and
lattices. The GPU bakes each program into meshes that every view rasterizes,
and the server reads the same program through a fixed-point evaluator, so the
surface a body stands on is the surface that is drawn. Direct3D 12 is the
primary backend and Vulkan is kept close behind it.

**Worlds meet other worlds.** A portal shows another world live and is crossed
by walking through it, with no loading screen. Invisible adjacencies join
neighbouring worlds so that a body is handed from one authority to the next as
it walks across the seam. Each world decides where it runs, who may act in it,
and which other worlds' signed claims it accepts, so there is no central
operator that every world must trust.

**Machines run inside the world.** Puck includes its own deterministic cores for
the Game Boy and Game Boy Color, the Game Boy Advance, and the NES. A world
places them behind screens that players walk up to and play, and they support
snapshots and forks. Cartridges can be authored in the Puck language and
compiled to native ROMs that run on those cores.

**Behaviour is authored, not built in.** Rules, camera and motion programs,
board games and surface shading are Puck programs that a world's author writes
and owns. The engine's C# is the machinery that compiles, schedules and runs
them: a rule engine, a shading-program compiler, physics solvers, and a
fuel-metered WebAssembly host for add-ons. The standard package in
[`worlds/standard/`](worlds/standard/README.md) supplies default controls,
cameras, materials and furniture as ordinary documents that any world can
import, override or replace.

## Try it

Puck builds with the .NET SDK pinned in [global.json](global.json) and renders
through Direct3D 12 or Vulkan; the desktop path also needs the DirectX Shader
Compiler (`dxc`) on the search path. From the repository root:

```powershell
dotnet build src/Puck.World/Puck.World.csproj -c Release
dotnet run --project src/Puck.World -c Release --no-build -- --world worlds/debug/gallery-root.puck
```

The first boot bakes the gallery's meshes and caches them, so later boots start
faster. [Build and run Puck](docs/getting-started.md) covers prerequisites,
headless runs and a first content change, and the
[World guide](src/Puck.World/README.md) documents launch options and the
console.

## Find your way

### If you want to understand the engine

Start with the [engine overview](docs/overview.md), then
[the world model in plain terms](docs/architecture/worlds.md#the-idea-in-plain-terms),
which explains worlds, authorities, bodies and claims without assuming any
engine knowledge. The [architecture guide](docs/architecture/README.md) follows
a world from document to frame, and the [design decisions](docs/decisions/README.md)
record why each major boundary sits where it does.

### If you want to author worlds

The [authoring guide](docs/authoring/README.md) chooses a workflow: world
documents in the Puck language, tests written in the same language, shading,
shader pipelines, shapes and cartridges. The
[language reference](docs/reference/dsl.md) covers the grammar, and the
[VS Code extension](editors/vscode/README.md) connects your editor to the
language server. [World Studio](src/Puck.Dashboard/README.md) edits and
previews documents in the browser against the engine compiled to WebAssembly.
The [standard package](worlds/standard/README.md) is the place to look before
building a control scheme, camera or piece of furniture from scratch.

### If you want to work on the engine

[Contributing to Puck](docs/development/contributing.md) explains how to set up
a machine, find the code that owns a behaviour, and verify a change; read it
before GPU or emulator work. The [development guide](docs/development/README.md)
covers debugging, recurring hazards and the documentation rules. Subsystems
have their own manuals: [rendering](docs/rendering/README.md) and its
[SDF handbook](docs/rendering/sdf/README.md),
[machine emulation](docs/emulation/README.md),
[state and rules](docs/reference/state.md),
[physics](docs/reference/physics.md) and
[deterministic numerics](docs/reference/maths.md).

### If you are looking for an API, a command or a plan

The [project map](docs/project-map.md) names every `Puck.*` project, what it
owns and which layer it belongs to. The [reference](docs/reference/README.md)
holds commands, schemas and library contracts, including the
[`puck` CLI](docs/reference/cli.md). Proposed work lives in the
[plans](docs/plans/README.md), with the open queue in
[open items](docs/plans/open-items.md); the
[MMO foundations memo](docs/plans/mmo-foundations/synthesis.md) records how
the design answers hold up when every zone, character and server is a world.

## How the engine fits together

```mermaid
flowchart TD
    Docs[".puck documents<br/>worlds, creations, rules,<br/>shading, cartridges"]
    Compile["Compile, compose and validate<br/>Puck.Transpiler, Puck.World.Transpiler,<br/>Puck.World.Schema"]
    Field["Signed-distance programs<br/>Puck.SignedDistance"]
    subgraph Authority["One authority per world: Puck.World.Server"]
        Rules["State and rules<br/>Puck.State, Puck.State.Rules"]
        Physics["Bodies and contact<br/>Puck.Physics, fixed point"]
        Machines["Hosted machines<br/>Game Boy, Game Boy Advance, NES"]
    end
    Protocol["Commands and snapshots<br/>Puck.World.Protocol"]
    Peers["Other worlds' authorities<br/>portals, adjacency, transfer"]
    Client["Client and presentation<br/>Puck.World.Client,<br/>Puck.World.Presentation"]
    Render["Mesh bake and renderer<br/>Puck.SdfVm"]
    Backends["Direct3D 12 and Vulkan"]
    Host["Host and platform<br/>Puck.Launcher, Puck.Platform"]

    Docs --> Compile
    Compile --> Authority
    Compile --> Field
    Field -- contact surface --> Physics
    Field --> Render
    Authority -- snapshots --> Protocol
    Protocol -- commands --> Authority
    Protocol <--> Peers
    Protocol --> Client
    Machines -- frames and audio --> Client
    Client --> Render
    Render --> Backends
    Host -. runs .-> Authority
    Host -. runs .-> Client
```

A world's documents are compiled and composed into one validated definition.
Its authority steps that definition in fixed ticks: the rule engine updates
state, bodies resolve contact against the same signed-distance programs the
renderer draws, and hosted machines advance alongside. The authority sends
snapshots out and receives commands back through one protocol, whether the
client shares its process or sits on another machine, and that same protocol
carries a body or a claim to another world's authority. The client turns
snapshots into views, the SDF engine bakes and draws them, and the host loop
supplies the window, timing and platform services. A world can also run
headless, in an Orleans silo ([`Puck.World.Silo`](src/Puck.World.Silo/README.md)),
or in a browser tab.

The [architecture guide](docs/architecture/README.md) explains these
boundaries, and the [project map](docs/project-map.md) gives the full layering
that the build enforces.

## The gallery and the labs

Puck proves itself in worlds built from its own systems rather than in
isolated samples. The [gallery](worlds/debug/gallery.md) is a four-storey
building that serves as the engine's self-test: each exhibit, from the shape
catalogue on the ground floor to the emulated consoles in the toybox and the
board games upstairs, exists to show that a system is working correctly, at the
frame rate and the visual standard the
[art direction](docs/game/art/README.md#the-visual-bar) sets. Focused
[labs](worlds/debug/labs/README.md) each test one behaviour, import only what
that behaviour needs, and boot in a fraction of the time. Both are built from
the [standard package](worlds/standard/README.md), so what they prove is
available to every author. The [reference game](docs/game/README.md) describes
the larger design these worlds serve.

## Status

Puck is pre-release, and nothing outside this repository depends on it yet.
Document formats, schemas, replay tapes and APIs change whenever the design is
better for it, without compatibility shims. The engine runs on Windows and
Linux, and its target devices include Valve's Steam Machine and Steam Deck.
The frame-rate targets are 60 FPS on an RTX 4070 at 2560 by 1440 and on an
RTX 2060 and the Steam Machine at 1920 by 1080, and 45 FPS on the Steam Deck's
own panel, each at the highest quality and with the world's authority either
in the same process or on a remote host. Current work concentrates on CPU,
GPU and memory efficiency, client-server play, and raising the gallery to its
visual standard; the [plans](docs/plans/README.md) track it.

## Packages and releases

Packable projects use `ByteTerrace.Puck.*` package names with `Puck.*`
assemblies and namespaces, and each package includes its project README and
license material. The [CI and release guide](docs/development/ci.md) explains
shared versioning, package selection, validation and deployment. The checks a
change needs depend on what it touches, since simulation, emulation and
rendering are verified in different ways; [contributing](docs/development/contributing.md)
names the right ones for each area.

See [acknowledgments](ACKNOWLEDGMENTS.md) for the work Puck builds on, and the
[branding guide](branding/README.md) for the product mark and its use.

## License

Puck is open source under the [Apache License 2.0](LICENSE.md). Anyone may use,
modify, and redistribute it, commercially or not, on that license's terms.

The firmware bundled with the emulated GamingBrick machines is ByteTerrace's own
work, written from public hardware documentation with no retail BIOS image or
code. It is dual-licensed: use it under the Apache License 2.0 or the MIT
License, whichever you prefer, so it can travel with homebrew and other
emulators.

The third-party components Puck redistributes keep their own terms; the
[license inventory](THIRD-PARTY-NOTICES.md) lists each one.
