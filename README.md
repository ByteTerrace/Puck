# Puck

![Puck product mark](branding/assets/puck-logo-200.png)

Puck is a C# engine for worlds that are defined as documents, simulated
deterministically, drawn from signed-distance fields, and joined to one another
as peers. A zone, a dungeon, a card table, a player's character and the server
many players share are all the same kind of thing in Puck: a world, written in
a `.puck` document, compiled, and run by whichever machine is its authority.
The engine is built toward a massively multiplayer game in which every zone,
character and server is its own world, and players see, cross and act between
them.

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

These are all real frames from the gallery, the world we use to test the
engine. The cubes, the tree and the building are signed-distance shapes, and
each portal frame is a live second view of the same world.

## What makes Puck different

**A world is a document.** You write worlds, creations, rules, shading, camera
moves and cartridges in the Puck language, and they compile to a canonical JSON
document (`puck.world.definition.v1` for a world). Documents can import and
build on each other. Loops, templates and `let` compile down to the same thing
you'd get writing it all out by hand, so you never pay for writing it the
readable way. The runtime validates that document, the console edits it live,
and the browser studio previews it.

**The simulation is deterministic.** Game state uses fixed-point math from
`Puck.Maths`, randomness comes from seeded streams whose state gets saved, and
input arrives as one command snapshot per tick. Run the same document with the
same input on the same build and you get bit-identical state on any machine and
either GPU backend. That's what lets us replay sessions, check lockstep, and
hand a body from one authority to another.

**Shapes are signed-distance programs.** A creation is built from distance-field
operations: primitives, smooth blends, folds, warps and lattices. The GPU bakes
each one into meshes for rendering, and the server reads the same program
through a fixed-point evaluator, so what you stand on is exactly what you see.
Direct3D 12 is the main backend, with Vulkan kept close behind.

**Worlds connect to other worlds.** A portal shows another world live, and you
cross it by walking through, with no loading screen. Worlds can also sit side by
side with an invisible seam between them, and a body walking across is handed
from one authority to the next. Each world decides where it runs, who can act
in it, and which other worlds it trusts, so no single central server has to be
trusted by everyone.

**Consoles run inside the world.** Puck has its own deterministic cores for
classic 8-bit and 32-bit handheld and home consoles, the GamingBrick machines.
Players walk up to a screen in the world and play, and the machines support
snapshots and forks. You can write cartridges in the Puck language and compile
them to native ROMs that run on those cores.

**Authors write the behaviour.** Rules, camera and motion programs, board games
and surface shading are all Puck programs that a world's author writes and
owns. The engine's C# is the machinery that compiles, schedules and runs them:
a rule engine, a shading compiler, physics solvers, and a WebAssembly host for
add-ons. The standard package in [`worlds/standard/`](worlds/standard/README.md)
has default controls, cameras, materials and furniture as ordinary documents
you can import, override or replace.

## Try it

You'll need the .NET SDK pinned in [global.json](global.json), a GPU that runs
Direct3D 12 or Vulkan, and the DirectX Shader Compiler (`dxc`) on your path for
the desktop build. From the repository root:

```powershell
dotnet build src/Puck.World/Puck.World.csproj -c Release
dotnet run --project src/Puck.World -c Release --no-build -- --world worlds/debug/gallery-root.puck
```

The first boot bakes the gallery's meshes and caches them, so later boots are
faster. [Build and run Puck](docs/getting-started.md) covers prerequisites,
headless runs and making your first content change, and the
[World guide](src/Puck.World/README.md) covers launch options and the console.

## How the engine fits together

```mermaid
flowchart TD
    Docs[".puck documents<br/>worlds, creations, rules,<br/>shading, cartridges"]
    Compile["Compile, compose and validate<br/>Puck.Transpiler, Puck.World.Transpiler,<br/>Puck.World.Schema"]
    Field["Signed-distance programs<br/>Puck.SignedDistance"]
    subgraph Authority["One authority per world: Puck.World.Server"]
        Rules["State and rules<br/>Puck.State, Puck.State.Rules"]
        Physics["Bodies and contact<br/>Puck.Physics, fixed point"]
        Machines["Hosted machines<br/>the GamingBrick consoles"]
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

A world's documents compile into one validated definition. Its authority steps
that definition in fixed ticks: the rules update state, bodies collide with the
same signed-distance shapes the renderer draws, and any hosted consoles run
alongside. The authority sends snapshots out and takes commands in through one
protocol, whether the client is in the same process or on another machine, and
that same protocol carries bodies and claims to other worlds. The client turns
snapshots into views, the SDF renderer draws them, and the host handles the
window, timing and platform. A world can also run headless, in an Orleans silo
([`Puck.World.Silo`](src/Puck.World.Silo/README.md)), or in a browser tab.

The [architecture guide](docs/architecture/README.md) goes through these pieces
in detail, and the [project map](docs/project-map.md) shows the full layering
the build enforces.

## The gallery and the labs

We prove the engine in real worlds built from its own systems, not in isolated
samples. The [gallery](worlds/debug/gallery.md) is a four-storey building that
doubles as the engine's self-test. Every exhibit, from the shape catalogue on
the ground floor to the consoles in the toybox and the board games upstairs, is
there to show that a system works, at our frame-rate targets and at the visual
quality we hold ourselves to. The
[labs](worlds/debug/labs/README.md) are small worlds that each test one thing,
import only what they need, and boot fast. Both are built from the
[standard package](worlds/standard/README.md), so anything they prove is
available to every author. The [reference game](docs/game/README.md) describes
the bigger game these worlds are building toward.

## Status

Puck is pre-release, and nothing outside this repository depends on it yet.
Formats, schemas, replay tapes and APIs change whenever the design gets better
for it, with no compatibility shims. The engine runs on Windows and Linux, and
we target Valve's Steam Machine and Steam Deck too. Our frame-rate targets are:

- 60 FPS on an RTX 4070 at 2560×1440;
- 60 FPS on an RTX 2060 and the Steam Machine at 1920×1080;
- 45 FPS on the Steam Deck's own screen.

Each target is at the highest quality, with the world's authority either in the
same process or on a remote host. Right now we're focused on CPU, GPU and memory
efficiency, client/server play, and bringing the gallery up to its visual bar.

## Packages and releases

Packages are named `ByteTerrace.Puck.*`, with `Puck.*` assemblies and
namespaces, and each one ships with its project README and license files. The
[CI and release guide](docs/development/ci.md) covers versioning, which
packages get built, validation and deployment. Simulation, emulation and
rendering are each checked differently, so the checks a change needs depend on
what it touches; [contributing](docs/development/contributing.md) lists them by
area.

See the [acknowledgments](ACKNOWLEDGMENTS.md) for the work Puck builds on, and
the [branding guide](branding/README.md) for how to use the Puck mark.

## License

Puck is open source under the [Apache License 2.0](LICENSE.md). You can use,
change and redistribute it, commercially or not, under that license.

The firmware for the GamingBrick consoles is our own work, written from public
hardware documentation with no retail BIOS image or code. It's dual-licensed
under Apache 2.0 or MIT, whichever you prefer, so it can go along with homebrew
and other emulators.

Third-party components we redistribute keep their own licenses, and the
[license inventory](THIRD-PARTY-NOTICES.md) lists each one.
