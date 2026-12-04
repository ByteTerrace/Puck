# Open plan items

The work that is ready to schedule, as work packets: each packet is one lane's
worth of work with one cause or one area. [Next](#next) ranks the packets the
next integration batch takes, [beside the queue](#beside-the-queue) lists what
runs next to it without a rank, and [owner decisions](#owner-decisions) holds
every call that waits on the owner. The phase-scale work of each programme
lives in its plan; [the plans index](README.md) names every plan.

How the file stays usable:

- **Filing a finding places it.** A review finding, a lane's leftover or a
  walkthrough flaw goes into the packet that shares its cause or area, as the
  defect, its failing case and the next action, with its symbol or file and
  its severity (`[high]`, `[medium]`, `[low]`). With no such packet, open one.
  A finding never sits in a list of its own.
- **Next is one list.** Each line names one packet and its severity. The lead
  re-ranks the whole list at each integration batch, by payoff with anything
  high first, and never prepends a second order. A plan states what its steps
  depend on, never a rank among the programmes.
- **A packet opens with its owner, its severity and its next action.** Where a
  plan owns the programme, the next action names the plan's step, and the
  packet holds only the defects and leads the plan does not own.
- **A packet names the structural answer, at scale.** Where a system's shape
  is the limit, its item names the replacement, and tuning that system comes
  after it (AGENTS.md, "Change is the default"). Every packet is read through
  one question: what does this become with hundreds of bodies and a hub of a
  dozen live worlds? An answer that holds only for the debug world as it
  stands today is not the answer.
- **A finished packet is deleted, not ticked**, and a closed item with it.
  Before deleting, move the durable fact it carries (a cause, a hazard) to its
  owning home (AGENTS.md rule 9). History, one machine's readings and who
  found a thing go in the commit that files or closes it.
- **An owner call goes to [owner decisions](#owner-decisions)** with both
  sides in a sentence each. A ruling the owner has made goes to its owning
  home, never here.

## Hand-off

The lead orchestrates on the integration branch `lead/winter`, and every lane
lands there. The next lead rewrites this section when it hands off. A new lead
can act from this section and [Next](#next) alone.

### Start here

**The focus (the owner's ruling)** is four areas: networking, cross-world
composition, the `.puck` language's quality and ergonomics, and general
health, where every bug or fundamental flaw found is fixed at its cause with
the engine's long-term health and performance in mind
([AGENTS.md](../../AGENTS.md#change-is-the-default)). The current wave's goals
are in [the wave plan](wave.md). Within the focus:

1. **The ship path, part of networking:** [the release](#the-release) on
   Azure with its cache sets, then each partner on a clean player install
   running alone and against the hosted authority. Tests stay suspended (the
   owner's ruling), so a red test is a defect fixed at its cause, never a
   release gate.
2. **Networked play** (M1 and M2, [Next](#next) item 4): a seat on another
   machine plays the gallery root as it plays locally, a hosted world
   delivered whole to a client, generated replication records,
   [a multi-seat client](#a-multi-seat-client), the bot-crowd verb, and the
   [security review](#security-review)'s withdrawal door before the hosted
   world admits anyone. The seat counts are the owner's ruling. A world
   takes one to four local players in split screen on one machine, and one
   to many networked players. Each server has its own limit, not yet known.
   A packed capital city in a large MMO is the aspiration for that limit,
   so it is a scaling target, not a fixed number. The two combine fully:
   split screen works in networked play, so one to four seats on one machine
   join a hosted authority together, each with its own pane, alongside
   everyone else on that server. The official world meets all of it.
3. **Cross-world composition:** the moon world as its own package, avatar
   modules that travel (item 16), and transfers and federation. Portals from
   the gallery to the labs wait for world linking, which the owner and agents
   will pair on (the owner's ruling).
4. **The `.puck` language:** its quality and ergonomics. Spellings that help
   authors stay and lower to one canonical form (AGENTS.md, "Ergonomic is
   optimal"); a row's kind may be written as an annotation (`table x: Fixed`)
   or with `toFixed(...)`, and only a contradiction between them is refused.

**What the three machines are proving (the owner's ruling):** the worlds
concept, for real. Modules are flexible and reusable by different authors,
engine flaws met along the way are fixed at their cause with no workaround,
and long-term performance and scalability are weighed in every change. The
proof of a module is two worlds by different authors composing it
differently: the official world and a fresh debug world both import the
gallery package, each changing it as it needs. Each stands alone: a world
composes the gallery's exported modules by import and makes its own
world-level choices (namespace, seats, bodies, admission, sky), and never
bases on another world. A missing piece is a missing module export, added to
the module. Only a variant or test of one world bases on it.

**The old debug world has moved to `experimental/debug-world/`** (the owner's
ruling): it is kept only as reference, and the fresh debug world
(`worlds/debug/debug.puck`) stands alone on `../gallery/set`, composing the
gallery's modules and the standard alongside `worlds/official/official.puck`
and the labs under `worlds/debug/labs/`. Nothing in `src/`, `tests/` or
`worlds/` imports from `experimental/`.

General health covers memory and state handling ([Next](#next) item 8,
[residency](#residency-and-streaming), the scratch context), frame time,
bake time and looks: each is fixed at its cause when work exposes it, never
run as its own campaign. Before a finding or a partner's report becomes a lane, the
lead checks it against this list. The newest report doesn't set the order.

**To continue where the last lead stopped**, in order. Every session,
lead or partner, may be fresh and on a new account, with nothing carried
over but this repository:

1. Fetch, check that the main checkout holds no unpushed work, and detach
   it at `origin/lead/winter`, so the session reads the current rules; work
   from a worktree on `lead/winter` (a partner works on its own branch).
   Then read AGENTS.md, load the orchestration skill and read its
   [work as one team](../../.claude/skills/orchestration/SKILL.md#work-as-one-team),
   the process this team runs by. Find your machine in
   [the partners](#the-partners) table (the RTX 4070 machine is the lead),
   find the other sessions with `ListAgents`, and start your machine's first
   moves in [the wave](wave.md).
2. Work from [the wave plan](wave.md), already written: its three goals and
   each machine's first moves, which every lead starts without waiting to be
   briefed. Name the landing times in your first message to the partners,
   and land in fixed windows with one combined check.
3. Three lane branches stopped mid-work at an owner's reset, each ending in a
   WIP commit; none was rejected:
   - `lane/withdrawal-door`: its finished first commit (a scene proof stands
     only in the generation it was issued under) has landed; the withdrawal
     reset in its second is started but unbuilt, and the hosted world admits
     no one until it is done.
   - `lane/quiet-readings`: quiet stamps on timing readings and shared lease
     reads, tied to `puck measure`, so the verb review (step 5) decides it.
   - `lane/dsl-defects`: eleven compiler and printer fixes and a decompile
     fix. It conflicts with the tip on a row's kind annotation, which the
     owner settled: both `table x: Fixed` and `toFixed(...)` are accepted and
     lower to one form, and only a contradiction is refused. Land its fixes on
     that rule, dropping any the transpiler work since already covers.
4. Fix the defect the last windowed boots of the gallery found, which the
   owner agreed after talking it through:
   - **The menu rules are refused every tick** (`world.rule.failures` counts
     thousands of `MutationRejected` within minutes). Per-player rows mint a
     player's cell on its first write, and growing a row re-lays out the whole
     arena: `StateArena.ReservationWork` prices that at about 1.6 million units
     in the gallery, `WorldRuleHost.AdmitGrowth` doubles it for rollback, the
     growth is refused, and the rule retries every tick. The fix at the cause
     makes growth cost what it adds: growing one row touches only that row,
     never relocating every column. Reserving room for the player ceiling at
     layout can then be an authored option, not the fix. Then check that a
     `row[$each]` text row mints per body in the live gallery.
   - **The moon world is its own package** (the owner's direction), owned by
     neither the gallery nor the debug world: the moon world, rebuilt from its
     prior art in `experimental/debug-world/`, and the shared frame now in
     `worlds/gallery/moon-frame.puck`. Worlds that show the moon link it as a
     destination. The gallery's own moon view was removed (the owner agreed),
     since the gallery links no other world until world linking.
5. An agent goes through the `puck` verbs: keep what the team uses (`test
   --reproduce`, `compile --validate`, `docs links`, `lease`), and delete
   what does not pull its weight with its docs and tests, fixing AGENTS.md
   and orchestration wherever they rely on a deleted verb. `puck measure`'s
   queue held only failed, withdrawn or old answers, and `puck landing
   handback` went unused.
6. Read the Azure release run started on the final tip, fix what is red, and
   push to `main` when it is green. The host release ships only the official
   package ([the release](#the-release)). Then work [Next](#next) inside the
   focus, judging changes in motion with the
   [gallery benchmark](benchmark.md#what-the-lead-runs).

**Proof.** [The debug world's standing](../../AGENTS.md#pucks-purpose) puts
proof on the gallery, the official world, the fresh debug world and the labs.
The
[gallery benchmark](benchmark.md#what-the-lead-runs) supplies the routes.

**Lanes.** AGENTS.md sets the limit (three lanes on the lead machine, two on
each partner), Codex and Antigravity counted with Claude and given coding
lanes as well as reviews. The non-Claude lanes
alternate between Codex and Antigravity, and orchestration holds the
[Codex](../../.claude/skills/orchestration/SKILL.md#codex-lanes) and
[Antigravity](../../.claude/skills/orchestration/SKILL.md#antigravity-lanes)
launches and [the main checkout](../../.claude/skills/orchestration/SKILL.md#the-main-checkout)'s
fast-forward before each fan-out.

**Where things stand.** `lead/winter` is pushed with every finished lane merged.
The gallery root, `worlds/gallery/gallery.puck`, reads as follows. These
readings are this hand-off's baseline, so the next lead has a starting point
to measure against; one machine's readings belong in commits otherwise
(AGENTS.md rule 9), and each hand-off replaces them with its own.

RTX 4070, 2560×1440, D3D12, warm:
- **Settled:** about 11 ms of GPU work a frame at 85 % clock, 0 missed
  refreshes in 600 frames. Per pass: views-filter 2.3, views 2.2,
  surface 1.8, resolve 1.4, views-probes 1.1 ms.
- **Moving between stations** (five `gallery.next` jumps with walking):
  189 missed refreshes in 750 frames, worst frame 331 ms, 11 garbage
  collections pausing 167 ms, produce max 158 ms.
- **Boot:** first frame 12–19 s; lit 73–94 s, almost all of it waiting on
  the probe worker.
- **Device memory:** 2.7 GB held, 3.6 GB peak. Shadow layers about 370 MB
  (three of 101 MB plus a 67 MB spare). Screen-size targets about 650 MB.
  Probe hit cache 143 MB, program 138 MB, mesh region 216 MB.

RTX 2060, 1920×1080, developer build:
- **Gallery GPU time:** about 63 ms on current runs (far over the 16.7 ms bar),
  with 95 missed refreshes in 600 settled frames from probe and bake jobs
  overrunning their service deadline (29–36 ms fences).
- **At the glass:** half rate, GPU-bound, 1.77M glass triangles all at
  collapse level 0.
- **`views` at night:** about 2 ms by day and about 12 ms at night at the
  spawn on the earlier reading. The day cycle lasts 24 minutes, so an apparent
  growth with uptime is the night ([Next](#next) item 5 has the details).
- **Boot and warm pipelines:** lit at 365 s on D3D12 in the earlier reading, and
  Vulkan's first frame waited 172 s for the glass, sky-environment, bloom and
  display pipelines (`SdfShadeKernels` now caches per-program specializations
  across warm boots; warm-store boot timings await re-reading).

Steam Machine, RADV (`steam-machine` profile: 1920×1080, 60 FPS, 6 GiB device / 8 GiB host):
- **Gallery GPU time:** 51–61 ms on current runs, led by probes, glass and views.
- **Walking three stations** after `HostThreadClass` lowered the bake workers:
  p99 25 to 41 ms and one to four missed refreshes each. Before them the
  primitives station's bake starved the frame thread.
- **Device profile:** `steam-machine` in `worlds/standard/quality.puck` sets
  its bar at 60 FPS at 1920×1080 with 6 GiB device and 8 GiB host memory.

Older readings that still frame the bars:
- **City simulation** (`experimental/debug-world/city.puck`, prior art, 1,920 citizens and 100
  vehicles, headless): the quiet RTX 2060 read about 22.5 Hz against 30
  before the CPU work on the authority's step ([the CPU frame](#the-cpu-frame),
  items 3 and 14), and has not been read since.
- **The moon:** the round trip flew only in the old debug world (prior art),
  and not continuously: the valley's exposure blew out above about 1,500 m,
  the valley dropped out of view below at the seam, and the crossing stalled
  ([the trip to the moon](valley-and-moons.md#the-trip-to-the-moon)). The
  moon package (the wave's goal 3) rebuilds it.
- **The last release on Azure** predates every change of this campaign. The
  player channel is held with no mesh cache set ([the release](#the-release)).

### The partners

Two partner machines own full areas and validate and benchmark changes so the
lead machine's GPU is not the bottleneck. Each is a remote Claude session the
lead messages by name (`SendMessage`). Sessions can start on new accounts
with new names, so a lead finds them with `ListAgents` by the machine each
names, and the session names below are the last ones seen. Nothing in the
plan depends on an earlier session: every lead works from this file and
[the wave](wave.md).

| Session | Machine | Owns and use it for |
|---|---|---|
| `puck-mmo-desktop-2060-remote` | the RTX 2060 machine | the state and arena areas end to end; each pushed tip checked against the weaker target's own bars from its clean player install; windowed runs and benchmarks against the RTX 2060's own bar (60 fps at 1920 by 1080), look reviews, and code of its own on its own branch ([partner machines](../../AGENTS.md#the-bars)) |
| `puck-mmo-steam-machine-remote` | the Steam Machine (SteamOS, AMD RDNA 3 through RADV, Vulkan only) | the networking and wire areas end to end, client/server play included; each pushed tip checked on Linux, AMD and RADV and joined to the lead's authority as a remote client; bringing Puck's GPU path up on it; runs and benchmarks on Vulkan, AMD and Linux beside the 2060 |

The Steam Machine is the first machine to run Puck's GPU path on Linux, on AMD
and on RADV, so platform bring-up hurdles it meets come first
([AGENTS.md](../../AGENTS.md#the-bars)). Each one is an engine or tooling
defect fixed at its cause. Its own device profile (`steam-machine` in
`worlds/standard/quality.puck`) sets its frame and memory bars directly.

Each partner's goal this session is a clean player install that runs both
alone and joined to a remote host. Until it does, the partners take their
baseline readings of `worlds/gallery/gallery.puck` from a local Release
build of the integration branch, labelled as developer builds.

A partner verifies the pushed tip after each landing, never individual
branches ([work as one team](../../.claude/skills/orchestration/SKILL.md#work-as-one-team)).
A before-and-after reading is taken under the same conditions,
with the clock, the render scale and the settled state recorded. A partner
cannot see the text of the owner's permission prompts.

**How every partner session works** (the owner's rulings; AGENTS.md holds
the full text):
- **Proper fixes only, with no rush.** A partner takes no workaround,
  stopgap, scratch copy of the tree, by-hand substitute for a refused tool,
  or loosened test. When the proper mechanism is missing, the partner builds
  it or waits for it. When a workaround looks warranted, it asks the lead
  first and does nothing until the lead answers. A partner once packaged the
  gallery by copying `worlds/` with the debug world deleted, and booted an
  authority by hand when its MCP start was refused. Both were reversed.
- **Work inside the focus** (Start here, above, and [the wave](wave.md)).
  Before acting on a finding, check it against the wave's goals; a flaw found
  along the way is fixed at its cause under general health.
- **Timing only under a quiet lease.** A reading taken without one is marked
  "no verdict".
- **Never compile, validate, boot or test `experimental/debug-world/`** or any
  other quarantined world under `experimental/`.
- **Edit tracked files with the edit tool**, never with shell writes.
- **Lanes:** each partner runs up to AGENTS.md's partner cap. Every lane
  branches from the integration tip, except one whose brief names a
  dependency on another unmerged lane: it starts from that lane's branch, and
  the two land in the same window, so no unnamed work rides along (an
  always-on arrival ground test once reached the tip unnoticed through a
  tooling branch built on the arrivals branch).
- **Answer the owner's questions** before acting on them.
- **The working branch:** each partner keeps the integration branch
  `lead/winter` checked out and builds its own work on `p2060/*` or
  `steam/*` branches, which it pushes only when the lead asks.

**Where each partner stands:**
- **RTX 2060:** the M1 consumer leg. Its player build takes the official
  world package (`worlds/official`, below), joins a hosted authority and
  reports every red step on the join path. Its `puck` MCP server runs an old build that
  speaks lease protocol 7, so `puck_world_start` is refused there. Keeping
  each machine's CLI and MCP installs current as the code changes is the
  agents' job, never the owner's (the owner's ruling). The front is meant to
  follow each new Release build of `src/Puck.Cli` by itself (the puck-world
  skill, "Changing the adapter"), so a front still answering protocol 7
  after a fresh build is a tooling defect to fix at its cause, not an
  approval to ask for. Its
  openings change (level-3 painting openings feed the irradiance volume)
  is merged; its before and after timings were taken outside a quiet window
  and wait for a quiet re-reading.
- **Steam Machine:** client/server play. `--authority-namespace` is merged,
  and so is the wire-records lane (generated wire codecs for every checkpoint
  section, a domain cap on every list, and the seat's own body sent as its
  difference from the continuation the owner holds); its verification runs (a
  headless boot of the gallery root, `worlds/gallery/gallery.puck`, a
  checkpoint round-trip state hash, own-body prediction over a remote seat)
  are the lead's. A loopback join of the gallery root showed four red steps.
  Two have merged fixes that no live join has confirmed yet: a remote human
  now arrives at the world's seat spawns rather than its origin, and the
  client draws the gallery once its routed scene has baked, now that its own
  boot world's residency parks like any other. Driving still moved the remote
  body almost nowhere, and a plain `--connect` without the namespace was
  refused.
  The self-admit work is merged; the workarounds it left (filtered mesh runs
  composing before admission, and a `lease quiet` that cannot hold an
  MCP-started World) are proper-fix work.

**The official world.** `worlds/official` stands alone on the gallery's set
and composes the gallery package's modules by import
(`worlds/gallery/building/root.puck`'s `galleryStand`, as the gallery's own
entry does). It declares `host.authorityNamespace`, seats one to four local
players in split screen (the standard player's per-seat-count layouts), sums
its own body capacity and admits up to `officialVisitors` networked visitors
through the standard visitor row, each granted Control over the toybox decks
by screen name, its handhelds' screens, the shape displays' consoles and the
game stations' tables (`galleryVisitorControls`). A visitor rents a handheld
and takes a torch from the same device pools a seat does. The release
builds, caches and hosts it. Still owed are the runs that show it plays as it
reads: a headless boot, four seats in process, four seats joined to a hosted
authority, a visitor engaging a toybox screen by name, and a visitor renting a
handheld and switching on its torch.

### The gallery's per-pixel cost and its leads

Read every GPU timing with the clock and the render scale beside it. A light
scene under vsync lets the driver lower the clock, so its passes read high
([rendering](../../.claude/skills/rendering/SKILL.md) has the 80 % rule). The
Moth lab renders with automatic scaling and the gallery renders native, so pin
the scale (`world.render-scale pin <s>`) and record it; `resolve` and
`composite` run at output resolution and do not fall with it.

**The gallery's per-pixel cost.** An earlier reading on the RTX 4070 (D3D12,
2560 by 1421, native, about 2.9 GHz, sky pinned at day 0.5, settled, ms per
frame). The settled gallery now reads about 11 ms of GPU work, so the table
shows the shape of the cost, not its size.

| Shot | surface | views-filter | views | views-probes | glass (raster, probes, shade) |
|---|---:|---:|---:|---:|---:|
| hall | 2.4 | 2.6 | 6.1 | 1.0 | 0.4, 0.6, 0.8 |
| atrium | 2.4 | 2.6 | 6.5 | 1.0 | 0.3, 0.3, 0.4 |
| toybox | 3.1 | 2.6 | 7.1 | 1.4 | 1.0, 0.8, 1.7 |
| east end | 2.3 | 2.8 | 4.8 | 1.2 | 0.6, 0.5, 0.7 |
| bay (stained glass) | 3.1 | 2.4 | 5.2 | 1.2 | 4.0, 1.2, 4.2 |

`resolve` adds about 3 ms and `composite` about 1 ms at every shot. Switching
whole gallery modules off live (`gallery.module <name> off`) moves the world
node by at most about 2 ms, so the cost is the pipeline's fixed per-pixel work,
not content. The code sites, from the kernels: four passes re-read the
full-resolution visibility buffer (surface writes it, views-filter loads a 16 by
16 tile per 8 by 8 group, views re-reads it per pixel, resolve loads a 12 by 12
tile); views walks the lights per pixel after a flat per-tile cull; resolve's
8-phase window and tile load are rebuilt
([reconstruction](frame-budget.md#reconstruction)) and unread since. The
[frame budget](frame-budget.md) holds the design and its steps. A fused views
and filter pass measured slower (one heavy kernel lost occupancy across the
program-specialized jobs), so it is not a design to resume.

**The suit swap.** A body keeps only its own avatar's forms resident
(`WorldCreationInstances.Forms.cs` filters switching choices by the worn look's
avatar module, so visiting avatars keep no foreign forms resident); a swap
between those kept forms composes no program and bakes nothing, and forms built
of shared parts share their meshes. What a swap still costs is the hand-over:
two forms' rows restaged and the shadow cascades redrawn for the changed body.
Its windowed check is in the [verification debts](#verification-debts).

**Engine flaws seen in the gallery, still open:**
- the entrance's haze, the blocky reflection inside its doorway and a floating
  black blob seen through it;
- views reading the irradiance volume's relights before they finish
  ([illumination](illumination.md#after-the-gpu-trace) owes the published
  table);
- the glass lookup's history still reads only at an equal render grid
  (`sdfProbeHistoryReads`), since the glass pool's tiles are numbered by this
  render's grid; a view's own lookup reads across a grid change. Measured on
  the opaque lookup, losing the history cost about 0.2 ms a grid change, so
  this is small.

**Continuity across a program restart.** A restart pairs each new group with
what it is, not with what stood at its selector
(`SdfMeshPathBake.Predecessors`), and each group's meshes name its own
materials at one offset (`SdfMeshNumbering`)
([the bake reference](../../.claude/skills/rendering/references/mesh-bake.md)).
Still open: an edit that reorders a creation's materials renumbers its groups'
meshes, which leave the frame until their triangle materials land. The fix is
meshes numbered by place with a per-draw material map in the draw records,
which changes the mesh library's variants and the store codec; it goes to the
mesh store's owner.

**Memory against the 8 GiB host bar.** A D3D12 device allocation is charged to
the process's commit, so device bytes count against private bytes one for one
(gallery: about 8.5 GiB private, of which about 5.6 GiB driver-mapped device
memory). A code audit's cuts are built and each owes `host.memory families 0`
and `world.residency` readings before and after: the cascade glass extinction
word (`sdfShadowOpticalAccumulate`), unread anchors giving their layers back
(`SdfWorldShadows.AnchorKeptUploads`), the 12-byte mesh vertex
(`SdfMeshVertexGrid`), no pooled array on the large-object heap
(`RentedArrays.MaxPooledBytes`), and idle workers returning their heap pages
(`MemoryAccount.ReturnThreadMemory`). Still open:
- Glass sums sized for every tile where only glass tiles are written (about
  250 MB) and the 8-phase history window at 100 bytes a pixel, both the resolve
  lane's storage.
- A triangle's material word is 32 bits in the region at every level, where a
  palette index fits 16 (8 for most meshes, as the store already keeps them): a
  third or more of what the vertices still hold, read through `sdfMeshWord` at
  `SDF_MESH_TRIANGLE_MATERIAL_WORD`.
- Draw records held in several copies: each `SdfMeshRows` row keeps its base
  and its staged draw (`Cell.Base`, `Cell.Draw`), the tables keep their staged
  draws, and the irradiance volume its scene snapshot (`m_snapshotDraws`) and
  the previous scene's draws (`m_diagnosticDraws`). Size it from a reading of
  the draw counts before changing it.
- The probe histories as one world-space cache a residency
  ([the frame budget's options](frame-budget.md#options-weighed)): at the
  current four-pixel cell an allocation is 17 words a cell, about 15 MB at 2560
  by 1440, so a view's two lookups hold about 60 MB in their two allocations
  each, and a nested view a share of that.

### The release

The Azure release is part of networking, and a red run is fixed as ordinary
work; until Puck leaves greenfield the lead deploys from `lead/winter`
whenever that helps, without asking ([AGENTS.md](../../AGENTS.md#pucks-purpose)). It builds, caches
and hosts the official world, `worlds/official` (the deployment's `worldName`
and `CliPaths.OfficialWorld`), which composes the gallery package's
modules. The
hosted store's world identity changed with it, so the first deploy of this
change starts the official world on a fresh store. A deploy recovers from
whatever its predecessor left
([CI](../development/ci.md#world-maintenance-and-recovery)).

The host release ships only the official package. `world host build`
(`WorldHostCommand`) copies `worlds/official` into a flat `worlds/`, so every
official machine, which names its cartridge under `../gallery/cartridges/`, is
hosted with no cartridge (the silo now checkpoints such a machine as empty
rather than refusing). The fix plans the host release from `WorldShipment.Of`,
as `world player` does: every package the composition reads, laid out under
`worlds/<package>/`, with the silo's document directory and the Azure layout
following it.

To run a release:

1. Run the bulk window on the head, and produce each backend's cache set for
   the commit being pushed
   ([the player channel](../development/ci.md#the-player-channel) has the two
   commands). Without new sets the `player` job holds its publish and names
   what to run.
2. Start a validation run on the head:
   `gh workflow run azure.yml --ref lead/winter -f deploy=false`.
3. When that run is green, push `lead/winter` to `main` and
   watch the release to its end. It should deploy, pass the public probe
   (`puck azure test-production` reads the worker's `/healthz` first, so a
   withheld readiness names its reason) and publish the player channel. A red
   step is fixed on `lead/winter` as ordinary work. The hosted dev store is
   scratch and resets at this deploy.
4. Tell the consumer-class partner session to install the release through the
   launcher from the player channel and to run its two legs at its device's
   bar size on both backends: local, and against the hosted authority. Its
   readings are
   `world.device-profile`, `world.quality`, `world.iteration`, `host.frames`,
   `world.gpu-timing`, `world.rates`, `host.memory` and a `gc-verbose` trace,
   over the [gallery benchmark route](benchmark.md#what-the-lead-runs).
5. [Delivery](#delivery-launcher-and-ci) holds what to check on the deployed
   worker afterwards.

### Failing tests to route

Tests stay suspended (the owner's ruling, because agents take them as gospel
and stop refactoring), so these failures gate nothing. Each is still a
defect fixed at its cause under general health. Triage each failure by cause: update a test to
the behaviour it now meets, and delete it only when the behaviour it pins is
gone. Then run full-solution Release verification across the remaining
projects, and push `main` once a bulk window and the Azure release pass.

- `tests/Puck.World.Transpiler.Tests`: the construct-table, generated-name,
  clock-spelling, LSP basis, constant-fold and projection laws.
- `tests/Puck.World.Tests` and the irradiance laws in `tests/Puck.SdfVm.Tests`.
  The irradiance failures include reflection breaks
  (`WindowLow`'s arity, `Layout.Of`, `RefreshLighting`), a stale budget law
  (the 8,192-probe arrival batch against 1–500), and the `Trace` helper
  waiting on `!Settling`, which no longer waits on the history fill.
- Projects that failed in the last per-project Release run:
  - `Puck.Abstractions.Tests` and `Puck.Azure.Tests`, with run errors;
  - `Puck.Analyzers.Tests`: `DoorAnalyzerTests.TheCompilerRefusesAReference…`,
    whose fixture stopped compiling against `Puck.Maths` (rebuild or delete
    the fixture);
  - `Puck.Cli.Bench.Tests`;
  - `Puck.Cli.Core.Tests`: the GPU lease starts a missing `agents-slim`
    executable;
  - `Puck.Cli.Format.Tests`: MSBuild cannot evaluate a scratch file;
  - `Puck.Cli.Gate.Tests`;
  - `Puck.Cli.Laws.Tests`, where that run stalled and was stopped, so every
    project after it is unrun.

### Verification debts

Windowed checks lanes asked for and nobody has run. Run them in one bulk
window on the head: boot each backend once, read every request for that
backend in the one World, and hold new builds while it runs
([tooling caveats](#tooling-caveats)). A packet's own checks stay in the
packet; these are the ones owed now, most valuable first. Every reading names
its window and whether the world was settled.

On the labs and the gallery root:

- **Probe jobs, Shapes lab, D3D12 and Vulkan with debug layers:** the
  overrun label in `host.frames` names its job kind, and the commit and
  hit-cache copies run as compute writes with compute barriers. A label of
  `structure-bottoms` sends the work to Next's background-overrun item.
- **Views with different shadow layers:** a caster moving in one view's near
  layer leaves another view standing.
- **Climbing lab, settled:** `pose.displacements` near zero, and the posed
  line of `world.residency` reaching `buffers=1`.
- **Moth lab:**
  - one `tables.meshIrradiance` move when the history fill ends;
  - no dark plume at the jetpack nozzles or heels while the Moth idles;
  - `volume[n]` standing in `world.cadence status`;
  - boot bake time in `world.iteration` not regressed now that bake workers
    run in the `Background` thread class;
  - the suit swap, settled, with `moth.suit` cycling through every form: no
    `[sdf.mesh-bake] start` line and no program build per swap
    (`world.counters sdf.mesh-cache` `groups-baked` unchanged),
    `world.residency` `forms-handed` one more per swap, and frame times at the
    bar through the cycle; beside it, the dormant forms' groups and bytes on
    `world.residency`'s forms line, and the rest pose the dormant forms write
    while the body moves;
  - the skinned torso group (the waist turning on the breath driver), on
    Direct3D 12 and Vulkan: the skin resident in `world.residency`, its pose
    dispatched, and the joint visibly moving; the CPU mesh audit's folds and
    flipped faces near the lower right harness strap are worth a look while
    there;
  - `world.render-scale auto` keeps the view's storage at the native ceiling
    and prints no `[world.render] allocation-shrink` line unless the device
    pool is past its limit, with no GPU stall about 600 frames later;
  - a program restart: the look-stage walls, the floor and the body through
    `world.reload` of an unchanged document and of an edit to one creation,
    captured each frame after the reload, with `world.residency`'s `handed`
    and `ahead` and `holes` zero on the floor line.
- **An off-view caster's shadow sweeping the floor** leaves no ghost.
- **SDF render-pass laws**, items 10 and 11 below: they are laws, so
  they run now, under `puck lease heavy`.
- **The affine bounds lane's laws**, and its review-only skip review
  (`SdfMeshPathBake.Classify`, `FixedAffineForms`).
- **A long sampled `puck test` run**, to see whether the multi-GB growth the
  RTX 2060 measured survives the search-restart fix: chess-tests read 10.4 GB
  and freecell-tests 6.1 GB before it.
- **`jam-solvers` verification runs:** confirm `StateAdvance.TryNextChange`
  clock-advance resting and dynamics trait non-volatility across
  `camera-on-wall`, `menu-read`, `boot-boost-off` and `lab-sky-hold`, plus
  rule-budget readings.
- **`jam-physics-2` physics lab (`worlds/debug/labs/physics.puck`) readings:**
  settled headless and windowed ball rolling in the trough, load sharing within
  the rest bands, `recovery.puck` fall return, and `body.where` velocity
  read-back.
- **`jam-shade` tree lab (`worlds/debug/labs/tree.puck`):** edit-and-revert
  confirming zero recompile from the parked unit cache
  (`ContentAddressedLruCache`), and pinned-exposure tier stills comparing
  specialized and interpreted shading.

Items 1 to 9 below were written against the old debug world, now prior art
in `experimental/debug-world/`, which is never compiled, booted or validated
(`AGENTS.md`); port any unmoved subject into `worlds/gallery/gallery.puck`,
a lab under `worlds/debug/labs/`, or `worlds/standard/` and run the check there
instead. Items 10 and 11 run in `Puck.SdfVm.Tests`.

1. **The two defects, read again on Vulkan and at the bar's size.** Both were
   read on Direct3D 12 in a window of 1280 by 900 on the RTX 4070.
   - The gallery's wrong exhibit lighting was the irradiance volume stopped
     for good ([lighting](#lighting-and-gi) has what is left of it). After two
     `gallery.go` teleports and three minutes, `world.counters sdf.mesh-gi`
     read twice a few seconds apart shows `gpu-jobs.trace` and `.relight`
     rising and `world.exposure` reads `camera=probes` at
     `gallery.go shape-blend-subtraction`; a volume that stops again reads
     the same job counts twice.
   - The still shimmer did not reproduce
     ([temporal](#temporal-shimmer-and-cadence-flicker)). The recipe: a
     camera that frames no moving body
     (`view.override camera look 27.8 6.3 21.5 25.6 5.6 25.0 55` in the hall's
     level 0), then `world.screenshot <path>.png presented 24` and
     `world.wait captures 30`; the still region's largest per-pixel luma range
     over the burst is the reading, since the report's changed-pixel counts
     include every moving body in frame.
2. **The readings that rank [Next](#next).** On a quiet machine, with no lane
   building:
   - The frame bar:
     `puck lease quiet --wait 600 -- puck benchmark --route gallery --backend directx vulkan`
     (its window defaults to 2560 by 1440).
   - The frame thread, during that route:
     `dotnet-trace collect -p <pid> --profile dotnet-sampled-thread-time`, and
     a second run with `--profile gc-verbose`. The first orders
     [the CPU frame](#the-cpu-frame)'s replacements; the second decides the
     collector's settings.
   - Memory: `host.memory`, `world.residency` and `world.budget` in the same
     World, and `puck host heap --pid <pid>` for the large object heap
     ([memory](#memory-on-the-deck-tier)).
3. **`cpu-frame-2`.** `world.rows check on` reports no mismatch while bodies
   move; standing still at the rate range, `world.counters world.field-queries`
   shows resting feet reusing their probes and `sdf.instances.records.posed`
   counts the records a moving body restages; captures of the Moth's feet on
   a slope and on the stairs (`debug.go stairs`) show them planted.
4. **The hunt 14 lanes.** `world.gpu-timing` (now per-frame milliseconds, stale
   rows marked) at the pool, the valley and the gallery entrance;
   `world.rates` for each shadow entry's `.static`, `.live` and `.held` over the
   route; a portal that a wall hides stays hidden while the camera moves; and
   the nested views' look at render scales 0.75 and 0.5. The paired before and
   after on the RTX 2060 rides its hosted leg.
5. **`part-text`.** A Vulkan boot at `debug.go press`: the slugs carry their
   words and the seated view frames the bench.
6. **`memory-bar`.** Its final-head reading is item 2's memory line; the
   checkpoint keys and trace-judge fixes it carries have not run windowed.
7. **`cache-complete`.** The Vulkan fill and checks, which
   [the release](#the-release)'s step 1 runs anyway
   ([the command](#the-player-builds-cache-sets)).
8. **Carried from earlier windows,** each still owed unless a later change
   removed its subject:
   - `far-shadows`: at the valley rim (`body.pose 0 386 470 0 0 0`) with the
     sun moving, ridge shadows reach the far south walls with no hard
     hand-over line and no swim; `world.rates` reads `shadow-distant.held` far
     above `.rendered`.
   - `light-moving`: `[sdf.mesh-gi]`'s `behind` and relight counts under the
     day cycle at speed; `world.iteration`'s `lit=` after a teleport; valley
     stills at dawn and dusk.
   - `tick-rest`: an idle card or piece wakes when it is touched, dealt or
     moved, and the hall lift carries its riders.
   - `row-identity`: save an `auctionChip` colour, then `world.undo`: it
     recolours and reverts with no full install (`world.iteration`).
   - `withdraw-1-fix`, in the painting wing: `world.revoke <session> observe all`
     shows the fallback colour and `world.grant` redraws.
   - `pose-reach`: the Moth's walk, jump and stop on the gallery's uneven
     ground show no foot pop.
   - `rays`: with hardware ray queries on, `world.rays off` and `on` agree at
     the teal corner (`world.probe`), and `--withhold-gpu ray-query` falls
     back and still converges. Direct3D 12 traced about four times slower
     than Vulkan through the same structures; a PIX and an Nsight capture of
     one trace job on each backend is owed before that gap is named.
   - The edit loops, read with `world.iteration`: a one-colour palette edit
     begins no bake, builds no program and makes one presentation install; a
     form edit bakes only that creation's groups, floor first; and
     `puck test --reproduce` passes over a scenario that reloads mid-run.
   - The background budget: `world.residency`'s `work-budget` follows the
     frame, nothing reads `over-deadline`, and lighting converges through a
     cold bake.
   - The sun and the moon exchanging the shadow roles, as a presented burst;
     the Vulkan teal corner and hall, which Direct3D 12 alone has shown
     clean; and the bard played on a keyboard in a window (hold Y, then I, J,
     K and L on the beat).
   - The field programs' device laws on both backends and Vulkan's pipeline
     statistics for the bake kernel
     ([the plan](field-programs.md#build-order) names them), and a store
     audit of the two stretch exhibits
     (`puck mesh audit --prototype shape-stretch-cut shape-stretch-smooth`).
   - The arrival rows' requests R1a, R1h, R1b and R1c
     ([arrival work](arrival-proportional.md#windowed-r1b-verification-request)),
     and the moving-blend bursts over a whole cycle on every exhibit.
   - A cold bake per backend from a fresh `--cache-dir`, paused and under
     lockstep, reading the `[sdf.mesh-bake] done` line: its counts are the
     reference the next cache sets are checked against, and the 24 tour
     exhibits' stored meshes are audited from it
     ([bake detail](#bake-detail)).
9. **`gpu-frame`: the frame budget's built steps, unread.** One windowed World
   a backend at 2560 by 1440 with `--debug-layers`, bakes and lighting
   settled, `world.cadence off`, `world.rates off`, `world.gpu-timing on`:
   - `world.gpu-timing` at the stage standing, at the hall's level 0 and on
     the lawn, then over `world.benchmark run gallery`: `sdf.world$surface`
     (under 1.2 ms), `sdf.world$views-probes` (under 0.8 ms), and
     `sdf.world$resolve` moving and standing, each beside the frame's total.
   - The shadow classes change no image: `world.rate pause`,
     `world.exposure pin`, `world.debug-view shadow`, a settled capture at the
     hall's east wall and one on the lawn at a tree's shadow edge; then
     `world.shaders.reload` of a scratch copy of the kernel tree with
     `#define SDF_SURFACE_OMIT_SHADOW_CLASSES` at the head of
     `passes/sdf-surface-stage.hlsli`, and the same two captures. The pairs
     are equal, and the reload's `sdf.world$surface` reading is the classes'
     share.
   - `world.residency`'s `shadows` line under the turning day, read twice a
     minute apart: each entry's `blocks…in…` counts rise with its redraws and
     rectangles, and the pass's `recent=` time stays where it was before the
     bounds (the reduction reads 62 by 62 texels a block).
   - `world.counters gpu pass sdf.world$views-probes` over the route:
     `lights-rounded` and `groups-without-extras` read zero, or the frame
     budget's step 10 grows the list and the pool.
   - A presented burst of a fogged silhouette (the valley rim against the
     far wall, `world.screenshot <path>.png presented 16`) on both backends:
     the resolve reads each sample's air from views, so the haze along a
     silhouette holds as it did.
10. **Two render-graph laws wait on one run each.** Both failed after the plan
    changes of the GPU leap:
    - `CadenceRunsExactlyTheChangedClass(palette, both)`: the cadence
      assertion in `SdfPassCadenceLawTests` fails.
    - `PickingCopiesOnePixelOnlyOnDemandAndWaitsForCompletion`: three copies
      where none was asked for in `SdfPassPickingLawTests`.

    Run them by `--filter-method`, with
    `AMovingPointerGetsAnAnswerEveryRoundTripWithOneCopyInFlight` beside the
    picking law, and read the failing assertion before changing either.
11. **SDF render-pass laws.** A rig whose
    irradiance volume never settled used to fail about fifty laws and leave the
    process holding about 15 GB. The stuck term was `worker`: the probe scene's
    root was never uploaded while views stood, which
    `SdfWorldPasses.StageOwedCopies` now stages. `TemporalRig` releases its
    residencies, runtime and feed when its constructor throws, so a failing law
    no longer leaves native storage held. Run the render-pass laws under
    `puck lease heavy` and read what still fails; a law that still waits out a
    volume names its cause in the `settling=` term of `world.probe`.

### Tooling caveats

Each is true until the named fix.

- **An installed global `puck` older than the tree is refused at the lease
  root**, since its lease protocol (`CliLease.Protocol`) differs. Run
  `dotnet src/Puck.Cli/bin/Release/net11.0/Puck.Cli.dll <verb>` from a CLI
  built at the tip, or reinstall the tool
  ([contributing](../development/contributing.md#setting-up-a-machine)).
- **The Azure verbs are an extension**, installed again after a change to it
  ([CI](../development/ci.md#azure-production-deployment) has the command).
- **Two warm windowed Worlds beside each other** await the lead's check of
  the admission profile and the shared GPU lease
  ([the admission check](#cli-and-lease-machinery)). Until it passes, run
  windowed checks in the bulk window.
- **Local Bicep can be older than CI's.** CI's result decides.
- **`world.reload` can answer "source unchanged" after an edit** the source
  watch already took on its own. The answer should name the loop
  (`world.iteration` #n) that took the edit. A probe over the Moth lab's
  import closure found no edit that moved the composed document without
  moving the content pin `WorldReloadDoor` compares. The next occurrence
  should record the edited file and whether the importer's compile reads it.

## Next

The current focus ([start here](#start-here)) overrides this order until the
owner changes it. Milestones running through the list:

- **M1:** official world hosted on Azure and played on the RTX 2060 from a
  launcher player install at the 2060's bars.
- **M2:** four-player split screen on the RTX 4070 joined to one remote
  authority under separate identities at the 4070's frame bar.

### Owner-requested visual defects and labs (top priority)

- **Gallery walk defects:**
  - `gallery-rail-53125-11` (`worlds/standard/architecture.puck`) balustrade
    glass crease has 3 folds and 1 flipped triangle (`puck mesh audit --cpu`);
    fix in the bake.
  - `gallery-display` plinth (`displayPlinth` in `worlds/standard/architecture.puck`)
    shows crease folds/flipped/slivers (`SdfMeshPathBake.ProjectCrease`); fix
    with the walkthrough bake audit.
  - Arcade cabinet reflection streaks in motion (`world.reflections off`
    removes them) and tree barrier glass compositing/smear/outlines; see
    [visual bar](#the-visual-bar) and [temporal](#temporal-shimmer-and-cadence-flicker).
  - Shape-station base teeth: toggle AO, GI and temporal reconstruction to
    locate the pass producing the fringe.
  - Gallery shell cleanup (`worlds/gallery/`): climbing wall short of ceiling,
    stray strip, lifts off walls, pointless railings, debug ship visible.
  - Curvature-driven paint (`surface.curvature`) is flat per triangle
    (`barkFace`, weathering `edge`); provide smooth field or vertex-interpolated
    curvature.
  - `world.screenshot ... presented N` luma report omits settled state; stamp
    whether the world was settled.
  - `world.placements` prints scale as `Puck.Assets.Documents.DocumentScalar`
    (missing `ToString`).
  - `toyboxLibrary` reads untracked checkout `roms/`, breaking worktrees; move
    local content folder to one per-user setting.
  - `SdfFieldFormulas.RotatePlanePoint` reduces angle twice (`Cos` and `Sin`);
    add vector-valued `SinCos` formula node. Also match CPU fixed-point dual
    to GPU local-tap/analytic coverage for polygon/star/path/glyph/ellipse/cell
    noise.
  - Windowed Vulkan World occasionally hangs past the 30 s stop grace
    (`WindowHostPresentation.cs` `RunTeardown`, `vkDeviceWaitIdle`,
    `RetiredBuilds.Drain`); capture stacks on next occurrence.
- **Water feature lab** (`worlds/debug/labs/`, [water](water.md)): stage 1
  visuals (snow, rain, water, ice by day and night, toon aesthetic, concept
  pack in `docs/game/art/`, filling water gaps 5, 6 and 9); stage 2 hydrological
  cycle ported from `experimental/debug-world/water*.puck`.
- **See-through lens lab** (`worlds/debug/labs/lens.puck`): mechanism stands
  (`WorldViewCut`, `SdfViewClip`, `SdfFrameContent.AnticipatedViews`,
  `seeThroughLens`); verify steady cut in motion, ahead-of-cut residency,
  fresh uncovered temporal history, frame bar and server entity disclosure.
- **Companion lab** (`worlds/debug/labs/companion.puck`): lab stands on
  `worlds/standard/companion.puck`; verify the lab book's checks and give the
  carried torch pitched look-at aim (currently fixed 7° below level; reuse an
  existing look-at).
- **Diegetic gallery benchmark walkthroughs & player companion fly-throughs:**
  author the player interaction route and continuous companion stress flight
  over the camera-subjects and cinematic-shot machinery; follow with
  deterministic semi-random POI companion tours judged offline.
- **Dense forest lab** (`worlds/debug/labs/`, [dense landscapes](#dense-landscapes)):
  port from `experimental/debug-world/forest*.puck` with its own benchmark
  route.
- **Side-on lab and mouse hole** (after owner's pair session): authored
  orthographic/long-lens projection, planar motion constraint, crisp platform
  contact and faster-than-30 Hz world tick; then the gallery wall mouse-hole
  portal that flattens the Moth on crossing.

### Ranked engineering queue

1. [high] **Station-arrival hitches** ([the CPU frame](#the-cpu-frame)):
   collect `dotnet-trace` CPU + `gc-verbose` on the gallery route; eliminate
   per-arrival rebuilds and LOH/gen2 spikes.
2. [high, M1, M2] **Client/server play** (Steam Machine partner): green
   [release](#the-release) + 2060 hosted leg ([delivery](#delivery-launcher-and-ci)),
   [hosted world on a client](#a-hosted-world-on-a-client) (visitor station
   `Control`, cross-machine prediction/clock lag, remaining steps in
   [remote-content](remote-content.md)), [multi-seat client](#a-multi-seat-client)
   step 2 onward, and [benchmark](#the-benchmark) `--remote` and 4-seat routes.
3. [high] **Face lights at night** ([lighting](#lighting-and-gi)): re-read
   `views` at night on 2060, bound `SdfScreenFace.Opening` (`m_screenReach`
   still infinite), and fold dim/far static faces into GI alone instead of
   `SdfWorldTables.PackFaceLights`.
4. [high] **Specialization and pipeline caching**
   ([edit to running](#edit-to-running-hot-reload-and-boot)): re-read 2060 warm
   boot times, check whether `cel+ink` still compiles under two identities, and
   verify Vulkan first-frame pipeline wait.
5. [high] **The views chain** ([frame budget](frame-budget.md)): close the
   remaining per-pixel passes (tile lighting, shared visibility reads, nested
   views by footprint, resolve storage).
6. [high] **Residency and the memory bar**
   ([residency](#residency-and-streaming), [streaming-and-memory](streaming-and-memory.md)):
   verify 8 GiB host / 6 GiB Deck/Steam-Machine bars (`host.memory families 0`),
   cut glass sums/history/material-word/duplicate-draw footprints, and finish
   area streaming.
7. [high] **Glass LOD at collapse level 0** ([bake detail](#bake-detail)):
   investigate why 1.77M glass triangles stay at level 0 at the glass bay on
   2060/Steam Machine and enable LOD selection for glass.
8. [high] **Background GPU overrun deadlines** ([lighting](#lighting-and-gi),
   [bake proportional](#bake-proportional-to-change)): trace `over-deadline`
   probe/bake jobs (29–36 ms fences on 2060) and split `structure-bottoms` or
   large dispatches inside the service deadline.
9. [high] **Truthful lighting convergence & corner leak**
   ([lighting](#lighting-and-gi), [illumination](illumination.md)): publish
   completed relights atomically (no mid-relight reads), verify gallery
   convergence on both backends, and fix remaining entrance haze/reflection
   blob.
10. [high] **Linux, AMD and RADV bring-up** ([Linux bring-up](#linux-bring-up)):
    fix platform and Vulkan/RADV hurdles exposed by the Steam Machine partner.
11. [high] **Rules engine growth pricing and board kernels**
    ([state-and-language](state-and-language.md)): make per-player row growth
    touch only the grown row (unblocking gallery menu `MutationRejected`
    refusals), then advance board/search ceilings.
12. [high] **Travelable avatar modules & small-lab bar**
    ([author leaks](#author-leaks-to-the-standard)): keep avatar modules clean
    for cross-world travel and bring `worlds/standard/` and `worlds/debug/labs/`
    up to the modularity/taste bar.
13. [high] **Affine bounds & authoring units**
    ([language and authoring](#language-and-authoring)): finish `RuleBounds`
    affine bounds and dimensional units.
14. [high, M1] **Player build cache sets**
    ([player cache sets](#the-player-builds-cache-sets)): produce and verify
    warm D3D12 + Vulkan cache sets for `worlds/official` and fix `WorldHostCommand`
    shipment layout via `WorldShipment.Of`.
15. [high, M2] **Bot-peer crowd & replication wire**
    ([replication](replication.md)): verify merged generated wire codecs +
    own-body diff, build interest/delta step 3 onward, and add the bot-crowd
    stress verb.
16. [high] **CLI, MCP auto-follow & GPU lease**
    ([CLI and lease machinery](#cli-and-lease-machinery)): fix MCP front
    auto-following Release `Puck.Cli` builds, retire dead `puck` verbs, and
    fix `lease quiet` holding MCP-started Worlds.
17. [high] **MMO-scale places** ([debug world at MMO scale](#the-debug-world-at-mmo-scale)):
    build the moon world as its own package ([valley-and-moons](valley-and-moons.md)),
    then the bustling [city](city.md) and live hosted authoring.
18. [high] **Gallery rendering walls & visual bar**
    ([the visual bar](#the-visual-bar)): close engine gaps from the tree/plinth/glass
    audits and smooth silhouette/crease quality.
19. [medium] **Temporal shimmer & cadence flicker**
    ([temporal](#temporal-shimmer-and-cadence-flicker)): scale jitter period
    with render scale, add ink lock bit, and settle moving reflection history.
20. [medium] **Cold bake latency & sampling**
    ([bake proportional](#bake-proportional-to-change),
    [field programs](field-programs.md)): shrink cold-bake wall time and
    material-reorder continuity.
21. [medium] **Disclosure & withdrawal door**
    ([security review](#security-review), [disclosure](disclosure.md)): finish
    the `lane/withdrawal-door` withdrawal reset before public hosted admission
    and close `D0b1`.
22. [medium] **Authoring loop & hot reload**
    ([edit to running](#edit-to-running-hot-reload-and-boot),
    [iteration](iteration.md)): cut edit-to-frame stalls and report which
    watch loop absorbed an edit in `world.reload`.
23. [medium] **Code size & refactoring campaign**
    ([refactoring campaign](#refactoring-campaign), [code size](code-size.md)):
    generator replacements for duplicated codecs/dispatchers and .NET 11
    cleanup queue.
24. [medium] **Transfers, federation & body-state door**
    ([transfers](#transfers-federation-and-server),
    [body-state-door](body-state-door.md)): close D5 (versioned sections &
    followers), transfer authority directory, and hub/companion custody steps.
25. [medium] **Certified field contact, collision, terrain & play**
    ([certified field contact](#certified-field-contact),
    [terrain-pass](terrain-pass.md), [portals in play](#portals-in-play),
    [play](play.md), [ui](ui.md)): remaining contact creases, portals in play,
    retained UI steps, and ordinary-priority packets below.

## Beside the queue

Work that runs alongside Next without competing for a rank:

- **Findings-only cross-family reviews owed:** exposure readback lifetimes
  (`SdfWorldPasses`), tour/disclosure withhold paths, durable images storage,
  temporal reconstruction (`SdfPassResolve`), node submit hand-over, and
  ray-query AS lifetimes (`SdfRayQueryScene`).
- **Quiet measurements owed:** Steam Deck memory/frame bar, cold bake counts
  per backend, `world.field-queries` and gen2 counts on the gallery route,
  shade specialization matrix, EV 7 floor reading, and slow-present cadence
  reading.
- **One-off retirement:** remove `CreationFrameMigration` once no document
  needs legacy creation-frame migration.

## Owner decisions

Calls waiting on the owner. Each states both sides briefly; nothing moves on
them until the owner rules.

- **Upstream reports / external dependencies:**
  - Mesa ACO shader-compile bug seen on RADV (file upstream with minimal SPIR-V
    repro or keep workaround until Mesa release?).
  - `dotnet/runtime` GC-hole report and Azure OpenAI deployment for offline
    evals (owner-only actions).
  - When to restore test requirements and qualification gates (currently
    suspended for refactoring).
  - Hardware access: Steam Deck / HDR display verification and real-device
    input/camera testing.
- **Pair sessions / sittings owed:** Moth and swallow modeling (blocks
  side-on lab and mouse hole); outdoor lighting, feel and visual bar looks.
- **Open design calls:**
  - **Mirror construct vs G16** ([modeling authoring](modeling-authoring.md)):
    whether to add the compiler-lowered `mirror` / shape-authoring constructs
    now or keep hand-authored rows.
  - **Moth half choice:** whether the Moth stays asymmetric or adopts the
    mirrored half form in the pair session.
  - **Chase camera at stair wall:** slide inside the balustrade vs pull closer
    to the avatar.
  - **GameInput redistributable:** opt-in vendor package vs standard Windows
    HID path.
  - **Session-scene feet:** whether a seated/preview session renders grounded
    IK feet or posed rest feet.
  - **Cube screen projection:** single atlas vs six-face projection for curved
    and multi-face screens.
  - **Lift displays and ride** (`worlds/gallery/building/lifts.puck`): whether
    to rebuild the lift panels as one emulated cartridge over a generic
    world-to-machine channel with an eased ride profile.
  - **Moth animation lane & transcript eval cases:** scope of procedural vs
    clip animations, and committing offline transcript eval fixtures.
  - **Companion door wait & Deck transmission budgets:** whether a companion
    holds outside a closed door or teleports on timeout, and transmission
    sample cap on Steam Deck.
  - **Streaming defaults & deferred casino/dealer/layer calls:** default
    author-overridable streaming radii, casino dealer automation, and
    multi-layer board presentation.
  - **Play expressions** (four choices): whether to pursue play-by-solving and
    play-by-calculating beyond the bard, whether puzzle/math play shares the
    bard's beat/combo cadence, whether expressions swap via worn tools or modes,
    and which lab hosts the first prototype.

## Work packets

### The CPU frame

Owner: lead · `[high]` · Next: collect `dotnet-trace` CPU + `gc-verbose` on
the gallery route and cut station-arrival spikes.
- `[high]` **Station-arrival hitches:** moving between stations drops frames on
  4070 and Steam Machine from capture/prepare/pack spikes and GC pauses. Locate
  the LOH allocations and per-arrival rebuilds in `WorldRenderFrame` and
  `SdfMeshRows`.
- `[medium]` **Vulkan parallel record / pipeline overlap:** Vulkan command
  recording (`VulkanCommandRecorder`) still serializes `RecordWave` and
  secondary buffers; overlap recording across the job pool once D3D12 parity
  and job-system workers land.
- `[low]` **Step-thread allocation counter:** add an allocation counter on
  `WorldStepThread` so tick-side managed churn shows up in `world.rates`
  beside frame-thread allocations.

### The player build's cache sets

Owner: lead · `[high]` · Next: produce fresh D3D12 and Vulkan cache sets for
`worlds/official` before each release push.
- `[high]` **Host shipment layout:** `WorldHostCommand` (`world host build`)
  flattens `worlds/official` and drops `../gallery/cartridges/`; plan the host
  layout from `WorldShipment.Of` (`worlds/<package>/`) as `world player` does.
- `[medium]` **Vulkan cache completeness:** run the full Vulkan cache fill and
  verify zero runtime misses on the official world's benchmark route.

### A hosted world on a client

Owner: Steam Machine partner · `[high]` · Next: [remote-content](remote-content.md)
build order.
- `[high]` **Remote driving & `--connect` without namespace:** loopback join
  moved the remote body almost nowhere and plain `--connect` without
  `--authority-namespace` was refused; fix both and confirm remote human spawn
  and routed gallery draw live.
- `[high]` **Visitor station `Control`:** ensure `visitorAdmissionRow` with
  `gameStationControls` lets remote visitors engage toybox screens, consoles,
  handhelds and tables cleanly.
- `[medium]` **Cross-machine prediction & authority clock lag:** eliminate
  prediction oscillation and clock-skew stalls on `gallery-quick --remote`.

### A multi-seat client

Owner: Steam Machine partner · `[high]` · Next: [multi-seat-client](multi-seat-client.md)
step 2 (member identity proof) then one replica stream per world.
- `[high]` Verify four local seats in `worlds/official` both in-process and
  joined to one remote authority, each with its own pane and input focus.

### The debug world at MMO scale

Owner: lead · `[high]` · Next: moon package ([valley-and-moons](valley-and-moons.md)),
then [city](city.md).
- `[high]` Rebuild the moon as its own standalone package from
  `experimental/debug-world/` prior art and `worlds/gallery/moon-frame.puck`;
  link it from `worlds/debug/debug.puck` (never the gallery until world
  linking).
- `[medium]` Re-read headless city tick rate (1,920 citizens, 100 vehicles)
  once ported out of `experimental/` and close the remaining gap to 30 Hz.
- `[medium]` Prove live authoring deltas on a hosted authority with multiple
  connected seats.

### Dense landscapes

Owner: lead · `[high]` · Next: author `worlds/debug/labs/forest.puck` from
`experimental/debug-world/forest*.puck` with its own benchmark route.
- `[high]` Stress instancing, streaming, distant shadows, foliage cards and
  the 8 GiB host / 6 GiB device memory bars with continuous forest, clearings,
  roads, shrubs and grass.
- `[medium]` Author scatter placement rules and deterministic thinning LOD so
  distant canopy holds silhouette without exceeding instance or glass budgets.

### Engine job system

Owner: lead · `[high]` · Next: [engine-job-system](engine-job-system.md)
step 1 (scheduler classes & frame-budgeted dispatch).
- `[high]` Keep rated presentation work off 30 Hz tick frames, skip posing and
  probing for unseen bodies, and move bake/GI/search/machine stepping onto the
  one prioritized scheduler.
- `[medium]` Per-partition kit-body transaction so kit-body advance joins the
  deterministic parallel tick.

#### Memory ownership

- `[high]` Unify physical byte accounting (`MemoryAccount`) across residency,
  caches and job scratch; move hot transient buffers to `IAllocator` /
  `MimallocAllocator` where GC pauses show up in `gc-verbose`.
- `[medium]` Keep per-job and per-partition scratch pools bounded and reused
  across frames with zero LOH churn.

#### Other frame-time findings

- `[medium]` Audit `SdfWorldTables` and filter-tile shared-memory bank
  conflicts (2-way conflict in `views-filter`) and remaining per-frame CPU
  staging copies identified by `dotnet-trace`.

### Bake proportional to change

Owner: lead · `[medium]` · Next: [field-programs](field-programs.md) build
order and [arrival-proportional](arrival-proportional.md) remaining requests.
- `[high]` **Material reorder continuity:** reordering a creation's materials
  renumbers its groups' meshes (`SdfMeshNumbering`) and drops them from frame;
  number meshes by place with a per-draw material map in draw records.
- `[medium]` **Cold bake wall time:** profile CPU stages, store I/O and
  inter-dispatch gaps so a cold bake of the debug world approaches one minute
  per backend on the 4070.
- `[medium]` **Iterative tree bake speed:** CPU `mesh preview` / audit on the
  gallery tree takes ~10 minutes; speed up single-prototype preview/audit loops.

### Bake detail

Owner: lead · `[high]` · Next: [virtual-geometry](virtual-geometry.md) and
gallery mesh-audit fixes.
- `[high]` **Glass LOD stuck at level 0:** 1.77M glass triangles stay at
  collapse level 0 at the gallery glass bay; enable distance/screen-size LOD
  selection for glass draws.
- `[high]` **Crease projection defects:** fix folds, flipped faces and slivers
  in `SdfMeshPathBake.ProjectCrease` exposed on `gallery-rail-53125-11`,
  `gallery-display`, the Moth harness strap, and the 24 tour exhibits.
- `[medium]` **Thin tips and tight board gaps:** tips `< 1.5` cells and 10 mm
  board gaps under 78 mm cells leave open/non-manifold edges; improve narrow
  feature preservation and moving-cutter relief bounds ([water](water.md) gap 8).
- `[medium]` **Triangle material word packing:** pack `SDF_MESH_TRIANGLE_MATERIAL_WORD`
  from 32 bits to 16 (or 8) bits in the mesh region to cut mesh VRAM by ~1/3.

### Residency and streaming

Owner: lead · `[high]` · Next: [streaming-and-memory](streaming-and-memory.md)
and [visibility](visibility.md).
- `[high]` **Verify memory cuts & shrink remaining hogs:** read
  `host.memory families 0` and `world.residency` after the merged cuts, then
  cut glass-tile sums (~250 MB), 8-phase resolve history (100 B/px), duplicate
  draw-record copies (`SdfMeshRows`, `SdfWorldTables`, irradiance snapshot),
  and per-view probe histories (~60 MB/view).
- `[medium]` **Ahead-of-cut / flight streaming:** ensure `AnticipatedViews`
  and fast companion fly-throughs stream geometry before arrival with zero
  placeholders.

#### Memory on the Deck tier

- `[high]` Hold 6 GiB device / 8 GiB host on the `steam-machine` profile and
  the Steam Deck's tighter bar under continuous travel; inspect LOH via
  `puck host heap --pid <pid>`.

### Lighting and GI

Owner: lead · `[high]` · Next: [illumination](illumination.md) and
[transmission](transmission.md).
- `[high]` **Atomic relight publication:** `views` currently reads the
  irradiance volume mid-relight; publish completed relight tables atomically
  ([illumination](illumination.md#after-the-gpu-trace)).
- `[high]` **Night face lights:** re-read `views` at night on 2060, bound
  `SdfScreenFace.Opening` (`m_screenReach`), and fold far/dim static faces into
  GI rather than walking every resident screen slot in `PackFaceLights`.
- `[high]` **Probe/bake deadline overruns:** split `structure-bottoms` and
  oversized trace/relight batches causing 29–36 ms fences on 2060.
- `[medium]` **Gallery lighting flaws:** fix entrance haze, doorway blocky
  reflection and floating black blob; trace emissive screens and glass in the
  irradiance volume.
- `[medium]` **D3D12 vs Vulkan ray-query gap:** capture PIX and Nsight traces
  for one trace job to diagnose why D3D12 traced ~4× slower than Vulkan.

### Vulkan regressions and GPU robustness

Owner: Steam Machine partner · `[high]` · Next: verify Vulkan parity and clean
teardown on gallery and labs.
- `[high]` **Teardown hang on Vulkan:** capture thread stacks when a windowed
  Vulkan World hangs past 30 s in `WindowHostPresentation.cs` (`RunTeardown`,
  `vkDeviceWaitIdle` / `RetiredBuilds.Drain`).
- `[medium]` **Warm pipeline compilation:** confirm Vulkan first-frame stalls
  for glass, sky-environment, bloom and display pipelines are gone after
  `SdfShadeKernels` caching and `SdfWorldPipelines.BuildOrder`.
- `[medium]` **Debug-layer clean runs:** keep both D3D12 and Vulkan zero-error
  under `--debug-layers` across the gallery and labs.

### Linux bring-up

Owner: Steam Machine partner · `[high]` · Next: resolve platform, RADV and
SteamOS hurdles as they appear on the Steam Machine.
- `[high]` Track and fix Linux/Wayland/XCB windowing, RADV Vulkan shader/driver
  issues (including Mesa ACO repros), and SteamOS launcher/CLI path quirks at
  their engine causes.

### Author shaders

Owner: lead · `[medium]` · Next: [author-shaders](author-shaders.md).
- `[medium]` Close the remaining specialization margin, smooth curvature
  (`surface.curvature` per-vertex/field rather than flat per triangle), and
  verify `cel+ink` does not compile under duplicate identities.

### Ink

Owner: lead · `[medium]` · Next: [ink](ink.md).
- `[medium]` Emit views-pass ink lock bit for temporal stability, keep layered
  glass from drawing background outlines over the glass, and validate edge
  quality across render scales.

### Temporal shimmer and cadence flicker

Owner: lead · `[medium]` · Next: [rendering](rendering.md) P15 and
[frame-budget](frame-budget.md#reconstruction).
- `[medium]` **Moving reflection streaks:** settle temporal history for cabinet
  stripes and glass lookup across render-grid changes (`sdfProbeHistoryReads`).
- `[medium]` **Scale-aware jitter period:** scale `SdfWorldPackage.TemporalPeriod`
  with squared render-scale ratio (~14 at 0.75) instead of fixed 8, and verify
  still-region burst luma on Vulkan at 2560×1440.

### Standing passes

Owner: lead · `[medium]` · Next: resolve `SdfPassCadenceLawTests` and
`SdfPassPickingLawTests` failures.
- `[medium]` Fix `CadenceRunsExactlyTheChangedClass(palette, both)` and
  `PickingCopiesOnePixelOnlyOnDemandAndWaitsForCompletion` (three unexpected
  copies), and confirm off-view shadow casters leave no ghost when views stand.

### Depth of field

Owner: lead · `[low]` · Next: keep DoF authored and artifact-free once views
and resolve settle.
- `[low]` Audit near-field bleed and glass depth ordering under authored camera
  aperture settings.

### Certified field contact

Owner: lead · `[medium]` · Next: close remaining contact creases and clearance
defects ([terrain-pass](terrain-pass.md)).
- `[medium]` Fix steep-face (58°) sticking, rim creep, close-to-slope clearance
  and box-interval crease defects in `Puck.Physics` certified contact queries.
- `[medium]` Match CPU fixed-point dual gradient coverage to GPU local-tap /
  analytic primitives so contact normals agree with baked surfaces near creases.

### Collision versus drawn mesh

Owner: lead · `[medium]` · Next: verify relief contact agrees with baked
terrain and creation meshes.
- `[medium]` Audit seams where baked coarse LOD meshes diverge from the SDF
  contact field (especially non-uniformly scaled cutters and relieved terrain).

### Rigid bodies and physics

Owner: lead · `[medium]` · Next: verify `worlds/debug/labs/physics.puck` and
add missing constraints as worlds demand them.
- `[medium]` **Joint constraints & planar motion:** add generic joint
  constraints and planar-motion constraints (needed by the side-on lab).
- `[low]` **Scale-triggered solver upgrades** (only when profiling at crowd/city
  scale justifies them): deterministic graph-coloured parallel rigid solve,
  contact-manifold warm-starting, and SIMD broadphase sweep.

### The valley's terrain

Owner: lead · `[medium]` · Next: [terrain-pass](terrain-pass.md).
- `[medium]` Port the valley's terrain modules cleanly into the standard and
  labs without referencing `experimental/debug-world/`, keeping relief contact,
  aerial perspective and far shadows within the frame bar.

### The visual bar

Owner: lead · `[high]` · Next: fix the engine limits exposed by gallery look
passes (tree, plinth, glass, lighting) before tuning content.
- `[high]` **Gallery visual walls:** layered barrier glass compositing/smear,
  tree trunk/limb blend end-on bark cells, edge-on fringe leaf sticks, railing
  and plinth bake creases, and shape-station base teeth.
- `[medium]` **Look-critic discipline:** every probe gets at most two look
  rounds per wave before fixing the underlying engine limit or escalating.

### Water

Owner: lead · `[high]` · Next: [water](water.md) (stage 1 visuals in the water
lab, then stage 2 hydrological cycle).
- `[high]` Fill water engine gaps 5, 6, 8 and 9 as the water lab demands them,
  keeping all looks authored in `worlds/standard/`.

### Portals in play

Owner: lead · `[medium]` · Next: [portals-in-play](portals-in-play.md).
- `[medium]` Keep gallery level-3 portals as mirrors until the world-linking
  pass; build player-placed, moving, ray-followed and lease-backed portals
  along the plan's build order.

### Transfers, federation and server

Owner: lead / Steam Machine partner · `[medium]` · Next:
[hub-and-saves](hub-and-saves.md), [companion-redesign](companion-redesign.md),
and [cross-world](cross-world.md).
- `[medium]` Replace static host maps with an authority directory for
  cross-world transfers, wire cross-world window relays once portals link
  worlds, and complete companion recall/release and hub save steps.

### Settlement, trust roles and revocation

Owner: lead · `[medium]` · Next: build the settlement door when scarce
cross-host items or companion titles require it.
- `[medium]` Implement settlement-domain title custody, cross-host `Pending`
  receipts ([hub-and-saves](hub-and-saves.md) H16), duel witness settlement,
  and trust-role revocation propagation.

### Security review

Owner: lead · `[high]` · Next: finish `lane/withdrawal-door` before the hosted
world admits public players ([disclosure](disclosure.md)).
- `[high]` **Withdrawal reset (`lane/withdrawal-door`):** finish the second
  commit so revoking `observe` resets rendered/cached state cleanly across
  delivery and the render graph.
- `[high]` **Two open release findings (`D0b1` and install-record hardening):**
  close both open items cited in
  [security-review-reference](../development/security-review-reference.md) and
  [install-record](../reference/install-record.md).

### Test runner and replay

Owner: lead · `[medium]` · Next: fix memory growth in long `puck test` runs
and isolate per-run mesh caches.
- `[medium]` Verify whether the search-restart fix stopped multi-GB growth in
  `chess-tests` / `freecell-tests`; keep mesh caches isolated from the user's
  global cache during test runs.

### Language and authoring

Owner: RTX 2060 partner / lead · `[high]` · Next: land `lane/dsl-defects` on
the owner's row-kind rule and fix gallery menu row-growth pricing
([state-and-language](state-and-language.md)).
- `[high]` **Per-row arena growth:** growing a `row[$each]` per-player row must
  touch only that row (`StateArena.ReservationWork` / `WorldRuleHost.AdmitGrowth`),
  fixing the gallery's per-tick `MutationRejected` loop.
- `[high]` **DSL fixes (`lane/dsl-defects`):** land compiler, printer and
  decompile fixes while accepting both `table x: Fixed` and `toFixed(...)` and
  refusing only contradictions.
- `[medium]` **Author walls & `RuleBounds`:** close compiler/ergonomics gaps
  tracked in [author-walls](../authoring/author-walls.md) and finish affine
  bounds analysis.

#### Authoring units

- `[medium]` Add compound dimensional units and compile-time unit checks on
  authored scalars as designed in
  [state-and-language decisions](../decisions/state-and-language.md).

### Rule faults

Owner: RTX 2060 partner · `[medium]` · Next: close remaining rule-fault
follow-ups ([state-and-language](state-and-language.md)).
- `[medium]` Add queued body-target generations, proposal-owned host scratch,
  and settle the source-read timing choice with measurements.

### Maths

Owner: lead · `[low]` · Next: verify `Puck.Maths` kernel improvements on .NET 11.
- `[low]` Re-measure `FusedArithmetic.Product` (`Math.BigMul`) and
  `BigIntegerFunctions.ToDouble` on .NET 11; add vector-valued `SinCos`
  formula node for `SdfFieldFormulas.RotatePlanePoint`.

### Addons

Owner: lead · `[low]` · Next: audit `AddonAbi.MaxChannels` and tabletop seat
occupancy when combat or new tabletop games need them.
- `[low]` Verify addon seat grants against chair occupants (`world.tabletop`)
  and keep addon observation grants aligned with disclosure.

### Delivery, launcher and CI

Owner: lead · `[high]` · Next: [runtime-and-delivery](runtime-and-delivery.md)
and green Azure release of `worlds/official`.
- `[high]` Fix any red step in `azure.yml`, deploy `worlds/official` with
  `WorldShipment.Of` package layout, verify `/healthz` via
  `puck azure test-production`, and run the 2060 launcher consumer leg.
- `[medium]` Keep player-channel cache sets automated and verify clean rollback
  on a failed worker deploy.

### Provider independence

Owner: lead · `[low]` · Next: keep dashboard and hosting storage free of
vendor lock-in.
- `[low]` Keep `src/Puck.Dashboard` and hosted storage abstractions clean of
  Azure-specific assumptions so alternate providers plug in directly.

### Edit to running, hot reload and boot

Owner: lead · `[high]` · Next: [iteration](iteration.md).
- `[high]` Verify `SdfShadeKernels` warm-store boot times on 2060 and Vulkan
  first-frame pipeline timing; check duplicate `cel+ink` specialization.
- `[medium]` Make `world.reload` report the `world.iteration` loop that
  already ingested a watched edit instead of answering "source unchanged".
- `[medium]` Keep single-palette and single-creation edit loops proportional to
  change (no full program rebuild or unrelated bakes).

### CLI and lease machinery

Owner: lead · `[high]` · Next: prune unused `puck` verbs and fix MCP/lease
friction.
- `[high]` **Auto-updating MCP front:** fix the `puck` MCP server sticking on
  an old lease protocol (e.g. protocol 7) after a fresh Release build of
  `src/Puck.Cli`.
- `[high]` **Verb pruning:** audit `puck` verbs; delete dead verbs (`puck measure`
  queue, `puck landing handback`, etc.) with their docs and tests.
- `[medium]` **Shared GPU lease & quiet lease:** fix `lease quiet` so it can
  hold an MCP-started World, and verify two warm windowed Worlds under the
  shared GPU lease.
- `[low]` Check `puck schema --bootstrap` if `obj` pollution ever recurs.

### MCP and the operator attachment

Owner: lead · `[medium]` · Next: keep `puck_operator` aligned with live World
diagnostics.
- `[medium]` Report settled state on `world.screenshot ... presented N` luma
  output; fix `OperatorMcpFront` uncancelled waits (CA2027) and keep adapter
  reloads seamless across CLI builds.

### Tests (suspended)

Owner: lead · `[medium]` · Next: triage failing tests listed in
[failing tests to route](#failing-tests-to-route) at their code causes without
gating landings.
- `[medium]` Update stale tests or delete tests pinning removed internals in
  `Puck.World.Transpiler.Tests`, `Puck.World.Tests`, `Puck.SdfVm.Tests`,
  `Puck.Analyzers.Tests`, `Puck.Cli.*.Tests`, `Puck.Abstractions.Tests` and
  `Puck.Azure.Tests`.
- `[low]` Dormant cross-system acceptance scenarios (folded from retired
  `acceptance-laws.md`): multi-seat remote join, revocation-to-render
  withdrawal, moon-seam crossing and hot-reload mid-scenario stay deferred
  until test requirements are restored.

### Sweep and visual checks

Owner: lead · `[low]` · Next: keep look captures settled and reproducible on
gallery and lab routes.
- `[low]` Ensure automated captures record clock, render scale and settled
  state, and run against `worlds/gallery` and `worlds/debug/labs/` only.

### The benchmark

Owner: lead · `[high]` · Next: [benchmark](benchmark.md).
- `[high]` Build the `--remote` and four-seat gallery benchmark routes (needed
  to prove M1 and M2), diagnose the 600 s timeout on cold `gallery-quick`, and
  replace legacy walkthrough scripts with diegetic gallery routes.

### Agent tooling and skills

Owner: lead · `[low]` · Next: keep analyzers and docs checks sound without
adding ratchets.
- `[low]` Close analyzer soundness findings referenced from
  [hazards](../development/hazards.md) and keep `puck docs links` green.

### Refactoring campaign

Owner: lead · `[medium]` · Next: [code-size](code-size.md) generator lanes and
.NET 11 cleanups.
- `[medium]` **Code-size generators:** replace hand-written codec, rule-op and
  dispatcher boilerplate via source generators.
- `[medium]` **.NET 11 / performance cleanups** (cited by `dotnet-performance`):
  replace stream-adapter wrappers in mesh-store and PNG codecs with direct
  span compression; benchmark safe span walks vs `Unsafe.Add`/`Vector.LoadUnsafe`
  through `puck bench kernels`; unify ~10 fixed-length hex validators into one
  helper; re-measure `FusedArithmetic.Product` and `BigIntegerFunctions.ToDouble`;
  fix the two uncancelled waits in `OperatorMcpFront`.

### Author leaks to the standard

Owner: lead · `[high]` · Next: extract remaining hardcoded behaviours and
lab-local definitions into `worlds/standard/`.
- `[high]` **Travelable avatar modules:** ensure avatar pieces compose by
  context with no gallery- or Moth-specific leaks so avatars travel cleanly
  across worlds.
- `[medium]` **UI and standard controls:** keep all HUD skins, binding bars,
  lens looks and camera feels in `worlds/standard/` with neutral engine
  defaults ([ui](ui.md)).

### Port the experimental worlds' missing features

Owner: lead · `[medium]` · Next: port remaining prior-art features from
`experimental/debug-world/` into `worlds/standard/`, `worlds/debug/labs/` and
`worlds/debug/debug.puck` as each area comes up (never boot `experimental/`).
- `[medium]` **Remaining port checklist:** moon world package and flight seam;
  water hydrological cycle; dense forest lab; bustling city world; fencing
  salle / readable-interaction telegraph probe; combat yard and weather bays;
  remaining tabletop chair setbacks and granary/alchemy polish.

### Card tables in the board game room

Owner: lead · `[low]` · Next: verify multiplayer and remote seat interaction at
gallery game tables.
- `[low]` Author chair `setback` on granaries, alchemy, go and reversi tables;
  fix granary live-feed piece variety and seated pickup; fix alchemy recipe
  book clipping behind the bottom brass rail.

### Debug tools

Owner: lead · `[low]` · Next: [editor](editor.md).
- `[low]` Fix `world.placements` printing `DocumentScalar` type name; keep
  `world.probe`, `world.gpu-timing` and `world.residency` concise and truthful;
  keep `world.mesh-gi` debug overlays aligned with the current volume layout.

### Instrument and dance play

Owner: lead · `[low]` · Next: [instrument-play](instrument-play.md).
- `[low]` Complete the bard's beat-judged instrument and dance stages after
  core networking and framing milestones; settle the four play-expression
  owner calls before starting solver/calculator expressions.

### Dual-stick play and the Moth's motion

Owner: lead · `[medium]` · Next: [play](play.md) and Moth pair session.
- `[medium]` Verify climbing lab `pose.displacements`, foot planting on slopes
  and stairs, and motion-program predicted sweeps / certified first contact
  for readable combat/interaction telegraphs.
- `[low]` Fix suit-toggle handheld (`pilotHold` only keys `"0"` while standing
  still, and pooled handheld glass shell reads near white).

### Input channels

Owner: lead · `[medium]` · Next: keep input bindings generic and authored in
`worlds/standard/`.
- `[medium]` Wire remaining typing/chat exhibits (`the press`) and device
  haptics/lamps through authored input channels; verify sub-tick press
  handling under remote seats.

### Machines as authored logic

Owner: lead · `[low]` · Next: [machines-and-cartridges](machines-and-cartridges.md)
and [humble-gaming-deck](humble-gaming-deck.md).
- `[low]` Move `toyboxLibrary` untracked `roms/` lookup to one per-user local
  content setting so worktrees see local ROMs; prototype generic
  world-to-machine channel if the owner approves the lift-display rewrite.

### Lock-on and marks

Owner: lead · `[low]` · Next: keep lock-on and marks wired through companion
guiding and future combat yard.
- `[low]` Verify target lock and mark persistence across seat switches and
  remote replication.

### Time dilation fields

Owner: lead · `[low]` · Next: keep time-scale fields deterministic across
world ticks.
- `[low]` Verify bodies crossing a time-dilation boundary preserve replay
  determinism and smooth camera interpolation.

### Panes: split screens the player drives

Owner: lead · `[medium]` · Next: verify 1–4 seat split-screen panes locally
and over a remote host ([multi-seat-client](multi-seat-client.md)).
- `[medium]` Ensure nested/split panes share world residency once and respect
  per-pane frame budgets ([frame-budget](frame-budget.md)).

### Learn panel

Owner: lead · `[low]` · Next: keep diegetic help/learn surfaces authored in
`worlds/standard/` on the retained UI tree ([ui](ui.md)).
- `[low]` Wire context-sensitive control hints without engine-side copy.

### Screens on curved and general SDF surfaces

Owner: lead · `[low]` · Next: settle cube-screen projection call in
[owner decisions](#owner-decisions).
- `[low]` Support curved and multi-face diegetic screens over the shared
  screen-face pipeline without per-face light explosion.

### In-world editing

Owner: lead · `[medium]` · Next: [editor](editor.md) and
[modeling-authoring](modeling-authoring.md).
- `[medium]` Wire live `.puck` expression console input, `world.flip`, shape
  selection and inverse-mapping `world.save` once owner approves modeling
  constructs.

### Media and capture

Owner: lead · `[low]` · Next: close the one-command showcase capture gap.
- `[low]` Add a one-command showcase take in `Puck.Recording` / console capture
  that waits for settled lighting, records video + audio cleanly and stamps
  conditions.

### Debug world content

Owner: lead · `[low]` · Next: keep `worlds/debug/debug.puck` composing
`worlds/gallery` and `worlds/standard/` cleanly; expand as engine milestones
unlock each place.
- `[medium]` **Gallery shell & lifts:** fix gallery architecture pass items
  (climbing wall height, stray strip, lift wall gap, railings, stray ship);
  on owner's go, upgrade `worlds/gallery/building/lifts.puck` panels and ride.
- `[low]` **Future places & stretch goals:** frameless `threshold` portal
  template (`WorldFaceApertures`); elements-and-combat yard
  (`worlds/debug/combat.puck`, also hosting sentry doors from
  [portals in play](portals-in-play.md)); six-bay weather annex; faerie
  reactive animation and camera-as-controller; "Puck Beats HGB" offline-trained
  frozen addon on a committed test cartridge; move prior-art rate-range lane
  off the river bank when ported.

### Quarantined gates

Owner: lead, on the owner's call for qualification · dormant · Next: none
until then. While the campaign proves its composition on the gallery, official
world, fresh debug world and labs rather than `experimental/`
([decision](../decisions/engine-design.md#one-live-world-while-the-campaign-runs)),
these fixtures sit under [`experimental/`](../../experimental/README.md) and
return only when qualification is called:
- `puck canary` (only `tests/Puck.World.Canaries/self-update` stays live;
  finish UDP port & stub-manifest runner items on return), `puck parity`
  (re-author captures/contract on gallery and labs), `puck determinism`,
  `puck counters` legacy workloads, release qualification functional canaries,
  legacy world baselines, and dashboard portal real-engine fragment tests.

## Awaiting the owner's review

Ideas discussed with the owner and not yet queued; none starts until approved:

- **A portal placed on a moon:** player-placed ground-to-moon portal pair
  crossing different gravities under moon-granted sockets
  ([valley and moons](valley-and-moons.md), [portals in play](portals-in-play.md)).
- **A maths room** in the gallery: a 2D grid board and 3D floating lattice
  computed by `Puck.Maths` in simulation.
- **An optional self-restricting addon:** opt-in addon using observation grants
  and an external catalog to detect automated gameplay.
