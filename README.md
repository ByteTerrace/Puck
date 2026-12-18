<p align="center">
  <img src="branding/assets/puck-logo-200.png" width="120" alt="Puck product mark">
</p>

<h1 align="center">Puck</h1>

<p align="center">
  <strong>A general-purpose C# engine for document-defined, deterministic, peer-interconnecting worlds.</strong><br>
  Zones, dungeons, card tables, hosted retro consoles, and even your own character are all composable <code>.puck</code> worlds—drawn from signed-distance fields, simulated in fixed-point math, and linked directly to one another with no central server required.
</p>

<p align="center">
  <a href="#the-gallery-in-code-and-frames">See how it works</a> ·
  <a href="#how-puck-compares">How Puck compares</a> ·
  <a href="#play-it">Play it</a> ·
  <a href="#try-it">Build it</a> ·
  <a href="#start-here">Start here</a> ·
  <a href="#how-the-engine-fits-together">Architecture</a> ·
  <a href="#license">License</a>
</p>

<p align="center">
  <img src="docs/assets/readme/gallery-jitter-tumble.jpg" width="100%"
       alt="A low view across the gallery's ground floor at dusk: a cloud of tumbling blue and orange cubes hangs above a shape-catalogue console, with a bough of the central tree sweeping overhead, a glowing portal arch and rainbow lattice railings behind, and the tiled floor reflecting it all.">
</p>

<p align="center">
  <em>Real frame from <a href="worlds/gallery/README.md">the Gallery</a>—Puck's four-storey live test world. Every arch, branch, glass railing, console, and floating cube is defined in plain-text <code>.puck</code> files.</em>
</p>

## The Gallery, in code and frames

Every code snippet below is **complete, valid `.puck`**—you can save any of them to a file and compile or test it directly with the Puck CLI.

### 1. One signed-distance shape for both rendering and collision

See that cloud of floating orange and blue cubes hovering over the console in the screenshot above? There is no 3D mesh file behind it. It is two boxes and one spatial-grid operator—save this as `floating-cubes.puck` and check it with `puck lint floating-cubes.puck`:

```puck
schema: "puck.world.definition.v1"
documentId: "floating-cubes"

prototypes {
  prototype "tumbled-cubes" {
    document {
      schema: "puck.creation.v2"
      name: "Tumbled cubes"

      // Material 0 = orange, material 1 = blue.
      palette [
        { color: "#E07A2E", roughness: 0.45 }
        { color: "#2B7BD9", roughness: 0.45 }
      ]

      // 1. Start with one 7 cm cube (scale is half-extents), repeat it on a 20 cm 3D grid,
      //    tumble each copy randomly, and pick between materials 0 and 1 per cell.
      shape Box "cubes" {
        material: 0
        scale [0.035, 0.035, 0.035]
        domain [
          jitter(spacing: [0.2, 0.2, 0.2], amount: 0.05, seed: 19, tumble: 1, flavor: Blue, materialVariants: 2)
        ]
      }

      // 2. Intersect that infinite grid with a 1 m bounding cube floating 1.2 m off the floor.
      shape Box "bounds" {
        material: 0
        position [0, 1.2, 0]
        scale [0.5, 0.5, 0.5]
        blend: Intersection
      }
    }
  }
}

placements {
  placement "sculpture" {
    prototype: "tumbled-cubes"
    position [0, 0, 0]
  }
}
```

No Blender/FBX export, no hand-placed instances, and no separate physics hull. The GPU bakes this math into meshes on Direct3D 12 or Vulkan (`Puck.SdfVm`), while the server evaluates the exact same distance field in fixed-point math (`Puck.SignedDistance`) for physics—so what you stand on is always what you see. (See the full Gallery exhibit in [worlds/gallery/shapes.puck](worlds/gallery/shapes.puck).)

### 2. Every thing is a peer world—walk across with no loading screen

<p align="center">
  <img src="docs/assets/readme/gallery-mirror-portal.jpg" width="100%"
       alt="A row of portal frames along the Gallery's third-floor wall, each rendering a live view; the nearest reflects the default character in their power suit standing before the tree's canopy.">
</p>

Each frame along the wall above is a live doorway into another angle or another world. You can also place two worlds side by side across a seamless border—save this as `courtyards.puck` and run `puck compile courtyards.puck`:

```puck
// A reusable room template with a 12 m × 8 m floor and a spawn point (real SI units).
module courtyard(origin: Point) {
  ground floor { center: origin size [12m, 8m] }
  spawn arrival { at: origin + [0, 0, 4m] yaw: 90deg }
}

// Compile two separate worlds—each runs its own simulation and can live on a different machine.
world west = courtyard(origin: [0m, 0m, 0m])
world east = courtyard(origin: [12m, 0m, 0m])

// Stitch their meeting edge into a live border: walk from west into east with no loading screen.
border west.floor.east, east.floor.west { height: 6m hysteresis: 2m }
```

Portals (`door`) work the same way across distant rooms or hosts. Because **every world is an independent authority**—whether it is a zone, a card table ([card-table.puck](worlds/debug/labs/card-table.puck)), or a visiting player's character ([character.puck](worlds/standard/character.puck))—no single central server has to be trusted by everyone. Each world decides its own rules, hides private state (like another player's cards), and sets its own admission rules for visitors.

### 3. Game rules are readable data—with deterministic tests built right in

Game logic lives beside world state in `.puck` rather than hardcoded in engine C#. Here is a tiny version of how the Gallery's elevators ([lifts.puck](worlds/gallery/building/lifts.puck)) handle floor calls—complete with an inline unit test. Save this as `elevator.puck` and run `puck test elevator.puck --reproduce`:

```puck
schema: "puck.world.definition.v1"
documentId: "elevator"

let cars = ["north", "south"]
let idle = -1

state {
  world {
    // Compile-time `for` loops expand into one cell per car—zero runtime loop cost.
    table callFloor capacity(auto) {
      for car in cars { [car] = idle }
    }
    table targetFloor capacity(auto) {
      for car in cars { [car] = 0 }
    }
  }
}

// Evaluated on every fixed simulation tick for each car with a pending floor call.
rule "accept-call" {
  forEach: callFloor
  local requested = callFloor[$each]
  when requested != idle
  mode: Level
  targetFloor[$each] = requested
  callFloor[$each] = idle
}

// Deterministic tests live right next to the rules—no engine mocking required.
test "calling the north car to floor 0 leaves the south car alone" {
  given {
    targetFloor.north = 2
    targetFloor.south = 1
    callFloor.north = 0
  }
  when {
    ticks 1
  }
  expect {
    targetFloor.north == 0
    targetFloor.south == 1
    callFloor.north == idle
  }
}
```

Simulation runs on fixed-point math (`Puck.Maths`), seeded random streams, and per-tick input snapshots, so the same document and inputs reproduce bit-identical state across machines and GPU backends for replays, lockstep, and cross-server transfers. Presentation (rendering, shaders, audio, UI) stays free to use floating-point math and improve visually without chasing byte-identical pixels.

### 4. One engine, many genres—plus retro consoles running inside the world

<p align="center">
  <img src="docs/assets/readme/gallery-tree-nave.jpg" width="100%"
       alt="The Gallery's nave seen from an upper balcony: a sculpted SDF tree with a spiral stair climbs three floors of teal arches under a glass skylight, with ground-floor exhibits below and the glowing Humble Gaming Deck console bay on the second-floor mezzanine.">
</p>

Look at the glowing **Humble Gaming Deck** bay on the second-floor mezzanine to the right: Puck includes deterministic 8-bit and 32-bit console cores (Game Boy, Game Boy Color, Game Boy Advance, and NES—the GamingBrick machines) that players walk up to and play in-world, with save states and forks. You can even compile a native 1989 Game Boy ROM straight from `.puck`—save this as `scroll.dmg.puck` and run `puck compile scroll.dmg.puck`:

```puck
schema: "puck.cartridge.v1"
target: "dmg"      // Original 1989 Game Boy (DMG) hardware
title: "SCROLL"
gameCode: "SCRL"

// Four Game Boy monochrome shades in 15-bit RGB (white, light grey, dark grey, black).
let shades = [32767, 21140, 10570, 0]
palettes { background [shades], object [shades] }

// Four solid 8×8 pixel tiles (one per shade), arranged as 4 vertical stripes on a 32×32 tile map.
tiles: map(range(0, 4), shade => {
  name: $"shade{shade}"
  pixels: map(range(0, 8), row => $"{shade}{shade}{shade}{shade}{shade}{shade}{shade}{shade}")
})
map: map(range(0, 32 * 32), cell => floor(cell % 32 / 8))

// Advance the hardware horizontal scroll register by 1 pixel every frame (wraps cleanly at 256 px).
variables [{ name: "scroll", initial: 0 }]
arrays []
screens []
sprites []
layers []
raster []
sounds []
scrollX: "scroll"
scrollY: "0"

rule "scroll-bars" {
  scroll += 1
}
```

The exact same engine and standard library power completely different game genres—all authored in `.puck` with zero genre-specific C#:

- **4-player arena brawler:** [Lanternfray](worlds/concept/lanternfray/README.md) (`--world worlds/concept/lanternfray`)
- **Real-time strategy:** [Ambertide](worlds/concept/ambertide/README.md) (`--world worlds/concept/ambertide`)
- **Turn-based hex tactics:** [Hearthlight](worlds/concept/hearthlight/README.md) (`--world worlds/concept/hearthlight`)
- **Side-on exploration, moons & tabletop:** [Undermoon](worlds/concept/undermoon/README.md) (`--world worlds/concept/undermoon`), [the Moon](worlds/moon/README.md), and Chess, Go, Checkers, Backgammon, Reversi, Sudoku, and Cards in [`worlds/standard/`](worlds/standard/README.md)

## How Puck compares

| Dimension | Conventional engines | Puck |
|---|---|---|
| **Content format** | Binary scenes, prefabs, external 3D meshes | Plain-text `.puck` documents compiled to validated JSON |
| **Geometry & physics** | Separate render mesh and collision hull | One SDF program → GPU-baked meshes + fixed-point CPU contact |
| **Simulation** | Floating-point ticks tied to one process | Fixed-point `Puck.Maths` + seeded streams → bit-identical replays |
| **Multiplayer** | One central authoritative server per game | Peer-interconnecting worlds (zones, tables, characters) with local trust & disclosure |
| **Where it runs** | Desktop/console binary | Same world authority runs desktop, headless, Orleans silo, or browser WASM |
| **In-world screens** | Pre-rendered video or fake UI textures | Live portal views, shader graphs, and deterministic GB/GBC/GBA/NES cores |

## Play it

Open the [download page](https://puck.byteterrace.com/official/releases/player/index.html) on the machine you play on, download its one file and open it. Nothing else has to be installed.

- **Windows 11:** `Install-Puck.exe` installs Puck, adds it to the Start menu and the desktop, and starts it.
- **Steam Deck and other SteamOS machines:** in Desktop Mode, download `Install-Puck` and open it from the Downloads folder. When the desktop asks whether to start it, press Continue. Puck installs and puts itself in your Steam library; back in Gaming Mode it is there.
- **Other Linux desktops:** the same file adds Puck to the application menu (a desktop that does not offer to start it needs the file made executable first, under its properties).

Puck keeps itself up to date, plays without a network, and goes back by itself when an update does not start. Your characters, worlds and settings stay through all of that, and through an uninstall. If something goes wrong, [the installer's page](src/Puck.Launcher.Setup/README.md) says where the logs are and how to send them.

## Try it

To build and change it, you need the .NET SDK pinned in [global.json](global.json), a Direct3D 12 or Vulkan GPU, and the DirectX Shader Compiler (`dxc`) on your `PATH`. From the repository root:

```powershell
# Build and open the Gallery interactively:
dotnet build src/Puck.World/Puck.World.csproj -c Release
dotnet run --project src/Puck.World -c Release --no-build -- --world worlds/gallery

# Or inspect the exact same world headless from any terminal:
'world.status' | dotnet run --project src/Puck.World -c Release --no-build -- --world worlds/gallery --devices none --headless --exit-after-seconds 3
```

The first boot bakes and caches the Gallery's meshes; later boots reuse the cache. See [Build and run Puck](docs/getting-started.md) for setup details and live editing, and the [World guide](src/Puck.World/README.md) for launch options and console commands.

## Start here

- **Players & explorers:** Boot [the Gallery](worlds/gallery/README.md) or any [concept world](worlds/concept/README.md). Puck runs on Windows and Linux targeting highest quality (local or remote authority) at **60 FPS** on an RTX 4070 (2560×1440), **60 FPS** on an RTX 2060 and Steam Machine (1920×1080), and **45 FPS** on Steam Deck.
- **World & game authors:** Read [writing `.puck` files](worlds/README.md), browse reusable controls, cameras, portals, and tabletop games in [`worlds/standard/`](worlds/standard/README.md), check the [Puck DSL reference](docs/reference/dsl.md), or iterate quickly in [the labs](worlds/debug/labs/README.md).
- **Engine programmers:** Read the [engine overview](docs/overview.md), [project map](docs/project-map.md), [rendering manual](docs/rendering/README.md), [emulation manual](docs/emulation/README.md), and [contributing guide](docs/contributing.md).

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

A world's documents compile into one validated definition. Its authority steps that definition in fixed ticks: rules update state, bodies collide with the same signed-distance field the renderer draws, and hosted consoles run alongside. One protocol carries snapshots out, commands in, and bodies and claims across peer worlds—whether the authority runs in-process, headless, in an Orleans silo ([`Puck.World.Silo`](src/Puck.World.Silo/README.md)), or in a browser tab.

## Status & packages

Puck is pre-release with no external consumers yet; formats, schemas, replay tapes, and APIs evolve freely whenever the design improves. Packages are named `ByteTerrace.Puck.*` (with `Puck.*` assemblies and namespaces), and each ships with its own README and license files.

See [acknowledgments](ACKNOWLEDGMENTS.md) for the work Puck builds on and the [branding guide](branding/README.md) for using the Puck mark.

## License

Puck is open source under the [Apache License 2.0](LICENSE.md). You can use, change, and redistribute it, commercially or not, under that license.

The firmware for the GamingBrick consoles is clean-room original work written from public hardware documentation with no retail BIOS image or code; it is dual-licensed under Apache 2.0 or MIT so it can travel with homebrew and other emulators. Third-party components keep their own licenses as listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
