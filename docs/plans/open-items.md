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

Every machine develops on its own branch, the lead's included: `pair-desktop-4070`
on the lead machine (the owner's ruling: development there uses it, never commits
straight to integration), `pair-desktop-2060` and `pair-steam-machine` on the
partners. The lead merges each into the integration branch `pair-integration`,
where every lane lands, and keeps the pair branches caught up to it. The next lead rewrites this section when it hands off. A new lead
can act from this section and [Next](#next) alone.

### Start here

**The focus (the owner's ruling)** is four areas: networking, cross-world
composition, the `.puck` language's quality and ergonomics, and general
health, where every bug or fundamental flaw found is fixed at its cause with
the engine's long-term health and performance in mind
([AGENTS.md](../../AGENTS.md#the-focus)). The current wave's goals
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

1. Fetch, check that the main checkout holds no unpushed work, and bring your
   machine's own branch up to `origin/pair-integration`, so the session reads the
   current rules; work on that branch (`pair-desktop-4070` on the lead machine).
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
3. Fix the defect the last windowed boots of the gallery found, which the
   owner agreed after talking it through:
   - **Confirm the menu rules land in the live gallery.** Growing a row now
     moves only that row (`StateArena.PlaceRow`), and its price
     (`ArenaReservation.Price`) is what the row adds, so a player's first write
     to a per-player row is no longer refused for re-laying out the arena. Boot
     `worlds/gallery/gallery.puck` with two seats, `world.wait bakes`, and read
     that `world.rule.failures` counts no `MutationRejected` from the menu
     rules and that a `row[$each]` text row holds one cell per body.
   - **The moon** is its own package (`worlds/moon`), linked by the fresh
     debug world and the world-link lab; its open work is in
     [valley and moons](valley-and-moons.md). The gallery imports the
     package's `frame.puck` library for its sun star and space (`day-system.puck`)
     and links nothing.
4. Restart in the order [the wave](wave.md#each-machines-first-moves) sets
   (owner): the benchmark legs on every machine, then the GPU frame leap on
   the partners beside construction on the lead machine, then the cold bake
   designed for edits. The Azure release run and the push to `main` are
   checked when they come green and gate nothing else. The host release ships
   only the official package ([the release](#the-release)). Judge changes in
   motion with the [gallery benchmark](benchmark.md#what-the-lead-runs).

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

**Where things stand.** `pair-integration` is pushed with every finished lane merged.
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
- **Gallery spawn (settled, quiet, D3D12):** frames 20.3 ms average, 23.0 ms
  p99, GPU-bound at 19.4–20.4 ms on a 75 % grid: views 7.20 (its filter 2.93),
  resolve 3.02, surface 1.65, composite 1.14.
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
  moon package (`worlds/moon`) now stands, and the fresh debug world links it
  by sky, door, day, beacon and seam; the ship and its route are not rebuilt,
  so no live world has flown the trip.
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

**This session (owner):** the lead machine writes the performance campaign's
code, the RTX 2060 deduplicates and optimizes the worlds' `.puck` code on its
own branch, and the Steam Machine is a read-only researcher that builds and
runs only what the lead's benchmark requests name.
[The wave](wave.md#this-session-the-performance-campaign) holds the protocol,
which overrides the ownership and habits below while it stands.

| Session | Machine | Owns and use it for |
|---|---|---|
| `puck-mmo-desktop-rtx2060-remote` | the RTX 2060 machine | the state and arena areas end to end; each pushed tip checked against the weaker target's own bars from its clean player install once it has one (restart step 4); windowed runs and benchmarks against the RTX 2060's own bar (60 fps at 1920 by 1080), look reviews, and code of its own on its own branch ([partner machines](../../AGENTS.md#the-bars)) |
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
- **Claude lanes only.** The partner machines use neither Codex nor
  Antigravity at present; only the lead machine does.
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
  `pair-integration` merged into its own branch (`pair-desktop-2060` on the
  RTX 2060, `pair-steam-machine` on the Steam Machine) or builds on `p2060/*`
  or `steam/*` branches, which it pushes only when the lead asks.
- **No orchestration on the RTX 2060 for now (owner):** its session does the
  work itself, using subagents only for second opinions, reviews and
  research, and launches no Codex, Antigravity or Claude coding lanes.

**Where each partner stands:**
- **RTX 2060:** the M1 consumer leg. Its player build takes the official
  world package (`worlds/official`, below), joins a hosted authority and
  reports every red step on the join path. Keeping each machine's CLI and MCP installs current as the code changes is
  the agents' job, never the owner's (the owner's ruling). Its 16 GB is tight
  for a benchmark beside an agent session: Claude Code's memory reaper killed
  a `gallery` leg mid-route, so its benchmark runs with nothing else open. Its
  openings change (level-3 painting openings feed the irradiance volume)
  took its before and after timings outside a quiet window; they wait for a
  quiet re-reading.
- **Steam Machine:** client/server play. The wire-records work (generated wire
  codecs for every checkpoint section, a domain cap on every list, and the
  seat's own body sent as its difference from the continuation the owner
  holds) waits on the lead's verification runs (a headless boot of the gallery
  root, `worlds/gallery/gallery.puck`, a checkpoint round-trip state hash,
  own-body prediction over a remote seat). A loopback join of the gallery
  root showed four red steps. Two have fixes that no live join has confirmed
  yet: a remote human now arrives at the world's seat spawns rather than its
  origin, and the client draws the gallery once its routed scene has baked,
  now that its own boot world's residency parks like any other. Driving still
  moved the remote body almost nowhere, and a plain `--connect` without the
  namespace was refused.
  The workarounds the self-admit work left (filtered mesh runs composing
  before admission, and a `lease quiet` that cannot hold an MCP-started
  World) are proper-fix work.

**The strategy worlds.** The Steam Machine builds `worlds/hearthlight` (a hex
turn-based game) and `worlds/ambertide` (a real-time strategy game on a tidal
shore), each in `.puck` alone; each world's README says how it plays and what
is open in it.

Where Ambertide stands: a CPU skirmish plays to a winner at 30 Hz, and the
work in hand is the frame stall at a change of the program, the second item
below, whose last paragraph names the next step and how to read it again.
The engine changes made for it (a scatter generator that stands across
documents, a ground field shared across placement contexts, a kept floor
drawn at its offset after an adoption, the bake's done line written off its
gate, a program delta that leads from the programs before it) have run in
Ambertide and the scatter lab alone: the gallery root and a Direct3D 12
boot have not. Two questions wait on the owner: whether the Survey's
machines move further toward the Moth suit's look, and whether a match
should be shorter (seed 3 runs about twenty minutes).

Ambertide's engine hand-backs, each met while building it:

- **Frame time.** Ambertide reads about 20 ms a frame mid-match on the Steam
  Machine at 1920×1080, windowed Vulkan, the authority in process, under the
  quiet lease (`host.frames`: average 20.3, median 20.0, 99th percentile
  26.0 ms over 600 frames; 16.5 ms of each is the wait on the GPU and 2.9 ms
  the frame thread's work). The window was stamped partial (a tier still
  baking) and the world carries no benchmark route, so it is a reading, not a
  verdict; it wants a route. Settled and quiet, `world.gpu-timing` gives
  views 4.7 to 7.4 ms (probes 1.2, reflections 1.0 to 1.2, filter 1.4),
  surface 3.5 to 3.8, resolve 1.6, mesh 1.2 and composite 0.7.
- **A change of the program stalls the frame.** A structure that rises or
  falls in Ambertide switches its body's look (`tideDownRig`'s selector,
  `worlds/ambertide/rules.puck`), the stamp pool admits or releases that
  look's form (`WorldCreationInstances.ReconcileBodies`), and the
  composition builds its program again: 76 times by tick 11,700 of
  `tide.match 7 normal normal`. A change emits the changed form's segment
  alone, moves no other instance, material or slot, and has the bake place
  only the groups it reaches ([the
  decision](../decisions/rendering.md#a-program-is-composed-from-segments-that-keep-their-seats)).
  Ambertide has not been read since that was built. Its reading from when
  each change emitted the whole program, on the Steam Machine (quiet lease,
  1920×1080, windowed Vulkan, the authority in process), is the one to
  beat: windows with a fight in them read a 99th percentile of 25 to 51 ms,
  a worst frame of 54 to 71 ms and 2 to 7 missed refreshes in 600 frames,
  and windows without one read 24 to 26 ms. It is done when the windows
  with a fight read as the windows without one, `[sdf.pack] long meshes`
  reports only the changed body's rows, and the gallery's bodies are still
  drawn (`world.patrol`). What a change still costs whatever it touched is
  listed under [other frame-time
  findings](#other-frame-time-findings). Two parts are Ambertide's own to read:
  - A collection of 9 to 14 ms over 10 to 13 MB allocated in the frame
    that carried a change, in the same reading.
  - Fewer changes: a selector cannot keep the look it replaces resident
    (`WorldRowSelector.Resident` names looks resident beside each other,
    not "the look this body wore", so Ambertide's `resident ["tide-none"]`
    keeps nothing).
  `worlds/ambertide/rules.puck` does not compile at present: every
  `tideByLevel(tidePilot[f], l => l.<field>)` refuses with PUCK002 ("A
  ObjectExpressionNode is not an operand expression", first at
  `rules.puck(3223,29)`), since the member read is not folded through the
  conditional of object literals it lands on. The reading waits on that.
  To read it again: boot `worlds/ambertide/ambertide.puck` windowed on
  Vulkan at 1920×1080 for measurement and paused, `world.wait bakes`,
  `tide.match 7 normal normal`, `world.rate resume`, then `world.wait until`
  ticks 9,330, 9,920, 10,510 and 11,100 with `host.frames` after each. The
  World's stderr log carries the rest: each `[sdf.mesh-bake] start` is one
  change of the program, and the `long` lines around it name its steps
  (`[sdf.capture]`, `[sdf.dress]`, `[sdf.bake] long restart` and
  `long gate wait`, `[sdf.pack] long begin`, `long program` and
  `long meshes`). No console write switches a structure's look
  (`tideStructureDown` is an ephemeral register `body.register` cannot
  hold), so the match is the trigger.
- **An edit to the bake's sources bakes a world again.** A change to
  `SdfMeshPathBake`'s own files moves the bake's code identity, and
  Ambertide then bakes for three to four minutes from an empty store on the
  Steam Machine before a match can be read, against the minute the
  iteration bar asks of the debug world. An edit to `SdfMeshBakeReport`,
  `SdfWorldResidency` or `SdfWorldTables.ProgramUpload` leaves the store
  warm. Boot paused and wait for the bake before starting a match: a match
  that runs during it restarts the bake at every change of the program.
- **A walker beside relieved rock.** A body apart from every piece of a
  field collider is proved clear without a solve (`FixedFieldPartition`), and
  Ambertide blocks the cells beside its rock, so its motion is 5 to 10 ms a
  tick for seven to twenty walkers (0.7 ms an advance on its relieved
  ground, 85 field samples each). A body that does stand in contact reach of
  a relieved piece still pays the whole solve: one gleaner passing 0.3 m
  from four columns of a 288-column creation spends 383 field samples and
  4.6 unproved queries an advance, each sample walking about 120
  instructions of its region's tape. It is the cost
  [collision versus drawn mesh](#collision-versus-drawn-mesh) carries for
  relieved ground, met from the side.
- **A pattern law fails.**
  `WorldPatternLawTests.ASortedHandReadsItsAttributeWordAndAStraightMatchesOnlyAfterSorting`
  (`tests/Puck.World.Server.Tests/WorldPatternLawTests.cs:452`) expects no
  straight before the hand is sorted and finds one. The rest of the server
  suite passes (2,661 of 2,664, two skipped). Cause unread.
- **Mesh memory.** A running match holds about 940 MB in the mesh region for
  some 8,900 draws (`world.budget`, read at tick 7,600 on the Steam Machine
  beside a settled timing window), with 4,600 moving slots:
  every entity of both courts is resident at the detail the play camera asks,
  the parked reserve included. A strategy view never stands closer than twelve
  metres, so the detail a body's distance asks for should bound what is
  resident.
- **A dealt lattice's children stand at the placement's height.** A `deal`
  over a `lattice` region gives every child Y zero (`WorldDistribution`), with
  no authored option to stand each on the ground under it, so Ambertide's
  amber clusters are sunk and thickened to cover 12 cm of relief instead of
  following it. Nor can a dealt child be turned by its slot, so every cell of
  one richness is the same cluster facing the same way.
- **A feed whose image did not change still uploads it.**
  `WorldBgraUploadFeed.Write` copies its pixels to the region and stamps a new
  sequence every frame, whether or not `Paint` changed them, since
  `FrameRender` has no outcome that says the image was kept. A still
  256-pixel minimap copies 262 kB a frame and is converted again.
- **A map's viewer mark and its light are the engine's.** The ring's colour
  and size and the heading line's length (`WorldMapProducer`'s feed) and the
  relief light's direction (`WorldMap.Light`) have no authored surface; `dots`
  and `paint` would carry them. The paint also spells two choices as
  sentinels: `contour: -1` for no contours, and `metres: true` beside a ramp of
  bare numbers.
- **`WorldEditEcho.Actor` is optional**, so an echo that answers a principal's
  act can leave it unnamed, as the designation echoes did.
- **`BoardQueries` relaxes a board three ways.** `PathCost` (one source to one
  target) and `HeapDistances` (a field from goals) are both binary-heap
  searches over one topology, and `BucketDistances` a third with a bucket
  queue private to it; a path's cost is the field from its target read at its
  source, stopped early, so one kernel with the frontier chosen by the cost
  ceiling answers all three, and the bucket queue belongs beside `BinaryHeap`
  in `Puck.Maths`.
- **From a review of the session's engine changes, not yet checked against the
  code:** `boardDistance` searches on every firing whether or not its rows
  changed; `BoardNeighbourQuery` carries two prices; the compiler's let memo
  (`DocumentWritten`) spells `MemberPath` a second time; and a held volume's
  table entry moves as its neighbours come and go
  (`SdfWorldTables.SelectVolumes` packs in candidate order), which matters
  only if anything keeps history by entry.
- **Seams in a sculpted ground.** `shore-ground` shows straight steps where
  slabs of different detail meet (a pool's rim and a shoal's edge on the
  south-east flats), which persist once the bakes settle.
- **An articulated look removed without a transition** plays no leave and no
  arrive (`WorldCreationInstances.Transitions`): only the rigid path keeps a
  remnant. Ambertide switches a fallen unit to a wreck look first to get one.
- **A placement attached to a body never showed its `respond` prototype**
  (Ambertide's first pick ring: `attach` to an inhabited placement, `respond`
  on a state cell). The ring moved into the unit's look; the cause is unread.
- **A cel material on a single-box dealt variant** draws with its neighbour's
  material; a plain material draws right.
- **A superellipsoid exponent outside 2 to 8** is refused with no source
  location.
- **`designate` refuses a `cell:row:$each` key**, so a rule cannot aim a body
  at a cell without computing the cell's point itself.
- **An inverse board's writes are under-priced** (`WriteEffect.Cost` charges
  no recompute) and adding or removing a token rebuilds the whole board
  (`StateArena.RecomputeMembership`).
- **`ProjectionLawTests.AShippedSourceProjects("hearthlight/hearthlight.puck")`**
  fails (`rules[12]/locals[1]/expression/instructions[0]/name: kinds differ`).
- **`LspAttributionAndAuthoringTests.CompletionOffersAuthorLetsTemplatesAndImportAliases`**
  fails on Linux, alone as in the suite: completion in a document at
  `file:///probe.puck` that imports a module answers `textDocument/completion
  failed: The value cannot be an empty string or composed entirely of
  whitespace. (Parameter 'directory')`, and its diagnosis logs the same. A
  document at the root of the file system reaches a `directory` argument
  empty; the throwing site is unread.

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
([the bake reference](../rendering/sdf/handbook/sampled-fields.md#the-mesh-bake-samples-what-it-hashed)).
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
(`MemoryAccount.WaitIdle`). Still open:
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
work; until Puck leaves greenfield the lead deploys from `pair-integration`
whenever that helps, without asking ([AGENTS.md](../../AGENTS.md#pucks-purpose)). It builds, caches
and hosts the official world, `worlds/official` (the deployment's `worldName`
and `CliPaths.OfficialWorld`), which composes the gallery package's
modules. The
hosted store's world identity changed with it, so the first deploy of this
change starts the official world on a fresh store. A deploy recovers from
whatever its predecessor left
([CI](../development/ci.md#world-maintenance-and-recovery)).

To run a release:

1. Run the bulk window on the head, and produce each backend's cache set for
   the commit being pushed
   ([the player channel](../development/ci.md#the-player-channel) has the two
   commands). Without new sets the `player` job holds its publish and names
   what to run.
2. Start a validation run on the head:
   `gh workflow run azure.yml --ref pair-integration -f deploy=false`.
3. When that run is green, push `pair-integration` to `main` and
   watch the release to its end. It should deploy, pass the public probe
   (`puck azure test-production` reads the worker's `/healthz` first, so a
   withheld readiness names its reason) and publish the player channel. A red
   step is fixed on `pair-integration` as ordinary work. The hosted dev store is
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

Every other test project the lead's batch runs passes its non-GPU laws in a
Release run. What remains:

- **The sky reading's publication invariant is unreviewed.** Probe lighting
  reads the sky from a device readback of the environment map
  (`SdfWorldTables.SkyReading`, `ReadSkyEnvironment`, `SkyEnvironmentPass.Forget`,
  the settle, and `SdfMeshIrradiance.RefreshLighting`). Its invariant: a reading
  older than the newest projection's copy never lights the probes, and a
  withdrawn one is never used. That is a silent-invariant hazard class, so a
  review by another model family is owed.
  - Also owed: a settled gallery check on D3D12 and Vulkan, of the nave's
    skylights, the window bays and the day cycle held still. `world.residency`
    should show `sky-reading-owed=no` at rest.
  - Also owed: a lab try of a lit panorama fed by a screen, which no committed
    world authors.
- **A possibly load-dependent law:** SdfVm's
  `ADipInsideTheCeilingRendersEveryFrameWithoutABuildOrAnAllocation` failed
  once under a whole-solution run's load. A law whose verdict depends on load
  is made deterministic: bounded by frames or a virtual clock, never by wall
  time or a worker's pace.
- **The build-mode editor's behaviour has no laws.** The editor moved from
  C# to a Puck program (`aimMove`, `aimPlace` and the aim facts), and the 22
  laws that pinned the C# editor went with it. Owner: the RTX 2060. Re-cover
  what running the editor cannot show, against the program:
  - a nudge moves exactly one pitch, lands on the lattice only while snapping
    is on, and undo takes it back;
  - a parented nudge writes back a local translation in the captured world
    frame;
  - a turn turns by exactly one angle step;
  - edits faster than verdicts all land, and a refused one rolls back by name;
  - after a crossing, an edit goes to the world the seat is in, never the one
    it left;
  - each queued edit goes out under the principal that issued it;
  - places made before any verdict mint distinct ids;
  - an undone edit is never restored by the next nudge;
  - a stopped world answers its edits, and its successor takes edits at once.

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
     `puck lease quiet --holder lead --wait 600 -- <puck's absolute path> benchmark --route gallery --backend directx vulkan`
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

First come the structural bounds that keep the frame bar and the memory bar
from being met; interleaved with them, and never starved, comes what the MMO
work needs to be built, tested and measured in the topology that matters; then
the places and features, each chosen as much for what it stresses as for what
it adds. The current focus ([start here](#start-here)) overrides this order
until the owner changes it. Work whose correctness rests on an invariant gets
a short written design naming the invariant and what enforces it, and is built
through to working; the one review that pays, by another family, runs beside
the build
([orchestration](../../.claude/skills/orchestration/SKILL.md#write-and-track-assignments)).

Two milestones the owner set run through the list; an item that serves one
says so:

- **M1: the hosted world is served on Azure and the RTX 2060 plays in it as a
  consumer.** Met when a release installed through the launcher joins the
  hosted authority, shows the served world (`worlds/official`, which composes
  the gallery package), and meets the 2060's own bars.
- **M2: four-player split screen on the RTX 4070, all four seats joined to one
  remote host.** Met when one client process carries four seats, each admitted
  to the same remote authority under its own identity, and the four views
  together hold the 4070's frame bar.

**Before the list:** `main` is pushed once a bulk window and the Azure release
pass; [failing tests to route](#failing-tests-to-route) are fixed at their
causes but gate nothing. Truthful lighting is item 11, the gallery's frame
time items 7 and 10, and the one native-capture gap, the one-command showcase
take, is in [media and capture](#media-and-capture).

**First: what the owner saw walking the gallery root.** A defect the owner can
see ranks at the top and has a lane on its cause; most are an instance of an
item below, and fixing one closes that item too.

- **Findings the walk's lanes handed back**, each owed a lane:
  - the gallery tree met three engine limits: boards gapped 10 mm under the
    78 mm bake cell leave open and non-manifold edges; a limb leaving the trunk
    toward the viewer shows rounder end-on bark cells where the blend favours
    it; fringe leaves seen edge-on read as sticks. A CPU `mesh preview` or
    store audit of the tree takes about ten minutes, itself a rapid-iteration
    defect;
  - a cold `gallery-quick` reached 217 iterations in 600 s and measured no
    chapter (busy machine, no verdict): read the fresh World's boot and first
    bake from a timestamped log;
  - `puck schema --bootstrap` was once seen to leave `obj` assets that needed
    `dotnet restore --force`; not reproduced. If it recurs, list the files
    under `src/*/obj` newer than the run and keep the first build error;
  - the shape station's plinth (`gallery-display`, `displayPlinth` in
    `worlds/standard/architecture.puck`): the CPU twin reads crease and
    narrow-face defects on the console's edges and underside (342 folds, 1329
    flipped at a 6.7 mm cell), the kinds `SdfMeshPathBake.ProjectCrease` owns.
    It belongs to the bake lane that owns the walkthrough tour's mesh audits,
    read against a stored device audit;
  - a windowed Vulkan World outlived the stop's 30 s grace where Direct3D 12
    quits cleanly. Candidates: the drains in `WindowHostPresentation`'s
    `RunTeardown` and `RetiredBuilds.Drain` waiting out a pipeline creation
    inside the driver (a Vulkan drain is now a sliced fence wait that writes a
    stall line every 30 s). Read the hung process's stacks before changing the
    teardown.
- **Reflection streaks in motion** off the arcade cabinet's stripes onto the
  floor; they settle when the camera stops and vanish with
  `world.reflections off`. Item 22's streaks; the history half is item 24's.
- **The tree's barrier films**: outlines of what lies behind drawn over the
  glass, posterised bands, smears in motion and colour spilled below. Item
  22's glass compositing; its draw cost is item 9.
- **Teeth at the shape stations' bases**, above the floor seam in both the
  isolated mesh and the stored D3D12 bake: toggle ambient occlusion, indirect
  light and temporal reconstruction at the seam to find the pass that makes
  the fringe.
- **The architecture**: the climbing wall short of the ceiling, a strip left
  from an earlier layout, lifts standing off their walls, railings guarding
  nothing, and the debug world's ship showing in the gallery. One authoring
  pass over the shell; the [gallery routes](benchmark.md#what-the-lead-runs)
  walk it.

**The owner's labs.** Each is a focused lab in `worlds/debug/labs/` importing
the standard and only what its subject needs, carrying forward work the
quarantined debug world started; the debug world's documents are the source to
port from and are never booted.

- **The water feature** stresses world interactions through one cycle:
  glacial melt, a waterfall, evaporation, then rain or snow, with a high peak
  and waterfall seen from outside the gallery. Stage 1 is visuals, element by
  element (snow, rain, water, ice), each meeting the visual bar in motion by
  day and night, in a concept pack an agent artist writes (`docs/game/art/`,
  Codex as primary artist), every look value authored in the standard. It
  fills [water](#water)'s engine gap 5, and the eye-inside-a-medium check in
  [water](water.md#eye-inside-a-medium), where the scene needs them.
  Stage 2 is the loop, ported from `experimental/debug-world/water*.puck`:
  melt feeds the fall, the fall feeds evaporation, evaporation the weather.
- **See-through lens** (`worlds/debug/labs/lens.puck`): a view a player keeps
  on while running, with zoom levels stepping through successive walls along
  the line of sight. "Visor" and "x-ray" stay out of engine names. The
  mechanism stands (the `cut` camera op placed by `WorldViewCut` over
  `WorldQueryField.Crossings` as `SdfViewClip`, a framing row's `look` and
  body fade, a program's `history` and `shade`, the residency's lead
  `SdfFrameContent.AnticipatedViews`, the standard's `seeThroughLens` with
  `lensSight`, routes `lens-run` and `lens-trail.puck`). Done when, on the 4070
  at the frame bar, the lab's route shows: the cut steady while running and
  turning, changing focus only when its wall leaves the line or the zoom
  steps, every change eased; the cone about to be revealed made residency
  demand first, so no arrival placeholder is seen; uncovered pixels starting
  with fresh temporal history, no smear from reflections, filtering or probes;
  the frame bar held with the lens on; and the authority deciding what is
  revealed (geometry seen through, entities behind a wall only when sent).
- **Companion lab** (`worlds/debug/labs/companion.puck`, route
  `companion-run`, [the lab book](../../worlds/debug/labs/README.md#companion)):
  following through turns, stairs, jumps and a jetpack climb, idling, evading
  a swing; hover, pulse and lead guiding, as quests, lock-on and marks write
  it; interests, threats and sounds; roster switching and one companion per
  player with two seats; the carried torch (`companionGadgets`,
  `companionTorch`, `questWaypoints`, `companionQuest`) and the companion's own
  eye (`companionEye`). Remaining: the done list judged in the lab; the lock-on
  sign (the companion flies to the target query's candidate before the press,
  [play](../decisions/play.md#the-game)); and the torch's aim. Its beam
  keeps the flashlight's 7° downward pitch from about 1.4 m, landing about
  11 m ahead, because `faceAt` turns yaw only: the carried light needs a pitch
  aim at its target (an attached light that tracks a point, or a pitched
  `faceAt` for a flying body), reusing an existing look-at.
- **Diegetic benchmark walkthroughs in the gallery** (the gallery integration
  the owner described): the player's route (lifts, the climbing wall,
  terminals, the button and its net, seats, the toybox, the portals' mirrors)
  and the companion's continuous fly-through past the most visually stressful
  places, the camera chasing the companion, each measured as a benchmark route
  is (frame statistics, conditions, settled stamp, counted work by chapter).
  After the companion lab, the camera-subjects lane and the cinematic shot.
- **The companion's introduction of a place** ([play](../decisions/play.md#the-game)):
  the gallery's prototype (`worlds/gallery/introduction.puck`, `gallery.intro`)
  flies keys interpreted from the owner's recorded rough
  (`world.view.trace begin now`) as an engine `curves` points-form path walked
  by distance, eased gaze windows and pace changes, seen through the
  companion's eye as a seat framing the seat's camera flies into from the
  player's shoulder and cuts back from at the end (`cutBack`). It threads
  level 1's nets through a mesh opening (`galleryNetOpening`, from the net's
  own grid). Its shot is `worlds/gallery/introduction.scenarios.json`, judged
  by `puck motion` (sheet, track and figures). Remaining, in order:
  - a `puck` verb that fits keys from a recorded camera track (smoothed path,
    gaze subjects found where the look converges), hosted by an existing
    authoring verb if one fits;
  - the guided flight has no navigation or avoidance: a companion left on the
    slab above the entrance cannot fly down to the tour's first key, so the
    start poses it there; a key at a net's bay centre meets its middle strand
    and stalls the body there, so crossings name a mesh opening; a loop 2.25 m
    over level 2's south aisle near (34.6, 11.3, 17.4) struck something no
    static placement holds (a game station's body is the suspect, unconfirmed),
    so the loop flies 0.6 m higher; the tour ends itself when the body is held
    `follow.reach` behind for `stall`, a safety net rather than the fix;
  - hold the seat during the tour: the end poses the companion at the start's
    shoulder, which is the seat's only while the seat stays there (the skip
    press, the seat's `jump`, is not yet confirmed from a real controller);
  - once a seat framing's condition read its fallback while
    `introSeat[0]` was 1, after a series of live reloads, until a console
    write of the cell; not reproduced since;
  - move it into the standard (`worlds/standard/`) with its start condition,
    which must not fire while a benchmark route plays.
- **Companion fly-throughs players can switch on**: entering a major place,
  a player's companion may fly through and map it. Authors mark points of
  interest (approach direction, a move such as orbit, rise past or sweep
  along, speed and dwell); the order follows the tour's flow (long height
  sweeps, a consistent turning direction, no backtracking); a seeded,
  persisted `Puck.Maths` stream picks points, direction and offsets; paths
  keep clearance from the field, test line of sight through it and are fitted
  with the cinematic shot's cubics; look critics score many generated tours
  and each place's shot bounds are tuned until the worst is still good. Risks:
  streaming ahead of a fast flight, and the frame bar.
- **Dense forest lab:** the prior-art forest
  (`experimental/debug-world/forest*.puck`, [dense landscapes](#dense-landscapes))
  dense enough to stress instancing, streaming, shadows, foliage and its
  memory bar, with its own benchmark route on the gallery routes' model.

Small defects found on the walk:

- `world.screenshot … presented N` prints its luma-range counts with no
  settled state, so a burst taken while lighting converges reads every lit
  surface as flickering. Name the window's settled state, as
  `puck_capture_frame`'s settled still does.
- A World booted from a worktree finds only shipped homebrew, because
  `toyboxLibrary` reads the checkout's untracked `roms/`: make the local
  content folder one per-user setting every checkout reads.
- `world.placements` prints a scale as `Puck.Assets.Documents.DocumentScalar`
  (no `ToString`).
- `surface.curvature` is constant per triangle (the gradient of linearly
  interpolated normals), so curvature-driven paint (barkFace's collar and age,
  weathering's `edge`) draws triangle patches: take a smooth curvature from
  the field or per vertex.

**Next after the owner's pair session: the side-on lab and the mouse hole**
(the lead owns it). A side-scroller of a shipped stylised game's quality, from
Puck's own art with the Moth, in `worlds/debug/labs/`, stressing cross-world
rate differences, 2D expression, cameras and contact. The engine gains,
generically, with every concrete choice authored in the standard: an authored
orthographic or fixed long-lens camera projection (today only shadows project
orthographically); motion constrained to a plane; precise platform contact
(exact ledges and walls, one-way platforms, cling and wall-jump surfaces,
coyote time and jump buffering as authored motion); a world ticking faster
than 30 Hz where its feel needs it. Then the gallery exhibit: a flat-looking
mouse hole whose surface shows the side-on world; entering it flattens the
Moth (a form and look switched by register) across a portal into the lab, and
leaving restores her. Done when a player plays the lab at its own rate inside
the gallery's frame bar, the crossing reads with no explanation, and each
engine piece is proven in the lab first.

**The foundation: measurement first, then what the measurements show.**

3. [high] **Station-arrival hitches** ([the CPU frame](#the-cpu-frame)):
   moving between stations drops many frames on the 4070 and the Steam
   Machine, from capture, prepare and pack spikes and collections. Take a .NET
   trace on the route and find the large-object allocations and per-arrival
   rebuilds.
4. [high, M1, M2] **Client/server play** (owned by the Steam Machine
   partner): a seat joined to an authority on another machine plays the
   gallery root as it plays locally, with sane prediction and correction
   counters on the benchmark route with `--remote` (`steam-machine` profile:
   60 FPS at 1920×1080, 6 GiB device / 8 GiB host). Its parts keep their own
   next steps, and the [gallery routes](benchmark.md#what-the-lead-runs) are
   its first benchmark:
   - [delivery](#delivery-launcher-and-ci): [the release](#the-release), then
     the consumer-class partner's hosted leg;
   - [a hosted world on a client](#a-hosted-world-on-a-client): visitor
     admission granting `Control` over stations (`visitorAdmissionRow` with
     `gameStationControls`), tables, terminals and machines; cross-machine
     `gallery-quick` prediction and authority clock lag; cross-world window
     relays once portals route across worlds; and the unbuilt steps of
     [the design](remote-content.md#the-design);
   - [a multi-seat client](#a-multi-seat-client): the memo's step 2, a
     member's proof, then one stream per world;
   - [the benchmark](#the-benchmark)'s route against a remote authority and
     its four-seat route, without which neither milestone has a verdict.
5. [high] **Face lights at night** ([lighting](#lighting-and-gi)): `views`
   rose from about 2 ms by day to about 12 ms at night on the RTX 2060 (2 to
   7.65 lights per lit cluster). Open: re-read `views` at
   night on the 2060 (`views-filter`'s `cluster-lights`, `views`'
   `lights.faces`); bound openings (`SdfScreenFace.Opening`, whose
   `m_screenReach` in `SdfWorldTables` is still infinite); fold far or dim
   static faces into the irradiance volume alone rather than walking every
   resident screen slot in `SdfWorldTables.PackFaceLights`.
6. [high] **Specialization and pipeline caching**
   ([edit to running](#edit-to-running-hot-reload-and-boot)): `SdfShadeKernels`
   compiles one unit per program identity, cached through `ShaderCompiler`
   across warm boots; re-read warm-store boot times on the RTX 2060 and check
   whether `cel+ink` still compiles under two identities.
   `SdfWorldPipelines.BuildOrder` starts `TableKernels` first, then longest
   bytecode first; check on Vulkan whether the first frame still waits long
   for the glass, sky-environment, bloom and display pipelines.
7. [high] **The views chain**, the largest GPU cost on every machine (9.2 of
   15.1 ms on the Steam Machine; probes, glass and views lead the 51–61 ms
   gallery timings). The structural answer, not shaving: views-probes at a
   lower rate or resolution, reused while their inputs stand, and a moved-only
   frame shading only the tiles its moved draws cover.
   [The frame budget](frame-budget.md) holds the design and
   [the per-pixel section](#the-gallerys-per-pixel-cost-and-its-leads) the
   leads.
8. [high] **Memory** ([residency](#residency-and-streaming); owned by the RTX
   2060 partner): cut shadow layers (about 370 MB on the 4070) and screen-size
   targets (about 650 MB); close [the Deck tier's packet](#memory-on-the-deck-tier)
   so a world is resident once however many views show it, far or unseen work
   streams, each device holds its host and device bars in play, and a player's
   bake degrades rather than fails.
9. [high] **Glass draws at collapse level 0 only** (1.77M triangles in the
   gallery): give glass the opaque draws' level selection.
10. [high] **Background GPU work past its service deadline**: probe and bake
    jobs, the 29–36 ms fences on the RTX 2060. If the overrun names
    `structure-bottoms`, bound bottoms per job by host cost
    (`SdfMeshProbeGpuWork.Rays.cs`). The bake's GPU work needs a per-frame
    budget too: a rebake after a window resize holds the GPU about 30 ms a
    frame on the Steam Machine.
11. [high] **Lighting reports and converges truthfully**
    ([lighting](#lighting-and-gi)), on the RTX 4070, RTX 2060 and Steam
    Machine:
    - floor admission never fires: under a device budget below the fixed
      owners' total, the device pool's `over-limit-grants` stay `0` and
      refusals climb
      (`sdf.gpu-work/probe` on the 4070; `world shadows` on the 2060 and Steam
      Machine);
    - the irradiance floor law passed while the live path failed: make the
      law drive the state the live World reaches;
    - `settled` is reported falsely about 10 s after a sky change and
      throughout a refused budget on the 2060 and Steam Machine, and under
      refusal the 2060 draws night pure black;
    - a sky change leaves rainbow streaks on the roof panels and a
      daylight-bright hall where a fresh boot shows dusk;
    - the low-budget shadow lattice does not recover when the budget returns
      (Steam Machine);
    - a moving companion star on the 2060 and Steam Machine: holding `day`
      leaves the `pair` clock turning its light, which owes every read probe
      a relight within its age bound, more than those devices relight, so
      `moving-relight-behind` is truthful
      ([mesh GI](../../.claude/skills/rendering/references/mesh-gi.md#what-counts-as-a-lighting-change)).
      Read the relight rate after kept directional visibility
      (`sdf.mesh-gi.visibility-kept`) against `needed-per-second`; if it still
      falls short, the relight's per-probe cost or the budget's age target is
      the next lever;
    - a red smear across the top-floor wall between the portal frames at
      morning and evening sun, and stair-stepped sun-shadow edges in the light
      lab on the Steam Machine at the default budget.
12. [high] **The light lab's corner leak at medium quality**
    ([lighting](#lighting-and-gi)): a probe strictly behind the receiver's
    offset tangent plane weighs zero when any probe in front carries weight;
    then probe classification. Check at the corner and a pillar silhouette at
    both qualities.
13. [high] **The Linux and RADV bring-up** ([Linux bring-up](#linux-bring-up)),
    run by the Steam Machine partner beside client/server play. Remaining:
    calibrate the live field slice's band budget from the pass's own
    timestamps rather than an evaluation count, and its per-tile entry
    selection (about 0.7 ms a tile on RADV); `HostThreadClass` for the
    creators still at `Normal` (recording, audio, camera and gamepad threads,
    console writer); the instance-level field walk; the stair-stepped
    sun-shadow edges (item 11) and gallery GPU timing (item 7). Filing the
    Mesa ACO defect is an [owner decision](#owner-decisions); the bake's
    per-frame GPU budget is item 10's.
14. [high] [The CPU frame](#the-cpu-frame)'s remainders: the step thread's
    readings, the field queries' build order, the cold-bake churn with a
    `gc-verbose` trace deciding the collector's settings, and the tick's
    crowd costs. Success: the frame thread under 3 ms in the gallery at 2560
    by 1440, and a crowded world's headless authority at 30 Hz on the quiet
    RTX 2060 (a live crowd lab replaces the prior-art city that read it).
15. [high] **The rules engine, rock solid and fast** (owned by the lead
    machine's Claude lane). In order: an honest admission price, stable admission under
    load, and a `dotnet-trace` of the stress lab with what it shows fixed at
    the cause; then the board kernels, correct at every size and edge and with
    anchored boards, measured under the stress lab, with the board-games labs'
    answers checked against an independent computation.
16. [high] **The avatar modules, and the small labs cleaned** (owned by the
    lead machine after a lane frees). Examine the modular suit and body under
    `worlds/gallery/avatars/moth/` for engine flaws and performance; clean the
    small labs' visual flaws ([the lab book](../../worlds/debug/labs/README.md)),
    the Moth lab's close views first, then the heavier gallery; a flaw that
    meets an engine limit goes to its engine item first.
    [The visual bar](#the-visual-bar) holds the open flaws.
    [H10](hub-and-saves.md#build-order) holds fetching a module from another
    host. The Moth cannot travel as a module yet: her suits' and body's
    drivers read world rows her own rules write per body
    (`state.dashPose.$body`, `airPose`, `bootBoost`, `blink`, the worn
    screen's raise) and dynamics and curve rows (`gait-pace`, `power-suit-stride`)
    that no module carries. Fix it in the module: per-body presentation state
    moves to body registers the module carries, the rows her rig reads travel
    with it under its hash, and her pose easing becomes presentation programs
    the module carries ([decision](../decisions/play.md#a-player-an-avatar-and-the-suits-it-wears)).
17. [medium] **Arithmetic in the right place:** affine bounds in `RuleBounds`
    where repeated reads of one value correlate, and units of measure on live
    state slots and rule parameters, erased before the tick loop.

**Interleaved: what the MMO work needs in order to be built, tested and
measured.**

18. [high, M1] [The player build's cache sets](#the-player-builds-cache-sets):
    a complete set of both backends and both targets exists; its push and the
    consumer-class partner's own boots are owed.
19. [high] [The debug world at MMO scale](#the-debug-world-at-mmo-scale): the
    verb that connects a crowd of bot peers and measures replication and
    egress; beside it, [replication](replication.md)'s generated records,
    which is also [code size](code-size.md)'s step 3.
20. [high] [CLI and lease machinery](#cli-and-lease-machinery): windowed
    admission and the GPU lease, which cost lanes hours; then one built CLI
    ([iteration](iteration.md) step 9), which ends the stale global tool.

**Then, each chosen for what it stresses.**

21. [high] [The debug world at MMO scale](#the-debug-world-at-mmo-scale): the
    town, a moon on another authority, and live authoring on the hosted world.
22. [high] The rendering walls the gallery already shows
    ([the visual bar](#the-visual-bar)): glass washing out and stair-stepped
    reflection streaks across glass, floors and piers; coloured light through
    glass; emitters too weak at night; the haze, the black smudge and the pier
    blotches; level 3's portal mirrors reading milky, with a wavy lower edge
    and a sliver of colour beneath it, beside a jagged light seam in the wall
    (the introduction's shot ends on one). The gallery's visual pass waits on
    the current focus.
23. [high] [The visual bar](#the-visual-bar)'s engine gaps, each ahead of any
    look lane that would sculpt around it, in this order (the lead's
    decision): the water's gap 5 ([water](#water)), the terrain
    pass's steps ([the valley's terrain](#the-valleys-terrain)), the contour
    rule and the moving cutter ([bake detail](#bake-detail)).
24. [high] [Temporal](#temporal-shimmer-and-cadence-flicker): a still view
    keeps faint (one or two luma steps) edge shimmer at depth and ink edges.
    The jitter period that follows the render scale ([rendering](rendering.md))
    is a separate step.
25. [high] [Bake proportional to change](#bake-proportional-to-change): the
    bake samples a dense lattice in about twenty round trips a group; its
    replacement samples in one round trip a stage from one root-search source
    with coarse-to-fine pruning, and the CPU-stage cuts follow.
26. [high, before the hosted world admits players] [Security review](#security-review):
    the write door's remaining leaks, then
    [disclosure](disclosure.md#the-build-order)'s next steps and what
    [rule faults](#rule-faults) lists as not built.
27. [high] [Edit to running](#edit-to-running-hot-reload-and-boot):
    [iteration](iteration.md)'s step 5.
28. [high] [Residency and streaming](#residency-and-streaming):
    [the streaming plan](streaming-and-memory.md#the-build-order)'s next step,
    and the mesh region's growth without a second buffer on Vulkan.
29. [high] [Lighting and GI](#lighting-and-gi): emitters integrated over their
    solid angle, then what the GPU trace still owes under a moving sun.
30. [high] [Refactoring campaign](#refactoring-campaign) and
    [code size](code-size.md): the generator families, as parallel lanes.
31. [high] [The benchmark](#the-benchmark): stage 4's remainder, after item
    4's remote-authority and four-seat routes.
32. [high] [Transfers, federation and server](#transfers-federation-and-server),
    [dense landscapes](#dense-landscapes), [transmission](transmission.md) and
    [test runner and replay](#test-runner-and-replay) (the body's write door
    from step D5), each at its plan's next step.
33. [medium] [Collision versus drawn mesh](#collision-versus-drawn-mesh),
    [certified field contact](#certified-field-contact),
    [language and authoring](#language-and-authoring) and
    [author leaks to the standard](#author-leaks-to-the-standard).
34. Then, by ordinary priority: [the port](#port-the-experimental-worlds-missing-features),
    [rigid bodies](#rigid-bodies-and-physics),
    [MCP](#mcp-and-the-operator-attachment), [sweep](#sweep-and-visual-checks),
    [card tables](#card-tables-in-the-board-game-room),
    [debug tools](#debug-tools) and [depth of field](#depth-of-field).

## Beside the queue

Unranked work beside the queue; the windowed checks owed are
[the verification debts](#verification-debts).

**The ground heights' probes still take eight samples a column.** Each column
of `WorldGroundHeights` starts its probe within a column's edge of its block's
highest ground and closes the gap by over-relaxed sphere steps. On the highland
that still takes about eight field samples, three quarters of the derivation:
beside a slope a step closes only a share of the gap. A secant through the
last two samples lands on a planar surface at once, but proving the air above
its root empty failed on the highland. A box bound of the field is too loose
there, since the floor's relief is noise, and `ChartSlopeBounds` was costly
and seldom certain. A cheaper proof of a single crossing (a Lipschitz bound of
the field's slope down the column) would make the secant pay. Failing case:
`puck map worlds/debug/labs/highland.puck --pixels 400 --no-scatter` reports
8.4 samples a probe.

**A shape's step clamp can hang on another instance.** `ShapeStepScaleAt`
comes from a walk of the whole stream (`SdfProgram.FindMagnitudeReaders`). A
detail soft blend in one instance can lift a clamp on another instance's shapes
and change their values. A ground tile's key names the step scale of the whole
field and the contents of the instances that reach it
(`SdfFieldEvaluator.TryRestrictOver`), so it usually changes too, but not
always. The tile would then keep heights derived under the old clamp. Making
each shape's clamp a function of its own instance closes it.

**An authored smooth radius past half a metre is clamped without a word.**
`ShapeDocument.SmoothRadius` clamps to `ShapeDocument.MaxSmooth` (0.5 m),
and the canonicalizer writes the clamped value, so `smooth: 16` validates and
draws a half-metre fillet. Failing case: the highland's terrace, authored as a
smooth union of 16 into the floor. The compile names an authored literal past
the clamp (and the onion and dilate clamps alike).

**A creation the program builder refuses stops the whole World.** A jitter
domain whose prototype's reach plus half its jitter passes half its spacing
validates (`puck compile --validate`, whose `CreationCanonicalizer` checks only
the jitter against the spacing), and then `SdfProgram.CellJitterLipschitz`
throws at composition and the host stops. Failing case: a stepping-stone box of
half extents 0.6 x 0.45 x 0.55 m, rounding 0.12, jittered 0.35 m on a 1.6 m
spacing (`puck creation stats` reports it; the World dies). The fix refuses the
one creation by name and draws the rest of the world, and the compile reports
what `creation stats` does.

**Reviews owed**, findings-only, each by a family other than its author's
(Codex or Antigravity), on landed work in the review-only classes of
[hazards](../development/hazards.md#silent-invariants):

- The bake's demand tiers' cache identity and publication (`SdfMeshTier`,
  `SdfMeshDemand`, `SdfMeshPathBake.Retier`): an invariant kept by convention.
- The exposure readback's slot lifetime (`RenderGraphSlotResults` to
  `SdfViewExposures.Publish`): GPU fences and resource lifetimes.
- The tour's withhold: a frame held for lighting is withheld and the lighting
  drains on the frame's thread (`SdfWorldPasses.WithheldOf`,
  `SdfGpuWork.Drive`), a wait across threads.
- The hub plan's [durable images](hub-and-saves.md#durable-images), a design
  review beside the build of its step H7a, which does not wait for it.
- The temporal reconstruction, a cross-family renderer review
  ([sweep](#sweep-and-visual-checks)).
- What a node commits when it hands a frame over: a deferred submission that
  never reaches the queue is rolled back at the hand-over's settle
  (`ShaderPipelineRenderNode.SettleHandOver`); whether every commit a package
  makes on submission rides that checkpoint (the far cascade's camera, the
  preview, armed captures, the residency's upload ring) is unread by another
  family. The two backends' fenced submit flows are also one flow written
  twice beside `GpuSubmissionBatch`.
- The ray-query acceleration structures' lifetimes (`SdfMeshProbeGpuWork`'s
  ray path) under a rebuild and a device loss.

**Measurement requests** for one quiet window. A tip-only reading runs
`puck lease quiet --holder lead --wait 600 -- <puck's absolute path> bench frames …`
([reference](../reference/cli.md#puck-bench-frames)); a before-and-after pair
is filed with `puck measure`. Run against the gallery or a lab, never the
retired debug world.

- The glass-shadow falls and meadow-rates requests wait on the streaming
  plan's step 4, which rebuilds the `world.wait residency` that refuses them;
  freeze the affected World builds again after it. A longer harness wait does
  not establish residency.
- The Steam Deck's frame-bar reading, owed by the [rendering plan](rendering.md),
  waits for a Linux player build.
- The cold bake against the one-minute figure
  (`bench startup worlds/gallery/gallery.puck --bake --backend <backend>`
  through `puck measure`), and the cold-bake pause comparison, at least three
  alternating runs with collections read from the trace; the cold-bake harness
  itself fails first ([CLI](#cli-and-lease-machinery)).
- The field-query counts ([frame-time findings](#other-frame-time-findings)),
  and the gen2 count and pause per 45 s settled, standing and walking.
- The shade matrix's remaining device rows (author shaders step 2) and the
  cascades' exit-layer frame time ([lighting](#lighting-and-gi)).
- The views pass and the relight's local part against an EV 7 exposure floor
  ([lighting](#lighting-and-gi)).
- The slow-present reading (`world.target 10`, then 5, then 20, from a cold
  store, both backends), as
  [step 3's check](streaming-and-memory.md#step-3-one-reservation) states.

**Retire the creation frame migration.** No branch on origin holds a
`puck.creation.v1` creation. Delete `CreationFrameMigration`, its registration
in `PuckMigrations`, `CreationDocument.RetiredSchema`, the refusal
`CreationCanonicalizer.Validate` gives it, and
[puck-dsl](../../.claude/skills/sdf-authoring/SKILL.md#the-creation-frame)'s
section.

## Owner decisions

Every call that waits on the owner: what the engine should do, and the
owner-only actions. A look value is not a call (AGENTS.md, "Authors rule"):
the owner corrects the debug world's looks as its art lead in the sittings
below, and no step waits for a sitting. An engineering call is the lead's and
sits in its packet as a "Decide" line.

**To decide now:**

- **The Mesa ACO spill bug**: the cause is Mesa's scheduler and the report is
  drafted ([the upstream page](../upstream/mesa-aco-gradient-spill.md)). File
  it upstream with the reproduction, or leave it.

Owner-only actions beyond pushing `main` (the [security review](#security-review)'s
remainder blocks admitting players to the hosted world, not a development
deploy):

- **Reporting the .NET 11 JIT GC-hole** to dotnet/runtime, with the BCL-only
  reproduction ([delivery](#delivery-launcher-and-ci)).
- **An Azure OpenAI chat and embedding deployment**, which real-model runs of
  the agent harness and embeddings need ([debug world content](#debug-world-content)).
- **Restoring test requirements** and the suite's keep-list: which deleted
  guards over non-code files return, if any ([tests](#tests-suspended)).
- **Calling for qualification**, which returns the
  [quarantined gates](#quarantined-gates).
- **Hardware for the rendering measurements**: a Steam Deck and an HDR
  display, once the engine meets both bars on the RTX 4070. No fundamental
  work waits for them.
- **Playing with real devices.** Every agent's World boots with
  `--devices none`, so the press's keyboard lamps and the bard's pad pulse on
  the beat have been read, never felt; both show in a World the owner starts
  with `--devices all`.

Sittings, each the owner's eye on a running World:

- The Moth and the swallow, in a pair session ([the visual bar](#the-visual-bar)'s
  pair-session item), including gloves or bare hands on the off-suit pilot
  (sheet 04 draws gloves).
- The outdoor lighting direction: sky colour and fill, sun colour and height,
  shadow softness and haze ([lighting](#lighting-and-gi)).
- Feel: the Moth's walk, run, turn and lean values, the dash, first person in
  the lift and stairwell ([motion](#dual-stick-play-and-the-moths-motion)).
- Looks: the faerie; the board room and the card tables, card faces included;
  the lift panel and reach boxes; the gallery inspection lever's values; the
  glass exhibit on both backends; whether `motion-pulse` reads right now that
  its petals and core blend in their own groups; the bloom's scatter of 0.04
  and radius of 0.08; how strongly distance fades toward blue
  ([terrain pass](terrain-pass.md)).

Open calls, each with its sides:

- **The mirror construct.** G16 as recorded: each limb a template over
  `side`, with nothing new in the language. Or the
  [modeling authoring plan](modeling-authoring.md)'s `mirror` block, lowered
  through `CreationMirror`, on the evidence that three lanes hand-mirrored
  three creatures; it would supersede G16. It rides on the owner's review of
  that plan, before its slices are dispatched.
- **Which of the Moth's halves is right** where they do not mirror: the right
  back pod's 40 parts (ids 1200 to 1240) are rotated differently from the left
  pod's (1100 to 1140), and `sideLock`'s position and `kneeGuard`'s profile
  differ. Either construct above then mirrors the chosen half.
- **The chase camera with its back to the stair wall**: swing the boom, rise
  over the wall, or switch to first person there
  ([motion](#dual-stick-play-and-the-moths-motion)).
- **GameInput**: ship or require its redistributable, which the Share button,
  the Elite paddles and more than four pads need, or stay on the inbox runtime
  ([input](#input-channels)).
- **Feet inside session scenes.** Bodies in screens and portals plant their
  feet, which adds surface probes to those scenes, or stay as today with no
  field (`WorldSessionStampSource`).
- **A cube projection for screens on shapes**, beside the sphere the owner
  asked for, or sphere and cylinder alone
  ([screens](#screens-on-curved-and-general-sdf-surfaces)).
- **The lift**: go on its displays as one emulated machine and its ride as an
  authored motion program, or leave both as they are
  ([debug world content](#debug-world-content)).
- **An animation lane for the Moth**, judged through `puck motion` contact
  sheets: go, or wait ([motion](#dual-stick-play-and-the-moths-motion)).
- **Eval cases cut from real lane transcripts**: allowed, or hand-written
  transcripts only, since session transcripts are sensitive
  ([agent tooling](#agent-tooling-and-skills)).
- **A companion's wait at a door** while its hop home stays pending: the
  player may wait for it, or goes on alone and is told
  ([custody protocol](companion-redesign.md#10-owner-calls)).
- **The Steam Deck's transmission budgets**, with the design's choice first
  ([the plan's calls](transmission.md#the-owners-calls)). Transmission's looks
  are authored values the lead sets and the owner corrects as art lead.
- **The streaming plan's two questions**, which have defaults and block no
  step: how pressure feels on a turn, and what a character shows at its floor
  ([the plan](streaming-and-memory.md#the-owners-questions)).
- **Three calls deferred until their systems mature**, each with its
  engineering consequence in
  [the register](../decisions/worlds-and-federation.md#the-owners-deferred-calls):
  the casino product (table-local score, earned or purchased chips, tradeable
  stakes or real money, and for whom); whether Puck builds dealing that hides
  cards even from the dealer; and how the standard's layer move feels (a
  transition area out of combat, or a countdown in place with a rising
  cooldown).
- The ideas [awaiting review](#awaiting-the-owners-review).

## Work packets

Each packet names its owner, severity and next step; its items keep base's
`[high]`, `[medium]` and `[low]`. An item names its defect or goal, the file
or symbol, and its next action or check.

### Module ownership and contracts

Owner: the lead machine. The module model (parameterized `use`, document
imports, `defaults` refinement) stays. What it lacks is one agreed answer to
what a module owns and what a caller may depend on. The import export check
resolves each reference in its own namespace (`WorldModuleExports`, the same
`SpaceOf` the alias rewriter maps by). These remain:

- `[high]` **`use … as` does not enforce exports.** The expander
  (`WorldDocumentEmitter`, the `use` expansion) validates a module's exports
  against its declarations, strips them, and merges the instance. A host can
  then read `a.secret`, which the kit never exported, and it validates. This
  needs the owner's ruling before it is built: under `use`, does a module
  that declares no `exports` stay transparent, or become private as under
  document imports?
- `[medium]` **A module parameter's contract cannot promise a readable row.**
  `Module exporting score` (`WorldModuleExports.Provides`) is satisfied by an
  export of any facet and any kind (an exported placement `score` passes),
  and by the last segment of a nested export. The module relying on the
  contract then fails later, with an unrelated-looking rule refusal ("'score'
  names no declared state row").
  - Next: a checked contract naming the kind and the facet (read, act on or
    bind), resolved through the same namespaces as the import check.
- `[medium]` **Renaming an instance alias silently restarts its live rows.**
  Reload continuity (`WorldDocument.RestoreStateRows`) matches rows by their
  emitted name (`a$score`), so `use kit as b` in place of `as a` makes every
  row of the instance new.
  - Next: the reload names the rows it restarts because their names changed,
    and an explicit rename carries them. Never guess that two similarly
    shaped rows are one.
- `[medium]` **One resolved module map.** For any reference, one map answers
  which declaration it bound to, in which instance, through which export or
  refinement. Built on the name registry (`WorldModuleNamespace`,
  `WorldSpelledNames`), it serves the export check, editor navigation and
  edit invalidation. Kept expansion then skips unchanged instances rather
  than re-expanding them to rediscover their names.
  - Proof: two instances of one kit, plus an unrelated placement sharing an
    exported row's name, plus a one-instance edit. Required: correct
    bindings, unchanged live state in the other instance, identical warm and
    cold outputs, and a measured save-to-preview gain.

### The CPU frame

Owner: the lead; specialists build · high · Next: the frame-thread trace on
the integration head ([verification debts](#verification-debts), item 2),
which orders the items below. This packet tracks the replacements that take
work off the frame thread; the cuts in
[frame-time findings](#other-frame-time-findings) wait behind them.

1. **The authority's step off the frame thread** (`WorldStepThread`). Left:
   the lead's readings, and `host.frames` reporting the step thread's
   allocations.
2. **Presentation queries stop interpreting the field on the CPU.**
   [Field programs](field-programs.md)' order holds what remains. A town's
   feet are hundreds of probes a frame over a zone-sized field, so a query's
   cost must follow the neighbourhood, not the world.
3. **Background garbage leaves the shared heap.** Left:
   [the cold-bake churn list](#engine-job-system), and a `gc-verbose` trace
   during a cold bake read by generation and allocating thread.
4. **A tick costs what changed.** Left for a crowd, largest first as sampling
   of the city's tick attributes it:
   - **Every world's tick walks its bodies several times.**
     `WorldRuleHost.DeriveValues` compares every awake body about twice a
     tick; `WorldRuleHost.ResolveNearestBody` walks every body on each
     `nearest` derivation (wants a spatial query, re-read only when a
     candidate's pose or liveness moved); `WorldEventFeed.CollectRegions`
     tests every changed body against every place and a moving region every
     slot; `WorldSessionSink.DeliverSnapshot` delivers every body to an
     observing painting's session each tick. Check:
     `world.tick.fact-slots`, `world.tick.nearest-cells` and
     `world.events.region-body-tests` fall toward the bodies that moved.
   - **The input standings are still walked.** `RefreshPermissions` and
     `TrySynchronize` visit every producer-driven body's owner about three
     times a tick. One gate over every source a standing reads skips the walk
     while nothing moved: the population's facts need one version moved at
     their setters, the selector rows the arena's row versions, and the
     owner's epoch and producer an invalidation where the runtime changes
     them (`RecordProgramStanding`, every `standing.Valid = false`). Land it
     with a mode that walks in full beside it and refuses a disagreement.
     Check: `world.tick.input-refreshes-standing` and
     `input-synchronizations-standing` fall to zero in a still town.
   - **A producer's changed image passes the whole admission** (70 to 330 a
     tick in the city), and its axis samples enter a history nothing reads:
     keep history only where a pattern, crossing or rule can read it.
   - **Every follower session still takes a record**
     (`WorldOutputHub.RecordSnapshot`), though followers present the
     leader's mirror (`WorldImageClasses`, `WorldSessionMirror.Presented`);
     judge a sink as a follower at the fan-out, and stop building one scene
     per session in presentation. Check:
     `world.boot.session-entries-delivered` and `session-cells-delivered`
     fall to one stream per authority and class, `session-snapshots-followed`
     counts the rest.

   Left, in the order the debug world spends them:
   - **An arm that would change nothing.** A Level rule posing a body every
     tick (`poseCell` holding a cursor or lift car) queues an arm on every
     firing and makes the host derive every slot's facts again. The arm's
     delivery must answer that the body is already as it would leave it,
     with pose, velocity and rest named as host facts in the firing schedule.
     Check: `world.budget.rules --spent` shows `armed=` fall to the firings
     that moved a body, and `world.tick.fact-derives` falls with it.
   - **Fact derivation on the slot notes:** `WorldRuleHost.DeriveFacts`
     becomes the slots written ([the body state door](body-state-door.md)).
   - **A scoped replay's fold:** `WorldPopulation.AppendContinuationHash`
     folds every body of an active scope every tick; the body state door's
     entry and reader step makes a parked slot encode nothing.
   - **The step's restore snapshot:** `WorldBody.CaptureMotion` still copies
     pose, motion, clocks, program, tape and registers eagerly until the body
     state door moves them behind holders; taking a producer-driven step's
     one-tick input images before the restore point opens saves about a
     megabyte a tick in the city, once the durable input's writes follow the
     same order.
   - **A sweep's unmoved bindings:** `RuleDueList` keeps per-binding dues for
     body sweeps only, so a placement-pose sweep is swept whole whenever any
     inhabitant moves.
   - **Host-owned field rows:** a rule folding a field lattice's rows
     (`WorldHostOwnedCellOperand`) is volatile and fires every tick; a lattice
     row needs a version the host can answer.

   At scale, a zone's rule cost follows what its players touched this tick.
5. **A world is produced by its own job, only for a frame that shows it.**
   Left: the pipeline across frames, if the host world's chain
   still bounds a frame. Check: `world.counters sdf.captures` across a
   benchmark chapter, `run` against `held`, with `packed-on-worker` and
   `uploaded-on-worker`, beside `host.frames`' capture and pack parts.

### The player build's cache sets

Owner: delivery with rendering · high, M1 · Next: the cache sets for the next
release ([the release](#the-release), step 1), then the RTX 2060's boots of
that release. [The plan](runtime-and-delivery.md#the-player-build-and-its-channel)
owns the programme; this packet holds what it does not.

- [high] Both backends' fills and all four target checks
  (`rtx2060@1920x1080`, `rtx4070@2560x1440`) have run complete on the 4070.
  Owed before the 2060's reading: that set written to the deployment's storage
  (`puck world caches produce <folder> --host azure`, the lead's, once the
  producing account can write there). Check: `rungs-missed` less
  `rungs-missed-live` is zero; an unsettled check names what holds each bake
  in `player.json`'s `unsettled` (`SdfMeshPathBake.DescribeUnsettled`), a
  missing one each tier in `missed`.
- [medium] One cache set for both backends would halve the fill and the
  shipped bytes: `SdfMeshBakeIdentity` hashes each backend's bytecode, so DXIL
  and SPIR-V name two sets of the same meshes. Name a set by the kernels'
  source and compiler if the backends' bakes agree within the still
  tolerance; measure that on one world first.
- [medium] The fill cannot run on a CPU-only runner: WARP's identity matches,
  but the fill boots a window and bakes at a software pace. Needs a
  device-holding boot without a window and a bake fast enough for a CI job.
- [medium · unconfirmed] A D3D12 fill and a 2060 check lost the device with
  `DXGI_ERROR_INVALID_CALL` (first at `SdfMeshOcclusion.EnsureBuffers`'
  `CreatePlacedResource`) while another World held nearly all GPU memory; two
  `--debug-layers basic` boots reported nothing. Check: a D3D12 player build
  beside a World holding most of the GPU's memory, under `--debug-layers basic`.
- [medium] The launcher's install and update of a build carrying a whole set
  has not run under the stored policy.
- [medium] Under the ladder policy `world.wait ready` times out
  (`SdfWorldResidency.MeshesPending`), for the reason the plan gives for the
  tick-locked fill.
- [high] The rim slope by the glacier draws as large flat facets up close on
  every build. The north-west sector is one static union group whose final
  lattice is capped (`SdfMeshPathBake.UnionFinal`): its mesh reads a 3.68 m
  cell (`puck mesh audit --prototype valley-north-west`), so no demanded tier
  refines near the eye. The terrain tiles lift it
  ([the terrain pass](terrain-pass.md), step 2, on the streaming plan's step
  10). Still to read: whether the glacier's own ice edges are the same limit
  (`--prototype glacier`).
- [medium] At scale a hub of a dozen worlds cannot ship every set in one
  download: fetch a set by content pin when a door to its world opens (the
  shared product naming of [the cold bake](iteration.md)'s step 4), and bound
  a ladder's finest tier.

### A hosted world on a client

Owner: federation and presentation (Steam Machine partner on client/server
play) · high, M1 · Next: windowed verification of the client capture set
(step 7's remainder), cross-world window relays once portals route across
worlds, the lease (step 8) and machines shown as pictures (step 9) of
[the design](remote-content.md#the-design).

- [high, M1] **What a visitor to the official world cannot yet work.**
  Visitors have Control over the toybox decks, the shape displays' consoles
  and the game stations' tables (`galleryVisitorControls` in
  `worlds/gallery/building/root.puck`) and every rental handheld's screen; the
  portals' panels join once the library is wired (`panelControls`).
- [high] **Cross-machine `gallery-quick` prediction and authority clock
  lag.** A Steam Machine seat against a 4070 authority serving
  `worlds/gallery/gallery.puck` (`puck benchmark serve`, `--pair-bundle`):
  every correction lands in the carriers, every restore is inexact, and the
  authority's clock falls behind the seat's. Fix prediction and clock sync
  until the counters hold on the route with `--remote`.
- [high, M1] **A player's seat in the hosted world, seen on the deployment.**
  A closed rewind group admits a signed-in party as a guest
  ([decision](../decisions/worlds-and-federation.md#a-closed-rewind-group-admits-players-as-guests));
  `WorldReleaseCutoverLawTests.AClosedGroupAdmitsAPlayerAsAGuestAndARestoreEndsIt`
  shows it in one process. Check: the RTX 2060's player install joins the
  hosted authority (play.puck.byteterrace.com, port 7825) and its body
  arrives. That deploy resets the hosted store.
- [medium] What the guest design leaves unbuilt:
  - a client whose issuer replaces its root mid-run must restart
    (`IssuedKeySigningOracle`); the boot authority needs to take a new
    namespace in place. Check: a client survives a root replacement;
  - what a hosted world's rules write on a guest's identity copy ends with its
    body; progress outliving a visit needs a record the group owns and
    restores;
  - a restore taken after a guest walked on rests on each row ending what it
    holds by the traveller's origin, which no law runs. Check: hop the guest
    before the capture, and both restored rows hold no guest and no
    forwarding route;
  - a world in another process that retires a traveller's body tells upstream
    worlds only when one next asks (`WorldFederationRefusal.TravelerUnknown`,
    `WorldInstanceHost.RetireUnheldRoutes`). Check: a route to a traveller
    retired two hops away is gone without a client asking twice;
  - a presence or retire word for a route whose next hop is unbound is dropped
    (`WorldDeferredForwardedAuthority.SetPresence`). Check: it reaches the
    next hop when it binds;
  - an open world answers a retired traveller `RouteUnknown`, and only a
    closed group answers `SessionEnded`, which brings a seat home
    (`WorldInstanceHost.ReturnSeatHome`). Decide whether an open world ends
    the route the same way, and show the seat comes home;
  - a refusal queued after the seat came home and joined again is closed by
    reading only (`WorldInstanceHost.ReturnEndedSeats`). Check: a law holds a
    route's refusal until the seat follows a new traveller;
  - crash recovery redoes arrivals from the crossing log and no retirement
    between them, so two arrivals with a retirement between redo as two
    bodies. Check: read `WorldInstanceHost.RecoverCrossings` against such a
    tail, and log the retirement if the redo cannot infer it.
- [medium] A remote seat's push moved its body about nine ticks' worth per
  ten on a headless pair; a seat now sends at once when its devices moved
  (`WorldSeatInput.HoldsUnpublished`). Re-read the push lengths with a counter
  of the ticks between a stick movement and its applying tick, then correct
  the plan's step 2.
- [medium] A benchmark route's `pose` step is a teleport a visitor's Drive
  grant allows (`WorldCommand.SnapPose` passes the Drive check). Decide
  whether a visitor row can withhold it: the grant vocabulary cannot say
  "drive, but never pose".

### A multi-seat client

Owner: the `client` campaign builds; another family reviews the memo · high,
M2 · Next: [the design](multi-seat-client.md)'s step 2, the member's proof,
then one stream per world (step 3). The memo's cross-family review runs beside
the build, since its decision 2 is a trust boundary.

- [high] No route reads the frame bar with four views: the 4070's own bar,
  60 FPS at 2560 by 1440 with four panes on the quality table's nested rows
  (split screen is a mode of that device, the lead's decision).
  [The benchmark](#the-benchmark) needs a four-seat route against a remote
  authority.
- [high] One image per screen index cannot show different destinations to
  split-screen viewers ([worlds](../architecture/worlds.md#observation-and-display)):
  each viewport needs its own screen destination, with the memo's decision 3
  seat mask as input. This is the work's home until the panes packet takes it.
- [high] The authority's own process presents its full state to every local
  seat: the deal's per-reader disclosure (`WorldPlacementDeal`, through
  `WorldStateDisclosure.Disclose`) reaches the wire and a seat's console but no
  local view, so at the game station every Crazy Eights hand, the computers'
  and a remote player's alike, draws face up on the hosting machine
  (`worlds/standard/games/cards/crazy-eights-station.puck`'s hidden racks). Each
  local view needs the disclosure its seat reads, as a remote seat already gets;
  the same view-scoped reading would let a holographic prompt show only to the
  player it serves (the game station's SELECT A GAME plates, which the other
  seated players now see edge-on). The draw-audience tags
  (`SdfMeshAudience`) already separate what one residency shows each view.
- The fixed CPU cost per view is [the CPU frame](#the-cpu-frame)'s.

### The debug world at MMO scale

Owner: the lead, a lane per item, each place under the valley art direction ·
high · Next: the crowd of bot peers, whose counts set the
[replication](replication.md) bar. Each item is a place or tool built on the
engine's systems, loading them as real use does.

- [high] **Crowds of players.** Nothing connects many peers to one authority.
  Build a `puck` verb connecting N headless bot peers with scripted movement
  to an authority, the hosted one included, reusing the federation link and
  `AuthorityCompanion`; it reports bytes and bodies per recipient
  (`world.tick.interest-bytes` over `world.tick.interest-bodies`) and the
  authority's tick. Check: the hosted debug world holds its tick with the
  crowd connected, and the counts fill replication's table.
- [high] **A town**, [the city](city.md), owned by the RTX 2060 machine's
  session: it drives the serial kit-body advance, the frame's field queries
  and draw records, interest, and a crowd of distinct looks in residency.
- [high] **A moon on another authority.** Every federation run so far is a
  loopback pair on one machine. Host a moon's world elsewhere and reach it
  through a portal across the two authorities
  ([valley and moons](valley-and-moons.md),
  [portals in play](portals-in-play.md)). Check: a body walks through and back
  with custody and state intact, and the far world draws through the door
  before the crossing.
- [high] **Live authoring on the hosted world.** A granted author may
  live-edit a published world ([decision](../decisions/runtime-and-delivery.md)).
  `WorldSourceWatch` carries a saved edit to a local World and the silo has a
  reload door, but no path carries an author's edit to the hosted authority
  and on to every client. Check: a colour saved on the author's machine shows
  on the 2060's client of the hosted world, as rows, with no redeploy.

### Dense landscapes

Owner: the lead, with performance, rendering and world-authoring owners per
step · high · Next: the dense forest lab (under [Next](#next)), authored with
streamed scatter, then repeated CPU dependency work, readback and physical
memory attribution, GPU instance buckets, and qualification at the bars.

- [partial] Procedural scatter (`WorldPlacementScatter`, `terrainBandMask`,
  `terrainBandScatterDensity`, `field(...)` sampling, a cell-indexed contact
  source, job-pool streaming around every view, progressive thinning,
  `materialOffset`, `stateTable` overrides, hashed `jitter`) is built in
  [the highland lab](../../worlds/debug/labs/highland.puck), whose frame bar
  on the Steam Machine is not yet read.
- [medium] A `stateTable` override has no gameplay path: a rule cannot learn
  an instance's id, which only `world.view.pick` reports. A pick or contact
  that hands the id to a rule closes it.
- [medium] The bounded clearing relief adds real mesh and query work: scale it
  only with measured detail and visibility handling; pattern filtering uses a
  conservative footprint approximation.
- [medium] The forest's clearing captures showed sharply black crown
  undersides, which surface texture does not close (a lighting defect, apart
  from the intended soft coloured shadows).
- [medium] Repeated design-session reloads exceed the Deck tier's private
  memory budget; a fresh-run attribution is owed.
- [medium] `WorldSessionSceneEmitter.TrySurface` rebuilds its static field
  after avatar-only visual program changes, and the root's definition and
  neighbour revisions are broader than query geometry. Count emission
  requests, geometry changes and evaluator constructions apart, then retain
  against the exact emitted inputs.

### Engine job system

Owner: a strongest-judgement lane designs, a specialist builds · high · Next:
[the CPU frame](#the-cpu-frame) orders [the plan](engine-job-system.md)'s
structural steps: where the tick runs and the pool's design (J1) with the
frame fork, then the control plane's device and present waits (C0.6), then the
attach and live-request steps. The garbage cuts below and the replay burst's
tick budget run beside it as ordinary work. This packet holds the defects
beside the plan.

- [medium] On Vulkan under lockstep the control gap's tail during a lighting
  convergence is simulation and produce work, where D3D12 reads `simulate` at
  zero (`FixedStepPump.TryStep`, `FixedStepPump.Hold`; inferred from code).
  Name the work with `host.frames` on the tick lane and a `dotnet-trace` of a
  stepping iteration.
- [medium] Rated items' phases are not balanced (`PresentationPhases`): a long
  frame can land two items half a period apart on one frame, and nothing
  weighs a view's cost against a screen's. A phase on the shared presentation
  clock restores the spread but changes what `PresentationRate.Holds`
  promises: decide that first. Placement by cost belongs in J1's frame plan.
- [high] Concurrency is hand-rolled across the engine (`lock`, `Task.Run`,
  `new Thread`, `ThreadPool`, `Parallel.For`), densest in the bake and
  irradiance code; C0 and J1 move it. Beside them: make thread ownership of
  the state arena, the frame thread and each GPU queue a checked type, prefer
  publish-once hand-off to shared state under locks, and research a schedule
  explorer (Microsoft Coyote) beside the `--workers` harness. A background
  `Parallel.For` waits on pool helpers not yet started, so
  `SdfMeshIrradiance.Placement` and `BatchTraced` move to `PoolFork` once its
  helper count carries their degree.
- [medium · unconfirmed] A tick-cadence screen source asked for at the tick's
  own rate has a new image only on a step's frame, so it would upload beside
  every tick (`RenderGraphScheduler`'s `SourceDue`). Read it with the
  scheduler's phase law at 30 Hz, then decide whether it uploads on the frame
  after the step.
- [low] `WorldViewPaneMappingLawTests.APortalFaceNoConsumerSeesSchedulesNothingUnlessItsWorldArrives`
  fails its arriving case: a session whose world's meshes still arrive behind
  the camera is not scheduled. Owner: rendering.
- [medium · unconfirmed] `WorldDocument.AttachSink`'s attach primer reaches
  `WorldDisclosureImages.Current` without `WorldServer.AuthorityGate`, so a
  frame-thread attach could read the arena while another thread writes it.
  Route the attach through the authority operation as a peer's attach does,
  with a lock-order audit; it goes with C0.
- [medium] A synchronous door whose caller's deadline passes with the tick
  still open leaves it pending (`WaitDeadline.Synchronous`): freeze the row or
  abandon the tick, designed with C0's incomplete-tick rules, auditing the
  pump's caller-supplied deadlines. `WorldTestBatch.CompleteLeg` replays a
  whole leg as one pump operation and holds a frame for it.
- [high] Managed allocation churn: gen-1 collections dominate the slow frames
  (gen-1 pauses of 20 ms and more), and zero steady gen0 is not reached.
  Attribute allocation by thread (`dotnet-trace --profile gc-verbose` on a
  windowed World in motion, beside `host.frames`' `frameThreadAllocatedBytes`)
  and cut it at its sources, in measured order:
  - steady frame: a probe cache replacement of another size still allocates
    native arrays (`SdfMeshIrradiance.ProbeCache`);
    `CacheRetention.EnforceSetsCore` enumerates the store on every write;
    smaller, `BindingBarSeatComposer.PlacedSlots` and
    `WorldMachineHost.State`'s strings;
  - cold bake: stage outputs not backed by native `Products`
    (`SdfContour.SplitAtCreases`, `SdfMeshMaterialCut.Build`,
    `SdfDualContouring.ExtractRefined`), `SdfMeshWeld`'s
    `Dictionary<Vector3, int>` per group, `Merge`'s bookkeeping, and stage
    tables still leased via `RentedScope.Rent`. Read the `done` line's
    `allocated:` on the next cold bake;
  - young collections: fewer young objects referenced from old containers
    (`StateCell`, `WorldStateRow`, `UpsertStateRow`, the state journal).

  Continue with owned storage through `IAllocator` and `MimallocAllocator`.
- [low] Open from the allocation cuts: `SdfCompositionFrameSource` keeps the
  last emission's objects alive into gen2; `WorldRigidAssets` matches a
  template only on total material count, so one avatar joining invalidates
  every template, and its `TemplateScratch` is a second cache beside
  `WorldPlacementStamper`'s; `WorldSeatBindings` checks overlay gates in three
  places with two change detectors for one fact; `WorldSessionSceneEmitter`
  and `WorldAdjacencySceneEmitter` still allocate avatar material arrays.
- [high] Kit bodies' advance stays serial and is most of a creature crowd's
  tick, so the per-partition kit transaction, not the rigid step (T2), carries
  the parallel tick's main gain. A kit advance is one arena transaction on
  the one journal (`BeginKitStep`; foreign effects and selector commits in
  `WorldInputRuntime.Effects.cs`). A State and Server design with its own
  cross-family review, after T1 to T3 measure what stays serial. A town's
  inhabitants are kit bodies.
- [high] Rule admission is priced in time (`WorldRuleTimePricing`) from each
  device's figures in `worlds/standard/quality.puck`; the Steam Deck borrows
  the 2060's until measured (`puck bench rules --device steamdeck`). Left
  unpriced: the rule part's fixed per-tick host work
  (`WorldRuleHost.EvaluateWorldRules`); host effects that charge a door
  without counting it (`WorldIdentityFactEffect`,
  `WorldPlacementEffectCost.DocumentCost`); the host unit
  (`WorldRuleSpent.HostUnits`, priced at the check figure until
  `RuleCalibrationBench` gains a host leg); and the search lane
  (`SearchCapacity.MaxWorkUnitsPerStep`).
- [medium] The rule phase's remaining volatile and visit costs are
  [the plan](engine-job-system.md)'s.
- [medium] Rule programs evaluate as closure trees (`ProgramClosures`). Left:
  common-subexpression elimination of pure reads within a rule (needs a
  structural operand identity); one version snapshot per sweep
  (`RuleEvaluator.VersionsMatch`); order-free folds (`all`, `any`, `count`)
  in vector lanes; binding-invariant gates decided once per sweep. A tree
  deeper than `ProgramClosures.MaxDepth` answers `Domain`; lower it without
  recursion if an author ever needs one.
- [medium] Snapshot emission's entity rows are a small share of its cost:
  profile the serial tail and `DeliverSnapshot` before T3 or R1 assumes
  otherwise.
- [medium] A held body's motion no pack has posed yet is outside its bound,
  and a held body shows its held pose for the one frame the rate views lag a
  camera cut (`PresentationRate.Holds`, `MotionReach`).
- A remote `WorldSessionMirror`'s per-property pose reads
  (`WorldSessionSceneEmitter`) can compose a frame from two ticks: use the
  coherent copy (`WorldSessionMirror.CaptureBodyImage`). Owner: federation.
- [medium] Publication readers retry in a loop where one atomic step would do
  (`LatestSlotPublication.TryAcquireLatest`, `SingleSlotPublication`,
  `SdfMeshIrradianceScene.Acquire`): move the rings' acquire onto
  `PublishBuffer<T>`'s index mechanism, keeping slot counts and GPU lifetime
  checks. Needs a camera or probe-kernel run.

#### Memory ownership

Owner: the job system's designer, with the streaming plan's owner · medium ·
Next: [the CPU frame](#the-cpu-frame)'s item 3 and
[memory](#memory-on-the-deck-tier)'s owned storage, then the bake stages whose
arrays no owner claims. [The plan](engine-job-system.md) designs memory
ownership with scheduling; the account is described in the
[dotnet-performance reference](../../.claude/skills/dotnet-performance/SKILL.md).

- [medium] Managed working memory per admitted bake group is not all in its
  peak, so the account cannot pace the collections it causes: the planar
  merge's, collapse's and chunks' per-place tables are charged but managed,
  and stage outputs are arrays no owner claims.
- The job system's image check is a tolerant still comparison: build a verb,
  or a capture option, comparing two stills against a noise floor measured
  from repeat captures and reporting the regions beyond it, reusing the
  tick-exact motion comparison's tolerance
  ([procedure](../../.claude/skills/puck-world/references/running.md#tick-exact-debug-capture)).

#### Other frame-time findings

Owner: rendering and presentation specialists, the lead taking the readings ·
high · Next: the readings on the integration head
([verification debts](#verification-debts), item 2), which re-read every
figure here. An item tuning what [the CPU frame](#the-cpu-frame) replaces
waits behind that replacement. The bar is read with `bench frames`,
`host.frames`, `world.residency`'s `gpu-work` line, `world.counters
sdf.mesh-gi` and sampled thread time.

What a delivered document still costs, in proportion to the document:

- [high] A response change rebuilds whole products on background threads,
  and their garbage stops the frame thread at every gen1 collection; the
  largest is `WorldQueryField.PartOf`. Build it from the one it replaces by
  changed rows, or keep its storage owned and reused. Check: allocation by
  site over the lift chapter (`puck host allocations --focus`), and no frame
  with more than one collection.
- [high] Each delivery replacing a placements section builds a new
  `WorldPlacementStamp` context; its row index and caches rebuild per
  section, and `WorldFaceCatalog.DeriveFrame` (from
  `WorldNestedScreens.Reconcile`) asks for a fresh one. Derive a section's
  context from the one it replaced by changed rows. Check:
  `world.boot.surface.descriptors` per delivery near zero.
- [high] The frame thread allocated 150 to 600 KB a frame in steady chapters
  at the last reading; re-read on the head. Sites then:
  `SdfMeshIrradiance.TryReplaceVolume`,
  `ShaderPipelineRenderNode.InstallPending` on a secondary view's resize
  (`SdfWorldPassRecorder`, `DirectXGpuBindings.PlaceGroupSet`; about half),
  `SdfMeshOcclusion`'s sighting arrays, `WorldDocumentWalker.Cursor.RewriteItems`
  and `FixedQ4816.FromDegreesExact`'s `BigInteger` work. Each is a per-change
  rebuild of something derivable; the graph's fix is an install that keeps
  what the resize did not change.
- [medium] A refused mesh-region growth holds its limit
  (`SdfMeshRegionStore.HoldsGrowth`) because the `MemoryAccount`
  reservation and the device admission (`GpuDeviceMemoryWork.TryAdmit`)
  disagree. Make the reservation that admits growth the one the device
  honours, and drop the plan-count fallback.

What an arrival and a hand-over cost:

- [high] The arrival rows owe windowed verification:
  [the R1b](arrival-proportional.md#windowed-r1b-verification-request) and
  [R1c](arrival-proportional.md#open-steps) requests
  (tour and meadow cross-check on both backends, a presented burst across a
  hand-over, delayed picks, the gallery portal's straddle, two Worlds'
  lockstep stills), beside R1a's and R1h's. Clustered trace scenes (S2) are
  next; R2 stays with [visibility](visibility.md)'s V1b.
- [medium] Portal straddle bounds omit authored mesh triangles outside the
  field bounds: `WorldCreationInstances.ReachOf`, `PartSpheres` and
  `WorldRigidAssets.Metadata` ignore `WorldPrototype.Mesh`. Include mesh
  bounds there.
- [medium] Arrival at a new place can pay several seconds of settling, which
  `world.wait bakes` and `world.wait residency` do not wait for: attribute it
  with a `dotnet-trace` of the frame thread on arrival.
- [medium] Measure a cold arrival with the bake's instruction-weighted pricing:
  the longest bake job, its estimate, `estimate-error` and the view's time
  owed to its floor, on the cold `gallery-quick` route.
- [medium] Vulkan's p99 frame interval sits above the bar under load in
  windows whose busiest frame worked under 16.7 ms, waiting in the pacer
  (`PresentPacingPolicy`); why load costs Vulkan's pacer more is not found.

The frame thread's CPU work, largest first:

- [high] An arrival stalls the frame thread while its meshes land: teleporting
  a quarter of the way round the moon (RTX 2060, D3D12, no verdict) misses 2
  to 7 refreshes in 1,200 frames, p99 21 to 25 ms. Making device memory blocks off the
  frame thread took it there from 15 to 20 misses and a p99 of 33 to 42 ms
  ([the mapped backing](../rendering/sdf/handbook/frame-rendering.md#the-mesh-regions-mapped-backing));
  the trace structures' compaction before builds halved the device peak
  (4.29 to 2.19 GB). Two causes remain, named by the `[sdf.pack]` long lines
  (a frame-thread routine of 10 ms or more names its steps there,
  `LongSteps`):
  - the mesh staging repacks thousands of draw records in one frame, about
    2 µs a record, for 6 to 25 ms a frame while the landing lasts
    (`StageChangedDraws`). A draw row is one chunk of a mesh, so a tile that
    swaps tier hands over every chunk row it holds: one teleport made five
    hand-over frames of about 4,000 rows, two free-share topology rebuilds of
    about 5,000 (`SdfMeshDresser`, free rows past a third of the extent once
    a tile thinned) and poses of about 1,700 rows a frame
    (`sdf.instances.rows.packed.*`, `frames.*`). It is most of what is left:
    pack frames of 13 to 35 ms after the memory fix;
  - opening a residency's upload waits 10 to 36 ms for the upload two frames
    back (`SdfWorldTables.OpenUpload`), and a frame's present waits up to
    84 ms, because the GPU falls behind: the frame's own passes take 12 to
    13 ms on the RTX 2060 (at 56 to 66 % of its clock), so an arrival's
    bakes, relights and trace structures past that push it over the frame.
    The background allowance wants to hold to what the frame leaves. Some
    warm boots also wait 100 to 190 ms once. In one, that wait was a probe
    trace job measured at 118 ms of GPU time against a 1.4 ms estimate
    (`[sdf.gpu-work] slow sdf.world ... Probe trace origins=8192`), the
    first trace after the trace scene's first build (897 bottoms, 13.7 M
    triangles). Not yet told apart: the trace's own cost against a fresh
    structure, the structure build's tail landing inside the trace's
    timestamps, or the device paging new heaps in at first use.

  A world crossing lands the same way, so this is the crossing's hitch too.
  The repack wants a record a mesh rather than a chunk (the chunks a table
  the record names, as virtual geometry's clusters are), or a per-record
  cost a tenth of today's.
- [high] During a cold bake the frame thread waits on the bake's gate
  (`ObserveResidency` about 1.7 ms a frame, `TryTake` 0.65 ms). Attribute the
  gate's holds by site (`gate=[...]` in the done line), shorten the workers'
  longest sections or make the frame's entries publish rather than wait;
  `SdfMeshLibrary`'s `Retain` frees native payloads under the gate `Restart`
  takes.
- [medium] Composing an audience's disclosed definition serializes about
  12 MB in the debug world: digest a skeleton
  (`WorldDisclosureImages.DigestOf`) once per declaration and disclosure
  revision rather than once per composition.
- [high] CPU field queries (`WorldCreationInstances.ApplyEffectors`,
  `WorldCameraClearance.March`, one door `WorldFieldAnswer`). Remaining: count
  `world.field-queries`, `sdf.point` and `sdf.regions` under `world.lockstep`
  at the meadow and forest road; confirm the clearance family reuses at rest;
  find whether the chase target's 0.1 mm a frame drift is the boom follower
  (`WorldSeatViewState.Follow`) or an unsettled body; re-check no probe runs
  while its effector's gate is shut.
- [medium] Two thirds of a surface probe is the hit's six-tap gradient
  (`SdfFieldEvaluator.TryFieldGradient`). A four-tap tetrahedral difference
  cuts every consumer by a third but moves contact normals and reads zero at a
  three-plane corner: a measured change. For presentation, one vector walk.
- [medium] Posing ignores occlusion (`WorldCreationInstances.Shown`), so
  exhibits behind a wall pose every frame: an occlusion-aware rate floor.
- [low] A routed or session view is rated by the frame-height region it
  covers, not its share of the display, and a standalone session screen not at
  all; with four panes (M2) the share is what a rate should follow.
- [low] `sdf.creations.registrations.rate-held` counts per rendered frame:
  count it once per tick.
- [high] The meadow (`debug.go meadow`) is past both bars. Left of
  [visibility](visibility.md)'s V2a: the 30 Hz tier holds nothing under
  lockstep; a registration is a whole tile at its nearest point's tier
  (`windMeadowTile` is the author's lever); the speed bound is the fastest
  pair of packs seen. It is R1's forcing workload too: measure produce's
  draw-recording share before and after.
- [medium] `PackagesBeginFrame` carries milliseconds of host work
  (`SdfWorldResidency.Capture`, the pack, `StageChangedDraws`): attribute at
  the slow stops, then make each part proportional to change.
- [medium] A change of the program (a body's form switch, an attachment swap)
  emits the changed segment alone and has the bake place only the groups it
  reaches ([the
  decision](../decisions/rendering.md#a-program-is-composed-from-segments-that-keep-their-seats)).
  What a change still costs whatever it touched, each read over the switch
  with `puck bench frames worlds/debug/labs/moth.puck --plan
  worlds/debug/labs/moth.sweep.json --window` or the attachment lab's plan:
  - The build worker still walks the whole program for one segment's change,
    though the upload writes only that segment's words
    (`SdfProgram.TryAddRunsFrom`): the link copies every segment
    (`SdfProgramSegments.Composition.Link`), admission keys every row
    (`SdfFieldGraph.Admit`), the constructor validates and analyses every
    instruction (`ValidatePackedContract`, `AnalyzeLipschitz`,
    `ClassifyInstances`, `FindRootFrames`), the pack analyses and writes every
    record (`SdfProgram.PackField`: `AnalyzeBounds`, `CompileRigidPlan`,
    `CompilePartPrograms`; `SdfAppearance.Pack`), and the delta compares every
    kept seat word for word. Each analysis kept with its segment, packed once
    into the segment's own words, makes the worker's cost follow the change;
    the analyses that read across segments (the root's step scales,
    `ComposesByHardUnion`) are then the program's few words.
  - A room that a top outgrows lays the stream again, as do seats that start
    over (`SdfProgramSegments.Reseat`), and the next upload writes the program
    whole on the frame thread (`SdfProgramDelta.Between` owes such a stream
    whole, since the tables keep the words a departed segment left at a
    vacated seat; `SdfWorldTables.UploadProgram`'s write step,
    `GpuRegion.WriteRuns`). Rooms grow by a quarter again past the top, so this
    is rare after boot in a large world, but a boot that admits its bodies
    after its first program lays it twice, and in the Moth lab the first
    arrival of a second form outgrows the rooms. Laying the grown stream into
    the region off the frame thread (the provisioning thread already makes the
    larger region, `SdfWorldTables.TryReserveProgram`) removes it.
  - The presentation trace's program hash (`WorldPresentationProbe`'s
    `ProgramHash`) hashes the packed words, which follow the seats a program
    holds: two runs that seat the same content differently report different
    hashes. It wants the content's identity, not the stream's.
  - The seated stream is in a review-only hazard class
    ([hazards](../development/hazards.md#silent-invariants)) and has had one
    findings-only review, by a Claude reviewer, whose findings are fixed. A
    review by another model family is owed: a Codex pass was ended by its
    content filter before it reported.
  - A segment's directory rows must ascend with its instance ordinals, so a
    segment whose rows outgrow the gap between its neighbours is emitted again
    at the top, and the directory lane fragments faster than the others; it is
    bounded by the reseat rule (`SdfProgramSegments.MustReseat`), which costs a
    whole emission.
  - The scene's screens and static placements are one segment
    (`WorldSceneEmitter.EmitSegments`' `SceneSegment`): a placement's
    response, a seat's route or the continuum's presentation emits every
    static placement. A segment per group of placements makes it
    proportional.
  - An emitter that names no segment is one segment, emitted whenever its
    revision moves (`ISdfSceneEmitter.EmitSegments`' default). The seam
    border (`WorldAdjacencySceneEmitter`) is the one a large world reaches.
  - A new form's segment is emitted on the frame thread
    (`SdfCompositionFrameSource.PrepareCapture`); a power-suit form is about
    a quarter of a million words. Emitting it on the build's worker needs a
    registration's emission to read nothing the frame thread writes.
  - A placement edit (`world.row.set`), a response and a preview's template
    still reconcile every placement, body and registration
    (`WorldSceneEmitter.PrepareRegistrations`' document components). The
    client is told which rows moved (`WorldReloadDelta`,
    `WorldPresentationRows`); the static roster
    (`WorldRigidAssets.ReconcileStatic`) and the pool's rows
    (`WorldCreationInstances.ReconcileRows`) want a path that takes those rows
    alone, as bodies already have (`WorldCreationInstances.ReconcileBodies`).
  - A rigid body with volumes coming, going or moving its copy has the next
    rigid pack read every rigid body (`WorldRigidAssets.NoteVolumes`), since
    the root volumes are gathered by copy place.
  - An adoption still walks every group for the bake's accounts and the
    dresser's visit (`SdfMeshPathBake.BeginAccounts`, `SdfMeshPathBake.TouchAll`),
    and a kept group's GPU batch in flight is dispatched again
    (`SdfMeshPathBake.CanResume`).
  - A dynamic group whose material ids moved apart keeps its mesh by a copy
    made on the frame thread (`SdfMeshPathBake.Renumbers` with
    `SdfMeshLibrary.TryTake` in `Place`). Seats make it rare; it takes the
    worker path a renumbering take from the library does (`TakeOnWorker`).
  - Seats fragment under first-fit: the Moth lab reads two free runs after
    six switches between three suits. `SdfProgramSegments` bounds the holes
    by settling the topmost segment; no long run has confirmed the bound
    with many forms of different sizes.
  - The pick map names only palette-slot materials
    (`WorldPickMapBuilder.Materials`), so `world.view.pick` on a derived
    material answers `materialName=none`.
  - One frame beside a switch waits 65 to 78 ms in `present`
    (`host.frames`' worst iterations) on Direct3D 12 and on Vulkan alike,
    with no device memory block made, no pipeline created and no `long` line
    from the pack. The cause is unknown: read it with a GPU capture of the
    frames around `body.register suit 3` in the Moth lab
    (`--capture-tool pix`), starting from what the frame submits when a
    program upload and a mesh landing share it.
  - A copy root's chunk of dynamic slots is never given back once taken
    (`SdfSlotSeats`, the composition's `SeatRoots`), and a seat a segment
    gave back can be taken again before the program that stops naming it is
    adopted, so a frame can pose new rows under the old program's
    instances. Seats want to be retired with the program that last read
    them, as the region's words are.
- [low] `SdfWorldResidency.EnsureTables` builds on the frame thread
  (unmeasured); `WorldViewGraphHost.CompleteFootprints` and screen binding
  (`WorldScreenDecals.Resolve`, `WorldScreenBinder.TryRippleOf`) run every
  frame per screen; per-frame walks over every copy in `SdfMeshPathBake`,
  `SdfMeshDresser`, `Dress`'s `MeshAssetSlots` scan and `ComposeSlotClips`
  (unmeasured).

The authority's per-tick costs that do not yet follow what changed:

- [high] `WorldEventFeed.Collect` searches from every event body each tick.
  Skipping stationary bodies needs a moved-this-tick set the population's
  checkpoint carries, since a cache no checkpoint holds would make a restored
  run admit other pairs.
- [high] Body support queries over relieved ground (`FixedStepUp.TrySnap`,
  `BodySupportMemo.Query` into `FixedFieldColliderContact.Solve`, whose
  `SdfBoundsCache` keys exact boxes) remain the main per-moving-body cost.
- [medium] The portal crossing scan visits every slot for every portal face
  with a dictionary write per pair (`WorldInstanceHost.Adjacency.cs`): a
  body-major loop with a bounds test first; T3 partitions it.

The frame's GPU side:

- [medium] `views` leads the root view at every stop: the plain kernel spills
  to local memory on Vulkan and the gather's weights on D3D12;
  `world.indirect off` removes a third of views on Vulkan; the views filter's
  11-wide window puts two rows on the same banks (read the bank conflicts,
  then try a stride that clears them).
- [high] A shadow entry's whole redraw draws every caster in its light box
  (far entry about 30M triangles on the seams route, distant map about 30M).
  Leads: draw entry and exit layers in one raster pass; a level chain for
  small meshes (`SdfMeshCollapse.Levels` stops early); member draws without a
  host box draw level zero and owe every entry its whole layer when they move
  (`SdfWorldShadows.MovedEverywhere`)
  ([gpu cost](../../.claude/skills/rendering/SKILL.md#performance-and-cost)).
- [medium] A shadow rectangle redraws every caster in its column, static ones
  included (about 1.5M triangles a frame on the far entry): weigh narrower
  columns first, then a static layer copied back.
- [medium] Under a turning light every entry ends its hold at nearly the same
  upload: stagger the anchors' tolerances if the queue shows in `ended-turn`
  against `held`.
- [low] A shadow entry's glass extinction selection marks opaque draws too
  (`sdf-mesh-occlusion.comp.hlsl`, `marking && emit`): mark only glass.
- [low] A frustum meeting a glass box a wall hides still runs the glass trio
  (`SdfWorldPasses.GlassSeen`).
- [medium] The resolve runs at output size whatever the render scale. Left:
  its 16-tap history filter against 9 bilinear taps (a look check decides),
  phase writes for pixels whose history moved, and large local arrays in
  `sdf-composite`, bloom, `Graph/place`, `sdf-mesh-bake` and the sky passes.
  Take a GPU capture of the resolve on the 2060's hosted leg before the next
  change.
- [medium] The 2060 ran past its local video-memory budget on D3D12, paging
  per-frame storage to system memory. Per-frame storage now has high residency
  priority (`IGpuDeviceContext.PrioritizeMemory`), owing its first 2060
  reading (`host.memory`'s over-limit and refusal counts beside pass times);
  the fixed class is still to come under the device's spend limit.
- [medium] On D3D12 only, a session's mesh pass records every frame (its
  signature moves there and stands on Vulkan): find the differing input.
- [low] The receiver pyramid is built twice a recording (`SdfMeshOcclusion`);
  portal sight has no counter (`SdfPortalSight`); the views filter decodes each
  tap's normal again; every pixel pass pays a value-returning atomic a wave.
- [medium] A small view is vertex-bound by draw count: chunk seams stay fixed
  through every level (`SdfMeshChunks`) and small creations' floor is already
  their coarsest mesh. A level that may move a chunk seam where both
  neighbours take it, or a cull by projected size, is next.
- [medium] Confirm whether the bench's default `world.indirect medium` is the
  bar's highest quality.

Stalls and hitches to attribute:

- [medium] A sustained overload at a scoped replay's cycle boundary: trace it
  across the next scope exhibit's restore.
- [medium] A window's first visit produces in pieces and frames block in
  `Present`: measure GPU time per view and render each painting at the
  resolution its projected glass demands.
- [medium] A window's glass resize allocates managed memory, so a long
  approach pauses for gen2: make the resize allocation-free or step the extent
  with hysteresis.
- [low] A resting body pays two ground snaps a tick
  (`WorldBody.IntegratePlanarAndVerticalVelocity`, `ResolveProgramContacts`):
  find whether the support normal's tilt leaves a residue.
- [low] Every rigid advance zero-fills the step's capture snapshot
  (`WorldBody.CaptureMotion` into `CaptureIntegrationResidue`).
- [low] A reading taken while the compositor is not composing looks like a
  slow frame and nothing flags it: a present-side signal would.
- [low] The hall lift ride's `host.frames` is unread: pose the Moth inside
  the car first.
- [low] Confirm the bar and VRR pacing hold under Windows' Dynamic Refresh
  Rate in front of and behind another window, and that `world.target display`
  reaches the top rate.
- [low] Dynamic resolution adapts only when `displayHertz > 0`
  (`WorldDynamicResolution`): give it a target period from the view's own
  cadence.

### Bake proportional to change

Owner: specialist (rendering) · high · Next: a quiet cold bake per backend on
the integration head ([verification debts](#verification-debts)), then
[the cold bake's steps](iteration.md), whose step 3 opens with sampling in one
round trip a stage, ahead of further cuts to the CPU stages. The kernel is a
few percent of a cold bake's wall time; the rest is the CPU stages, the store
and the scheduling between dispatches.
[The bake procedure](../rendering/sdf/handbook/sampled-fields.md#the-mesh-bake-samples-what-it-hashed)
says how one is reproduced and profiled.

- [medium] The mesh store's codec is a generation behind (`SdfMeshStoreCodec`):
  16-bit octahedral normals, raw byte-plane index deltas (about 6 bytes a
  triangle per level), zlib at its fastest level. In order of cost: fewer
  normal bits or field-derived normals; topology-aware index coding written
  independently; zstd, inbox in .NET 11's `System.IO.Compression`. Check:
  stored bytes per triangle and decode time on stored meshes, within the
  codec's error budget (identical where the change is lossless).
- [high] `Refine`'s `Thickens` and slot numbering (`SdfSampledLattice`);
  crossed-cell masks already flow from `CrossingEdges` to `ExtractRefined`,
  so add no second topology scan.
- [high] Admission: a third to a half of the bake's takes found no lattice to
  dispatch while hundreds of groups waited on the backlog or the memory
  account (argued from `SdfMeshBakeBacklog`, not run). Read the done line's
  `idle` and `per-take` on a quiet cold bake; what is left is the account's.
- [high] A cold bake's private memory climbs far past the Deck tier's 10 GB in
  its first minute, with hundreds of collections: an authoring cost, a frame
  cost while baking, and a player's cost where a channel ships no cache. What
  is left to cut is [the churn list](#engine-job-system)'s cold-bake entry.
- [high] Every view renders every frame while a bake's draws are pending
  (`SdfWorldResidency.IsUnchanged` answers false on
  `SdfMeshPathBake.DrawsPending`). Let a still view stand while the bake runs,
  uploading without rendering (`SdfWorldTables.BindsBackgroundWork`), and
  measure the frame while baking.
- [medium] A non-rigid creation (timeline, drivers, effectors, field-changing
  lanes, cameras, faces) opens a group per placement
  (`WorldPlacementStamper`'s `EmitPlacement`) where rigid copies share one
  bake. Count groups per unique geometry in a cold `[sdf.mesh-bake] start`
  first.
- [medium] Static bake grouping depends on spelling, against
  ergonomic-is-optimal; design with the item above so grouping and detail
  derive from meaning: a static group's detail follows the whole group's size,
  so authors split objects into prototypes; every text run bakes as its own
  group; one non-union blend makes the whole creation one scope; folds are
  cheaper than copies but cannot swing, slide, carry panels or always collide.
- [medium · unconfirmed] `SdfWorldTables.ReconcileGlyphAtlas` swaps the
  atlas texture apart from the program naming its identity
  (`SdfProgram.GlyphAtlas`), so a bake between could store old pixels under the
  new key. Confirm the order inside `SdfWorldResidency.Prepare`, else bind both
  in one step. `WorldTextCatalog.Reconcile` copies the whole packed image into
  `SdfGlyphAtlas`.
- [medium, iteration · unconfirmed] A kernel reload may move the bake
  identity: check with `puck mesh identity --against` across a reload.
- [low] Two unreproduced leads: a material-order change discards an identical
  bake in flight (`SdfMeshPathBake`'s `Keeps`, `Place`); the landing stage may
  judge its error in clamped units.
- [medium] The bake closure reaches code that decides no content, so editing
  it moves the store identity: `CameraSnapshot`, `CodeDerivedTable`, a
  group's `Outcome` literals, constructor-only counters, and
  `SdfFrameSettings`' layout (a presentation-only row rebaked every mesh).
  Make them stop types or values `SdfMeshBakeReport` words (its `Accounts`
  takes `m_restarts`, `m_loads*`, `m_planMilliseconds`), with a scratch-edit
  check that each no longer moves the identity; fold only the settings the
  bake reads.
- [low] The audit counts a chunked mesh's seam edges as open: weld coincident
  seam vertices or skip edges two chunks share.
- [low] Several cold residencies under a too-small budget each admit one group
  past it (`SdfMeshPathBake`'s `TryTake`); the process-wide rule is J1's.
- [low · unconfirmed] `SdfWorldTables.SameProgramGeometry` ignores the
  shading words, so a glass/opaque flip reads as the same geometry: confirm
  with a live glass flip.

### Bake detail

Owner: specialist (rendering, sdf-authoring) · high, it blocks authoring ·
Next: fill the engine gaps first:

1. **The contour rule for cells the lattice cannot resolve (gap 7):** a
   feature thinner than a bake cell is lost or faceted. [The rendering
   plan](rendering.md#the-contour-rule-for-cells-the-lattice-cannot-resolve)
   holds the two steps left and the whole-world stored-mesh audit that checks
   it.
2. **Non-uniform scale bounds (gap 11,**
   [rendering](rendering.md#a-true-distance-under-a-non-uniform-scale)). Then
   the three kinds of triangle the lattice's facing does not judge (below).

- [medium] **An author's triangle target for a prototype's baked mesh.** No
  prototype or creation field sets how dense a bake is.
  - What exists today:
    - `world.detail` changes what draws, not the bake;
    - a prototype's `mesh` adds opaque triangles beside its field;
    - `SdfMeshCollapse.Levels` already collapses edges into coarser levels,
      but picks them from fixed thresholds (`CellShares`, `NormalDegrees`),
      never from an author's count.
  - The feature is the connection, not a new simplifier. Its neutral default
    is today's bake. Its authored surface is an optional triangle target on
    the prototype, so an author can dial a background prop down, look at it
    up close, and judge it.
  - Step one, the knob:
    - feed the target to the existing collapse;
    - publish the result as the prototype's base mesh, not only a distant
      level;
    - show the target beside the actual count in `puck mesh preview`;
    - put the target in the bake's identity, so changing it rebakes that
      prototype alone;
    - leave the field and collision alone;
    - prove it on opaque props first, and test thin and glass meshes on their
      own rather than assuming the same rules hold.
  - The base mesh is also what light and shadow read: probe lighting traces a
    hierarchy built over the baked triangles (`SdfMeshIrradianceScene`), and
    the shadow pass (`sdf-mesh-occlusion`) works on meshes. Draw, lighting and
    shadow therefore share the reduced mesh, so what an author sees is what is
    lit. Keeping a dense mesh for lighting would double the memory and let a
    drawn silhouette disagree with its own shadow.
  - What it buys is measured, not assumed: fewer triangles cut residency
    memory, streaming, rasterization and tracing. The gallery's frame cost on
    the RTX 4070 is mostly per-pixel, so frame time is judged scene by scene.
    The clearest payoff is memory and dense scenes.
  - Step two, cheaper bakes: the target chooses a coarser starting contour,
    refined where needed. Step one shrinks the output but still pays for the
    dense contour first, and only step two serves the edit loop's bake time.
- [medium] **Cell folds raised the moth lab's cold bake** from 71.1 s to
  85.7 s for 12% more triangles. Both figures are single quiet D3D12 runs at
  1920×1080 on the RTX 2060, from private cold caches: indicative, not a
  measured verdict. Most of the added work is geometry the earlier bake
  dropped: the moth lane's marks and the studio grid.
  - Next: the studio grid first. It went from 40k to 631k level-0 triangles.
    Then a paired `puck measure` reading on the lead machine.
- [medium] **A cold Direct3D 12 bake of the debug world cannot be admitted on
  a 16 GB machine** (the memory bar). Admission's learned expectation for
  `WindowedWorld.directx.cold@debug` is 13.2 GB of commit on the RTX 2060
  (the high percentile of observed starts), against 12.1 GB available. Commit
  counts the driver's device-memory mirrors, so it is no resident peak: the
  private-resident need is 7.0 GB. A player's build degrades rather than
  fails, so the bake has to fit that machine.
  - Next: find what holds commit beyond the resident need (the mirrors, the
    bake's own buffers), and bound the cold bake's commit by what it bakes at
    once.
- [low] **The queens after cell folds:** 8 folds and 172 flips become 33 and
  39, from the lane's polar-fold crown (campaign step 1). A queen look is
  owed: the pieces spawn only once the station shows chess. So is the
  gallery's fix-side audit.

- [medium] A group's tier follows only its screen demand, never what its
  geometry needs: the moth lab's stairs boards (`moth-terrain-boards-stairs`,
  boxes and posts across a 17 m box) bake at about a centimetre a cell, a
  120x120x38 lattice whose crossings take 2 to 4.8 s a stage, so a warm boot's
  detail tiers take minutes to land behind it, though dual contouring draws a
  box's flat faces and sharp edges exactly at any cell that holds its thinnest
  wall. Bound a group's finest useful tier by its finest feature (a box's
  thinnest dimension, a declared detail, a glyph's stroke) and partition a
  sparse union's box, then time the moth lab's warm boot to settled detail.
- [medium] A flat box's wall that falls just inside a sample plane is
  contoured as a slanted wedge. The gallery's tall stained-glass bay
  (`gallery-bay-stained`'s glass group) puts its outer panes' left wall
  0.03 of a fine cell inside sample column 37 of its final lattice, and
  `puck mesh audit --world worlds/gallery/gallery.puck --group
  shape=f1c77b214122dec2f93dbcbe07c46a7e --cpu` counts 1054 folds and 1427
  flipped triangles in one-row strips along that wall, faces turned about
  150 degrees from the field's gradient with vertices up to 4 mm off it. The
  light lab's pane of the same design, whose wall falls 0.2 of a cell from a
  plane, bakes none. The lead came hides most of each strip, but every flat
  box is exposed: find why the cells beside the wall column place their
  vertices across the slab, and fix the contour so where a wall falls against
  the lattice cannot fold it.
- [medium] **Sixteenth-step scale keys may multiply meshes.** A dynamic
  group's geometry key carries its slot scale in sixteenths of a rung
  (`SdfMeshTier.ScaleSteps`), so bodies of one creation share a mesh only
  within a step of about 4.4 % in size, where whole rungs shared within a
  factor of two: a population with authored size variation can bake up to
  sixteen times the geometries, and a slot whose scale animates re-keys at
  every step it crosses. Count the distinct geometry keys and bakes on a
  world with scaled, non-rigid bodies against whole rungs; if they multiply,
  key those groups at whole rungs and keep sixteenths for rigid templates,
  which hold one key per template at their copies' largest scale (the bake
  would then need to know a template's slot, which it does not today).
- [medium] `SdfMeshLattice.Dims` reports two samples along a million-metre axis
  at 0.1 mm (the count saturates and the endpoint wraps). Check dimensions and
  their product before indexing, and coarsen or partition a box past the
  sample budget.
- [medium] `SdfMeshGeometryBuilder.RelativePose` gives slots at +3,000,000 m
  and +4,000,000 m one key and bakes both at −2,097,152 m (a rounded
  component shares an out-of-range sentinel). Carry large offsets through the
  pose, key and uploaded rows, with absence represented independently.
- [high] Compare the CPU and D3D12 mesh audits of the Moth's groups to confirm
  the [CPU gradient walk](../rendering/sdf/reference/gradients-and-normals.md#the-cpus-gradients).
  `shape-groove-union` differs by field alone (32 folds and 20 flipped on CPU
  against 47 and 14 on the device): compare the two interpreters' groove-union
  arithmetic next.
- [medium] `puck mesh audit` over a cold store audits only groups stored at the
  planned tier (238 of 6544): read each group's stored tier from the store.
- [medium] A small relieved union keeps contour defects in static and moving
  forms (6 folds, 2 flipped, 16 slivers in 19,424 triangles): two Spheres at
  `[-0.22, 0, 0]` and `[0.22, 0, 0]`, scales `[0.42, 0.32, 0.38]` and
  `[0.4, 0.36, 0.32]`, SmoothUnion radius 0.12, noise frequency 2, amplitude
  0.12, octaves 3, seed 11. Inspect the contour's narrow triangles first.
- [high] The walkthrough tour is red on its mesh audits
  (`puck mesh audit --cpu --prototype <id>`, `SweepMeshAudit`): flipped
  triangles along blend exhibits' rims. Read the exhibits again first. Three
  kinds remain, each a step
  ([the contour's facing](../rendering/sdf/handbook/sampled-fields.md#the-mesh-bake-samples-what-it-hashed)):
  - a vertex its crossings' planes put millimetres off the surface where the
    field check refuses to move it (`SdfMeshPathBake.ProjectCrease`), as at
    `shape-groove-union`'s groove ends. A crossing whose gradient blends two
    faces should give no plane, and an unmovable vertex should return to its
    crossings' mean. Check: the exhibit's `off surface` and `turned` counts;
  - slivers between rows of vertices hundredths of a cell apart along a
    crease, and webs where two creases meet: a row that near a crease should
    take the crease's own vertices. Check: `flipped` on
    `shape-blend-subtraction` and `shape-smooth-subtraction`;
  - a face narrower than the cell between two creases (below).

  The thresholds (`folds > 0` amber, `flipped > 0` red) stay.
- [high] A blade tapering to a rim thinner than the 2 mm floor (two creases in
  one cell) contours as strings of flipped sub-square-millimetre triangles
  (`nozzleGlow-*` on the Moth; the Humble Brick's face is the worst sampled).
  The contour needs a rule for a face it cannot resolve: close it to one
  crease, as `SdfSampledLattice.CloseSheets` closes a sheet, or refine it. The
  CPU twin cannot judge this at slope 0.2 (its value and gradient steps are
  too coarse), so read an example in a device store audit first.
- [high] `shape-blend-xor`'s flipped triangles lie along the pinch curves
  where the XOR's solids touch (94 flipped, 85 folds), mostly at a ring cell's
  merged vertex. The next rule is the contour's at a pinch: a crease vertex
  for a piece whose crease crosses its block though its planes miss
  `MergedResidual`, and a merged piece kept to one wedge. Splitting pieces and
  declaring the seam as detail both made it worse.
- [high] Moving blends (skinning, `SdfMeshSkin`, `SdfMeshInfluence`,
  `CreationMotion.MovingBlends`) owe the lead's presented striped-neck check
  and the quiet-window cost of a skinned close-up and a crowd on both
  backends. The moving cutter's remainder is [water](water.md)'s gap 8.
- [medium] The curvature gate refines sharp creases as turns (toes and soles
  about twice over): a measured cell whose fine samples are two affine faces
  should take its split as its contour stride.
- [medium] Glyphs have no CPU reference: `SdfFieldEvaluator` has no `Glyph`
  interpreter, so `puck mesh audit --cpu` and `puck mesh preview` bake text
  empty. Add it as `sdfGlyph` reads it, then audit a plaque.
- [medium · unconfirmed whether new] The Humble Brick's face at close range
  shows thin red lines across the bezel and a ragged d-pad outline on both
  backends: look again, then audit the device's groups.
- [medium] Blend groups on the static union's lattice more than doubled the
  Moth's pooled bake: measure her frame cost on the bar devices; if it misses,
  coarsen at the cause (the union's base spacing or the level budget).
- [medium] A carve moving against the surface it cuts keeps its rest cut with
  no diagnostic (`CreationMotionPlan.Borrows`): PUCK122 could name it.
- [medium] A flare's field bound is loose (`SdfProgramBuilder.AxialProfile`,
  `SdfProgram.FlareOperatorNorm`; slope about 0.22), so the bake refines more
  than needed; the bound stays sound, and its home is
  [field programs](field-programs.md)' per-shape clamps.
- [medium] Contour folds a four-probe scan finds: a thin cone at its apex, a
  thin `ChamferedRectangle` prism, a flared cylinder's top rim with open edges.
- [low] A tier between a group's narrowed final cell and its planned one is a
  second key for one mesh (`SdfMeshBakeGroup.CoarsestTier`): count how many a
  tour writes first.
- [high] A tapered tip thinner than about 1.5 bake cells does not bake, so a
  small creation cannot have a needle point (`WorldShapeDetail.FinestDetail`);
  a finer floor for small creations needs its cost measured.
- [low] No console command names a bake's pending groups or maps a slot to
  its creation.

### Residency and streaming

Owner: rendering lane · high · Next:
[the streaming plan](streaming-and-memory.md#the-build-order)'s step 5, the
floor and eviction, an engine gap that goes first; then what is left of
[step 7, the backing](streaming-and-memory.md#step-7-the-backing): page-only
reservation credit and physical compaction, and Vulkan's sparse destination's
first windowed boot and hardware qualification. Steps 0 to 3 owe their
windowed readings, and the indexed-read prototype one more window on the build
its [design](streaming-and-memory.md#sparse-backing-design-for-review) froze.
The plan owns decisions, order and checks; this packet holds the defects
beside it.

- [high] **The GI owners break the RTX 2060's device bar.** On the player
  build (Vulkan, 1920×1080) device memory peaked well past its 4.6 GB cap,
  led by the probe-trace hit cache, mesh irradiance, probe feedback and the
  resolve's `historyWindow`, and the route's second loop fell to two thirds
  of the first's rate. The hit cache, irradiance table and feedback follow the
  quality table's `indirect` tier (`SdfMeshIrradiance.Layout`,
  `HitCapacityOf`), so the lever is the tier's levels. Two things do not
  follow the table: the resolve's window (`SdfWorldPackage.HistoryWindowWords`
  per output pixel, at a compile-time `SDF_TEMPORAL_PERIOD`), whose shorter
  period on the 2060 needs the resolve compiled once per period; and the
  `MemoryClass.Fixed` render graph and shadows, which read over the limit, as
  does `SdfLightingHold`'s coarsest rung. Check: the 2060's route holds
  device memory under its cap and the second loop matches the first;
  `host.memory families` names the owners first.
- [high] **A restore the store declines for workspace memory loses the
  mesh.** A published mesh whose planes were let go takes them back from its
  store entry (`SdfMesh.Hold`); when the account has no room for the read's
  workspace inside its patience (`SdfMeshStore.WorkspaceRefusal`, "waits for
  workspace memory"), `Restorable.RunClaimed` ends the storage lost
  (`src/Puck.SdfVm/SdfMesh.Restore.cs:381`) and the mesh's groups bake again,
  though the refusal is a wait by its own name. A cold bake of the gallery or
  the debug world on the RTX 2060 with other builds running loses two to seven
  meshes a boot this way (`[sdf.mesh-bake] lost` in the log), each a bake paid
  twice. The restore wants to ask again when the account has room, as a
  deferred device block does (`GpuMemoryProvisioning.Defer`), and to end lost
  only when the entry itself cannot be read. Check: a cold debug world boot
  beside a solution build logs no `lost` line.
- [low] The half gallery (`worlds/gallery/gallery-half.puck`) spawns its
  stand-in peers at the origin, where it has no ground: `world.population 3`
  leaves each falling without end (`body.where 4` reads a height a thousand
  metres below the floor). Its spawn distribution wants a point on the
  forecourt.
- [high] **Host memory: the large object heap is mostly gaps** held open by a
  few long-lived arrays (4.4 GB managed, 2.8 GB LOH, about 0.2 GB live large
  objects on the 2060's player build). The rule is in
  [data and memory](../../.claude/skills/dotnet-performance/SKILL.md):
  reference-free scratch and tables are native (`OwnedBuffer<T>`). Still
  managed:
  - the presentation field's evaluator (`SdfFieldEvaluator` per
    `WorldQueryField.PartOf`, about 68 MiB a palette edit): move side data to
    tables indexed by instruction so the stream holds no references, keep its
    tables owned, and give `WorldClient.StaticField` reader holds
    (`ReaderEpochs`); the program constructor's analysis tables add about
    6 MiB a build;
  - landed and far meshes built as managed records (`SdfMeshPlanarMerge.Merge`,
    `SdfMeshCollapse.Levels`, `SdfMeshChunks.Bake`, `SdfMeshCluster.Build`)
    before `SdfMesh.NativeCopy`: write into an `SdfMeshStorage`.

  Check: the 2060's route ends under its host bar with the LOH flat across
  loops, and `puck host heap` reads live large objects near the heap's
  large-object bytes.
- [medium] **Read the native allocator's slack on the 2060's route.**
  `MimallocAllocator` purges, commits by use and returns idle workers' pages
  (`MemoryAccount.WaitIdle`); whether that is enough is unread.
  Check: the resident native-allocator row tracks the named owners within a
  stated slack (`host.memory`'s native row and residual). If live blocks pin
  empty pages, give mesh payloads and the irradiance volume their own heap.
- [high] Measure the session-residency fix on the 4070: a cold debug-world
  boot built 55 residencies and the device pool held 15.5 GB. A boot session
  cannot share the boot world's residency while a row its scene reads withholds
  from it, as a hiding deal's face rows do (`WorldFramePresenter.AttachSharedWindow`
  is the sharing path).
  Read the residency count, the pool's
  held and peak bytes and the cascade families at the spawn and in the
  painting wing.
- [high] On D3D12 the mesh region refused meshes instead of coarsening, so
  the lake, the glacier's ice and the falls did not draw. The causes are fixed
  at source (`SdfResidencySelector.Budget`, `SdfResidencyGrant.LimitBytes`,
  `SdfMeshPathBake.Retier`) but do not hold under a small device budget: the
  2060's D3D12 still read thousands of `region-refused`. Check: a settled
  D3D12 world reads `region-refused=0` with a raised `detail-bias`, on the
  4070 and on the 2060 with its table applied, the lake drawn from `glacier`.
- [medium · unconfirmed] Under the `rtx2060` profile a source build's bakes
  never settled (`world.wait bakes` kept chasing detail); whether a build that
  may bake still chases a moving tier bias there (`SdfMeshTier.Biased`) is
  unread.
- [medium] Before sparse external targets are used, keep exact host-word
  coverage of disjoint writes across remapping (`GpuRegion.StageOwed` re-owes
  only the known prefix); step 7 owns it with a remapping law.
- [low] `GpuBufferPages.Lease.IsCurrent` rescans pages after any unrelated
  revision; step 7 owns revision-aware validation before sparse churn.
- [medium] Background GPU work is serviced inside D3D12's swap chain wait but
  not inside Vulkan's present wait (`VulkanRenderer.TryWaitForPresentQueue`),
  so a paced Vulkan host steps it at its pumps alone. C0.6 owns the Vulkan
  half.
- [medium] The ray-query structures (`SdfMeshProbeGpuWork.Rays.cs`,
  `SdfMeshTraceBottoms`) and the estimated trace words
  (`SdfMeshIrradianceScene.EstimateGpuWords`) sit outside `SdfLightingHold`,
  and a second scene of one world reserves shared trace words again. Ask the
  device's prebuild size per traced geometry as its mesh is first named, and
  reserve shared geometries once in `SdfMeshProbeScenes`.
- [medium] A volume's words stand twice (`SdfMeshIrradiance`'s host copy and
  the probe service's feedback table), and a relayout or reattach sends the
  whole volume through a host snapshot (`SdfMeshIrradiance.Gpu.cs`'s
  `volumeSnapshot`): stage from the volume words under a hold of `m_blocks`
  and size staging by chunks.
- [low] A mesh region's staging states no class
  (`SdfResidencySelector.RegionStagingOwner`), so an oversized flush is
  admitted past the limit: reserve the staging with the flush that sizes it.
- [low] A store read finding no workspace within
  `SdfMeshStore.WorkspacePatience` is a miss that rebakes; it could wait as a
  deferred job does.
- [medium] A fixed reservation (a shader pipeline's replacement) is refused at
  a full pool and elastic storage does not give way (`SHADERPIPE_BUDGET`); the
  plan's step 5 gives way.
- [low] A test schedule admits no authored command (`WorldScheduleCommands`,
  `WorldSchedule`): admit them under the step's own principal.
- [medium] The `seams` route walks no free flight yet, and a benchmark run
  does not drive the mixed-sound recording `capture.start` offers.
- `world.instance.stop` on a routed world leaves its per-view residencies in
  `world.residency`, and the garden painting's windows stay `waiting` for
  hundreds of ticks; whether either is intended is unconfirmed.
- `world.residency`'s per-group `resident` count and `all-resident` stamp are
  not reset by a device loss.
- [unconfirmed] Vulkan loses the device now and then on the benchmark route
  and recovers; `VK_EXT_device_fault` named instruction pointers, the last
  checkpoint `beacon-eye/sdf.world$pyramid`. At the next loss read
  `stderr.log`; if it names the same pass, look in
  `passes/sdf-mesh-pyramid.comp.hlsl` for an out-of-range read.
- [unconfirmed] A pane-mapping law fails because its fake host's boot session
  is never reached from the walk's seeds: check whether an authored root
  leaves a world's views unseeded in a real World.
- A world field's height-field reference (`SdfHeightField.Publish`, from
  `WorldFieldEmitter`) keys a new mesh whenever a column turns wet or dry, so
  water rebakes as it settles; whether the reference should hold every column
  that can rise is the field owner's design question.
- One group in the debug world has a mesh no draw names, unidentified.
- [low] The mesh store holds older sets to a share of its volume
  (`SdfMeshStore.RetainedSets`, `CapacityOf`): retire by age of last use if a
  store fills with them. A waiting group takes a finer rung only when its own
  bake lands it (`SdfMeshPathBake.TakeLandedRungs`).
- [medium] A heap walk (`puck host heap --pid <pid> --min-mib 2 --depth 2`)
  names large tenants no step bounds: `WorldComposedDocument` (about 36 MB)
  and `ComposedLayer` (about 10 MB), which a player's process could release
  after boot; a `FieldCellDelta[]` in `WorldSnapshotStorage`; and pooled
  2–64 MiB arrays in `SharedArrayPoolThreadLocalArray`, the shape of one
  `System.Text.Json` write of about 13 million characters (not
  `ContentDigest.HashText`). Find that write with a trace from process start
  and stream it; give every large tenant an owner row or a reason.
- [medium] A reload or boot serializes whole documents into growing byte
  buffers: one `world.reload` sampled about 520 MiB, led by
  `CanonicalJsonDocument.SerializeCompact`,
  `CreationDocumentJsonConverter.Write` and `CreationDocumentJson.Read`. A
  serialization whose reader only hashes or compares needs no array.
- [low] Step 2 names the trace scene's current hierarchy only; a scene a job
  still borrows sits in the managed residual until its last claim ends.
- [low] `SdfMeshProbeScenes.Upload.Dispose` swallows faulted export work: count
  it on cancel.
- [low · plausible] A probe job cancelled by the admission timeout never reads
  as stale-scene evidence (`SdfMeshProbeGpuWork`'s `AdmissionWait`,
  `m_traceOwed`), so the scene cannot rebuild while a bake is pending: count
  the timeout as evidence.

#### Memory on the Deck tier

Owner: the streaming plan's owner with the job system's designer · high ·
Next: the memory reading on the integration head
([verification debts](#verification-debts), item 2), then owned storage for
the largest tenants it names. The bar is read by
[the plan's recipe](streaming-and-memory.md#how-the-bars-are-read).

- [high] The RTX 2060 held about twice its 6 GiB host bar over the route, and
  the 4070 more than 20 GiB of private bytes, both before later cuts; the head
  is unread. Trimming tenants one at a time has not met the bar. The
  replacement is [the job system](engine-job-system.md)'s one byte-accounting
  owner: large derived products (program words, mesh workspace, lattices,
  probe tables) in owned storage the account can see, bound and evict, and the
  managed heap holding only what the collector should walk. Anything a world
  holds must be evictable by the residency that asked for it.
- [medium] Under the 2060's profile a player build declined over a hundred
  stored mesh loads for lack of host room, keeping coarser tiers
  (`sdf.mesh-cache`'s `loads-declined`).
- [medium] `WorldCameraClearance` keeps a whole CPU `SdfFieldEvaluator`
  alive, tens of megabytes; the cut is in its instructions' and certificates'
  layout. Next: `puck host heap` on a windowed World.
- [medium] Several gigabytes of managed heap are unnamed by any owner row,
  and the bar is read on private bytes; the residency packet's large-object,
  heap-walk and allocator-slack items own it.

### Lighting and GI

Owner: next lighting batch (rendering, strongest-judgement review) · high ·
Next: [what the GPU trace still owes](illumination.md#after-the-gpu-trace),
the plan's step 3: the moving-sun lockstep drain and the outdoor difference
from the CPU reference. Measure the live relight backlog under an accelerated
day, the valley at dawn and dusk, and the first frame and settled light after
a teleport. [The plan](illumination.md) owns the steps and the
[mesh-GI reference](../../.claude/skills/rendering/references/mesh-gi.md) the
fixed poses and rejected approaches; the live convergence defects seen on all
three machines are [Next](#next) item 11.

Known failures the labs show on settled scenes, each judged in its lab:

- **Lamp shadows** (`labs/light.puck`, `debug.go light-occluders`): the
  pendant is lit and `world.occluders` keeps all five occluders, but no lamp
  shadow reads on the floor, probably swamped by its ceiling bounce; small
  bright smudges at wall-to-wall corners.
- **Screen spill** (`debug.go light-night`): the test-pattern screen and cyan
  panel cast almost no coloured light around them.
- **Metal reflection banding** (`labs/shapes.puck`, `gallery.show
  shape-sphere`, camera at (0,1.5,2.6) looking at (0,1,0.3)): the copper
  sphere's underside shows dark bands; next suspect the step-budget fade
  (`late`); the structural fix is a cheaper march near surfaces.

The analytic occluders
([handbook](../rendering/sdf/handbook/lighting-and-shading.md#analytic-occlusion-proxy-spheres-capsules-and-boxes)):

- [medium] One solid stands for a whole creation at its rest box
  (`WorldCreationOccluders.LocalOf`): a solid per motion owner riding its
  part's slot (`OwnSlot`), fitted from the part's shapes.
- [low] A session scene (`WorldSessionSceneEmitter`) carries only authored
  occluder rows; its placements' and bodies' need the mirror's anchor scope.

The air's in-scatter:

- [medium] The sky's in-scatter is lit by one scalar a view (`airLight`), so a
  valley seen through a hall's opening hazes at the hall's share. Give each
  render sample a share: split its air at the camera sample's reach into a near
  part lit by `airLight` and a far part lit by the open sky the probe gather
  resolved (`sdfViewsSkyShareAt`), folded into the sky-reading weights before
  packing (`sdfPackSampleAir`, `sdfSampleTransport`); the composite and
  `sdf-world-views-reflections.comp.hlsl` stop multiplying by `airLight`.
  Waits for the screen-space reflection lane; forcing case: the valley seen
  from the nave at noon.

Light through coloured glass:

- [high] The irradiance volume does not bounce light that coloured glass
  coloured. The cascades carry it (`glass.castsColor`,
  `SdfGlass.ShadowColorExtinction`, `sdfVisibilityTintWord`,
  `sdfLightTransmission`), but the probe trace traces no glass, so the patch
  bounces white. Carry the same RGB through the probe trace's visibility bits
  (`SdfMeshIrradiance`'s capture, `shade/sdf-probe-trace.hlsli`). Beside it,
  only the primary role keeps a colour.

The volume's cost and convergence:

- [medium] A fresh probe's relight traces every hit texel toward every
  shadowing point light in range (`sdfProbeShade`), so a window beside many
  lamps stays stale for minutes: share per-light visibility across a probe's
  texels, or cull lights by hit distance first.
- [low] The `scene-placement` cancel in `SdfMeshProbeGpuWork.TryTake` and the
  `scene-upload-stalled` stop (`UploadStalled`) are reached only windowed: a
  law over a fake device with unplaced meshes, and one whose uploads never
  carry the scene's chunks, would witness both.
- [medium] Faster probe convergence costs host time: on a loaded machine the
  valley chapter read simulate and produce a third higher with indirect on.
  In a quiet window run `puck benchmark --route gallery --backend directx
  vulkan` before and after the probe-jobs change and with `world.indirect
  off`, beside `[sdf.mesh-gi] done`; if it holds, trace the worker and the
  frame thread's `Record` and `TryTake`
  (`SdfMeshIrradianceScene.HasGpuPlacements`).
- [high] The irradiance scene's settle: (a) the trace scene goes stale as
  views retier: a group the trace judge (`SdfMeshTraceJudge`) declines or has
  not judged, or one that arrived out of view, traces the tier it draws
  (`SdfMeshDraw.Trace`), so its scene names a mesh the region forgets
  (`SdfWorldTables.TryProbeScene`, `sdf.mesh-gi.scene-unplaced`). The judge is
  slow (hundreds of groups minutes after a warm boot) and its verdict belongs
  in the mesh store; a declined or unjudged group needs the
  [stable trace mesh](illumination.md#after-the-gpu-trace), once
  `trace-drawn` and `trace-declined` say how many need one. (b) The windowed
  readings on both backends are the lead's.
- [medium] A held frame's hold stops at the instance
  (`IRenderGraphPackageFactory.WithheldOf`), and a residency no scheduled
  render reads is not driven (`SdfGpuWork.Drive`): propagate the hold to the
  consumers and drive every residency that owes lighting.
- A lead for the outdoor attribution:
  `SdfMeshIrradiance.DescribeRelightReference`'s next-bounce discrepancy at
  `world.probe -3 1 -5 0 1 0` with the day held; separate retraced hits,
  shadow rays and the CPU and GPU feedback gathers first.
- [medium] A camera sample is traced and relit on the frame thread under the
  volume's gate (`SdfMeshIrradiance.CameraRadiance`), outside the budget: move
  it into the worker's batches (`camera-relights`).
- [medium] GPU probe work duplicates memory and copies: a CPU copy of the
  feedback region as large as the volume (`trace-feedback-shadow-bytes`);
  `Record` reads back `SdfMeshProbeRelight.ResultWords` though the host reads
  only each row's light list and moved flag; a relight that traces nothing
  stages and publishes its record's surface map though it only copies it from
  the published record (`sdf-probe-cache`), which a publish step of the lit
  words alone would halve; with ray queries the device holds both the
  acceleration structures and the software walk's scene (about a gigabyte):
  keep one, after a device law judges their hits against each other.
- [medium] `SdfMeshIrradianceScene.GpuArena` never lowers its word count, so
  Vulkan keeps its high-water mark; reclaim it safely, and unify the arena
  with `SdfMeshRegionArena`'s keyed placement over shared free ranges.
- [medium] A world's session copy shares few trace geometries with the world
  (328 of 1,954 on the 2060's route). Compare the trace geometry keys after
  both scenes take demand from `SdfDisplayDemand` and find what still
  separates meshes of equal content.
- [low] `SdfMeshProbeScenes.RecordOwed` and `SdfMeshRegionStore.RecordOwed`
  each keep an upload slot ring: one type both record through.
- [medium] Full relight, selection, metering and hit-cache paths need CPU and
  GPU parity coverage.
- [low] A teleport brings long-relit cells back and the next cycle prints
  `behind` with their age, which reads as overload.
- [low] The background budget leaves held-frame jobs uncharged, weighs no two
  services' reservations, and the probe coordinator cuts its batch to the whole
  allowance (`SdfGpuWorkBudget`).
- [medium · unmeasured] The night floor (EV 2) lengthens every point and spot
  light's range about five stops day and night (`WorldRenderExposure.Resolve`):
  size ranges by the live floor if the cost shows.

What the light gets wrong:

- [medium] Raising the indirect tier from off draws shaded sides black for
  seconds (`sdfMeshAnswers`): find which restaged volume state answers with an
  empty cube.
- [high] Emissive faces light the world only where a probe's fixed rays meet
  them: the hall's 0.4 m ceiling strips (`hallStrips`) leave rows of blotches.
  Integrate an emitter over its solid angle: static emissive faces as area
  sources in the relight's local part and, near field, in the views pass. A
  design lane with review; it owns interior blotches and the stair stains
  `world.probe` names an emitter for. `lightsAs: Face`
  (`SdfProgramBuilder.EmitterFace`) can already light a near field.
- [high] Emitter faces cover a static box's front face only. Owed: a tube form
  for a sweep's core (the flaw's neon, `worlds/gallery/building/flaw.puck`), a
  face on a stamp riding a slot (`PoolShapeFrame.EmitterFace`), a glyph-decal
  screen's light, the trace's reading of paints at the hit, and a lane-driven
  emissive's reduction re-running as lanes move. Neither a screen nor an
  emitter face enters the relight (`SdfMeshIrradiance.Lighting.Capture`), so
  their light bounces nowhere: trace a bound screen's light in the relight's
  local part at its reduced mean, as a rectangle of its face's area.
- [high] The wrapped side's self-shadow term has failed three reviews, each in
  a new topology case. [Transmission](transmission.md) replaces it, closing:
  the exit layer doubling cascade draws, the grazing slope clearance
  (`SdfMeshShadowSlopeBias`), and bodies clipped at a portal or mirror read as
  thin casters (`SdfMeshDraw.EnclosesSolid`).
- [high] Night, from the owner's walkthrough at the lawn's trees:
  - [unverified] the jump to night starts a lighting epoch whose relights read
    no earlier probe (`JumpRelights`): verify at the lawn's trees (no canopy
    glowing green) and in the toybox with every light off, then turn the
    camera;
  - the settled night reads as a dim overcast day: the night look is an
    authored standard style (exposure curve, low-light desaturation and blue
    shift, the moon's colour and strength); the night exposure is the lead's;
  - a brief bright glow around 20:00, uncaptured, with near-whole-frame
    changes about every 2.4 s at small mean luma.
- [medium] The outdoor lighting has no direction (pale grey-blue sky, white
  sun, hard black shadows with no sky fill, no rim, no haze): a
  lighting-direction pass with the owner; [the terrain pass](terrain-pass.md)
  covers materials, haze and far shadows.
- [medium] A concave carving does not read as a hollow
  (`shape-blend-subtraction`'s bowl; 2 m probes miss a 0.6 m cavity): a cavity
  term (baked AO or bent normals); for soft wedges behind furnishing edges, a
  finite-extent probe.
- [medium] The light switch is a geometry change (`gallery.lights.all` swaps
  prototypes) and retraces probes; the relight reads a lane-driven emissive as
  zero (`SdfMeshIrradiance.Shade`): read the lane there, then author the switch
  as a lane.
- [medium] A surface no published probe answers is lit by the camera sample
  (`sdfMeshAnswers`): re-confirm the far-east level-2 view at (47.6, 9.1, 23.3)
  and the valley summit on both backends.
- [medium] After bake-scale, member normals stay unit length while root
  normals take the inverse scale (`sdf-mesh.hlsli`), the likely cause of thin
  bright lines on a quarter-size Moth's back plates: normalize both after the
  scale. Repro: `body.pose 6.16 0.07 30.43 23 0 0` at scale 0.25 with
  `view.override camera look 6.40 0.30 31.05 6.16 0.24 30.43`.
- [medium] The stairwell's flight B side walls read black in `indirect`
  (`world.probe 12.3 3 37 1 0 0`): more bounces or a finer lattice there.
- [medium] A Vulkan stairwell tread shows a dark bow-tie patch absent in its
  baseline: isolate geometry and the moving bake from probe interpolation; the
  moving-bake cap counter also rises.
- [medium] The level table is engine data (`SdfMeshIrradiance.LevelsOf`) a
  world cannot choose beside `render.indirect`'s tier; re-check the far-wall
  stops (`finding-teal-roof`, `gallery-entrance`, `devices`, `desktop`,
  `rate-range`, `camera-course`, `stage`, `jump`, `flight`, `noclip`, the
  garden return portal).
- [high] Attribute visible shadow samples to their casters and refine probe
  demand inside occupied static geometry
  ([decision](../decisions/rendering.md#presentation-demand-follows-the-paths-to-a-display)).
- [high] Carry lighting inside a
  [moving room](../decisions/rendering.md#placing-a-rigid-space) whose
  sources, casters and receivers move together; reusing `SdfMeshProbeDepth`
  hits across a scale change needs to know which geometry moved and which
  paths crossed the window.
- [low · one reading] Auto-exposure's first indoor stop settled late on D3D12
  only: repeat before treating it as a defect of `SdfExposure.Meter`.
- [low] `airLight` reads about 0.42 on the open lawn at noon where
  `SDF_MESH_IRRADIANCE_OPEN_GROUND_SHARE` means one: check the per-axis sky
  shares.
- [low · unconfirmed] `render.indirect.bounces` is an on/off switch, so
  bounce-lit interiors may read brighter than intended.
- Indoors a cel style tints bounced light as its shadow band, and
  `world.debug-view shadow` paints unqueried pixels white.
- The day cycle's hold is `world.row.set state day advance …`, which no
  authored command may run: a rule effect writing a row's advance rate would
  make it a `commands` row or a binding.

Artefacts still to isolate:

- Orange patches on the hall floor near the lobby, seen once the hall's
  indirect light read neutral; whether they are sun through the entrance is
  not checked.
- The owner's depth-visibility poses in `indirect`: at
  `body.pose 66.24 4.57 14.73 329` ceiling hotspots remain and the wall clips
  white; at `body.pose 58.17 4.57 30.87 180` hard diamond and star patterns
  remain around the NOISE and ERODE plinths.
- Settlement is configured sweeps, not history-independent convergence. Open:
  a general refusal of lighting captures before every bake and the irradiance
  have settled; grazing marks at the Moth backdrop and the boardroom jamb feet
  (re-read them after the finest probes' blocker-evidence rule, which closed
  the teal room's wall foot and vertical corner); bright bands in the painting
  wing and camera-bay roof; curved bands on the level-3 stairwell wall; the
  garden portal's dark horizontal strip; the spun outlines floor's diagonal
  patches and black rectangle; the wing's north-east corner remnants.
- The SPIN exhibit (`gallery.go motion-spin`): a dotted bright seam at the
  level 3 ceiling and wall junction shows in beauty but not in `indirect`,
  `normals` or `shadow`, with bright lines at the wall's foot and the blinds'
  left edges behind it, on both backends. Geometry and direct light are next.
- The black lift and hanging-sign interiors the owner reported do not
  reproduce on settled checks; reproduce them with the original camera and
  lighting state.
- The plinths' box edges read about 45 degrees of shading error in the GPU
  bake while `puck mesh audit --cpu` scores them clean: a cluster of 32-degree
  shading normals along the bottom back edge of `--group "shape-box ("`.
- Decide (the lead's call): the coat layer's F0 semantic, consistent with the
  material model; and whether baked static copies occupy SDF instances at all.
- Depth visibility's bounded depth work and per-tier probe table sizes await a
  home in the mesh-GI reference.

### Vulkan regressions and GPU robustness

Owner: rendering (GPU leg) · medium · Next: one draw identity, which
[visibility](visibility.md)'s V1 and V2 build on; then Vulkan's crossing frame
and the pixel-pass gap at locked clocks.

- [high] **A mid-frame split of the open submission batch can re-arm an
  outstanding fence**: reading `DirectXDeviceContext.CommandQueueHandle`
  splits the batch, and the split's owner fence (`GpuSubmissionBatch.Split`)
  threw in `GpuBatchedSubmissionFence.ArmBehind`. The shadow heap now reads
  `SubmissionQueueHandle`, but other readers that run while a batch is open
  (mapped buffers, exportable images) can reach the throw. Find why the owner
  was armed or aliased, and make a mid-batch split safe or refuse it while
  recording (a review-only hazard class).
- [medium] **WARP 1.0.23 keeps removing its device** (`0x887A0005`, no page
  fault, no debug-layer message) under either runtime. In the rules lab it
  follows the creation of `sdf-world-views-shade`; in the far-disclosure lab
  the open queue scope was `sdf-mesh-bake`, then `shadows`, then
  `gpu-work readback copy`, and the process ended in an access violation
  during the fourth recovery, with the world residency's bake unfinished. The
  rules lab recovers twice, each recovery creating every pipeline again up to
  `sdf-world-views-shade`, and its third removal ends the process
  in an access violation (`0xC0000005`) with no managed stack in the runtime's
  report; a crash dump (`DOTNET_DbgEnableMiniDump`) would name the faulting
  module.
  Find what WARP faults on (a capture, or a dispatch replayed alone) and fix
  the kernel or hand WARP's defect to [upstream bugs](../upstream/README.md),
  and find the access violation in the recovery path. The system's WARP never
  finishes compiling the mesh bake's value kernel; WARP 1.0.23 compiles it in
  about 2 s, so these losses are what stand between a software device and a
  baked lab. The access violations were seen before the device creation gate
  (`GpuCreationDoor`), which stops a release freeing the device under a
  pipeline creation in flight; read the recoveries again before treating them
  as WARP's. A World started through `puck_world_start` is a publish, which
  carries no `WARP/` folder (`CopyToPublishDirectory="Never"`), so its
  software device is the system's WARP: a lab run on WARP 1.0.23 is a boot of
  the build output until a start option carries it.
- [low] **Feature queries under the Agility runtime**: its debug layer warns on
  every `ID3D12Device::CheckFeatureSupport` that
  `ID3D12Device16::CheckFeatureSupport1` supersedes it, about 75 lines a boot
  under `--debug-layers`. Ask through `CheckFeatureSupport1` with the loaded
  core's SDK version (`DirectXRuntime`) where the device has `ID3D12Device16`;
  its vtable slot is a silent invariant, read from the SDK's `d3d12.h`.
- [low] **A `puck shaders` check for short-circuit flags ahead of a
  barrier.** The rendering skill's rule to combine dispatch-wide flags with
  `and()` and `or()` before a groupshared fill is prose only. A check on the
  DXIL would flag an `i1` `phi` from a short-circuit branch that dominates a
  group barrier ([the Turing miscompile](../upstream/nvidia-turing-resolve-fill.md)),
  reusing the control-flow and dominator reader `puck shaders loop-weight`
  needs.
- [parked] **The system's WARP and the field walk** ([upstream](../upstream/warp-jit-quadratic.md)):
  the system's WARP (`d3d10warp` 10.0.26100.9818) with the one-walk field
  walk crashes in `ID3D12CommandQueue::ExecuteCommandLists` on the first frame
  whose views run, with heap corruption (`0xC0000374`) or an access violation,
  and full GBV reports no messages. No look, run or measurement waits on a
  `--software-gpu` World, and the work to make WARP compile every field walk
  kernel quickly (folding the gradient, surface and field-view kernels' sample
  loops into the walk, whose depth-weighted size `puck shaders loop-weight`
  measures at 92,000 to 111,000 against the value kernel's 24,563) is not
  scheduled. The one-walk `mapCore` stays for its hardware cost; measure the
  bake against the build before it on the 4070. Resumes when a WARP that runs
  the first frame exists (the row above).
- [medium] One undiagnosed `DXGI_ERROR_DEVICE_HUNG` on the 2060 in a route's
  garden painting chapter: if it recurs, keep the stderr log and checkpoint
  and read the last recorded passes before changing anything.
- [medium] **Destroys and uses after a device release are outside the creation
  gate.** The gate covers creations only. An object destroyed or used after its
  device is released, such as the `GpuImageLeases` background disposer
  (`DisposeLater`) or a `vkDestroy*` reaching an object whose device is gone,
  is not ordered against the release, and nor is a Vulkan drain
  (`VulkanLogicalDevice.WaitIdle`: only its fence's creation holds the device,
  while the batch split, the sparse issue and the fence wait run unheld,
  ordered against `Dispose` only by the drain lock around the fence's
  destruction). Decide whether destruction and drains hold the device, or the
  release drains every disposer first.
- [low] **Naming outside a creation is unheld.** `DirectXGpuObjectNaming`
  (`SetName`, `DirectXGpuObjectNaming.cs:38`) and Vulkan's
  `vkSetDebugUtilsObjectNameEXT` (`VulkanDeviceCommands.cs:604`) run under a
  hold only when they are called inside a creation.
- [high] **One screen row of the main view is unwritten at some window
  sizes**: at 1600 by 900 on D3D12 a one-pixel row near y 488 reads no hit
  (`world.view.pick primary 0.3 0.5433`). Suspect a dispatch or tile cover
  rounding a size not divisible by its group, or the placement pass's rect
  math. Check: absent at 1600 by 900 and a few odd sizes on both backends.
- [low] The windowed frame bar opens at 2560 by 1421 on a 1440-high display;
  a borderless window would give the full 1440.
- [medium, before V1] Draw identity is tracked twice (`SdfMesh`'s counter read
  in `sdf-mesh-selection.hlsli`; `SdfWorldTables.MeshRegion.cs`) and
  `sdf-mesh-occlusion.comp.hlsl` checks neither, so a renumbering hands a draw
  a neighbour's level and visible bit: one per-record generation checked for
  both.
- [medium] The bake's output differs by backend (Vulkan's sample and triangle
  counts differ slightly): compare `[sdf.mesh-bake] slow` and per-group counts.
- [medium] A Vulkan cold bake once lost the device on a nested view's first
  glass draw; a loss now lists the objects at the fault address
  (`VulkanDeviceAddressBindings`): fix what the next report names, and close
  after a batch of clean cold bakes.
- [medium · unconfirmed] The World descriptor set is rewritten in place when
  the binding revision moves (`SdfWorldTables.WorldSet`), but
  `SdfWorldTables.ScreenContent.cs` bumps the revision in two places not shown
  to run between frames: prove it or move the bump to the frame boundary.
- [medium · unconfirmed] Vulkan's GI trace fell behind and printed no `done`:
  compare base and tip before calling it a regression.
- [medium] A Vulkan crossing frame costs several times D3D12's (first
  submissions after a reconfiguration block in `vkQueueSubmit`), and steady
  Vulkan frames alternate long and short around the pacer.
- [medium] Vulkan's pixel passes ran a quarter slower than D3D12's on the 2060
  at live clocks; re-measure at locked clocks or by replay first.
- Settled parity in the lift shaft: a cold Vulkan shaft is near-black until
  its draws and GI complete, then meters below D3D12's; repeat settled and
  verify the whole gallery on both.
- A cold-bake windowed Vulkan boot allocates heavily with second-long
  collections: re-read quiet, then find what it allocates.
- Vulkan's board-integrated boot: the patrol reports dozens of stalls, worst
  near a second at (49,25); cause unconfirmed.
- [medium] Harden D3D12 binding and bring-up around a device removal:
  descriptor writes (`DirectXGpuBindings.WriteBuffer`, `WriteSampler`,
  `WriteStorageImage`, `ViewSlot`) and `AllocateSet` do not check the heaps
  are still the device's; `DirectXDeviceContext.EnsureCreated` takes no lock;
  pipeline, pool, set and command-buffer tokens are bare `GCHandle`s with no
  generation (`DirectXImageViews` shows the checked form).
- [low] The draw path's lows: `SdfMeshCull.Keeps` and its HLSL twin kept equal
  by nothing; Vulkan never checks `maxDrawIndirectCount`
  (`VulkanGpuRecorder`); the single-slot Vulkan fallback hard-codes mesh push
  stages; the wave-sum proof assumes 64 lanes; per-geometry facts copied into
  every draw record and the level count stored twice; 256+ levels throw at
  staging instead of being refused where built; stale comments in
  `SdfMeshOcclusion.cs`, `SdfWorldPassRecorder.cs`, `SdfMesh.cs`,
  `sdf-mesh-shadow.vert.hlsl`, `IGpuRecorder.cs`.
- [low] `ShaderPipelineRenderNode`'s frame recording has no one owner: a
  `FrameJob` owning recording, cadence checkpoint, copy, publication and error
  generation fixes the sticky `LastRecordError` across a device loss, layout
  assigned while recording, and `AbandonRecording` disposing the old pool
  first.
- [low] `VulkanImportedWritableImage.BeginWrite` submits its queue family
  acquire every frame, splitting the batch: defer it into the batch.
- [low] The drain split is attributed differently per backend (`QueueDoor`
  against `GpuQueueCause.Drain`): use one form.
- [low] `VulkanGpuPipelineFactory` reads statistics before checking
  `CapturesStatistics`.
- [low · unconfirmed] `SdfMeshProbeGpuWork.Scene.cs` fills a merged upload gap
  with the new export's words, zeroing old-only words if that upload were
  cancelled.
- Full GPU-based validation at the standard stops did not complete.
- [medium] `SdfMeshOcclusion.RecordEarly` commits `VisibleCleared` and drops
  `SeedVisible` when it records, not when the recording submits: note the
  recorded clear, commit only on submit, forget on abandon.

### Linux bring-up

Owner: rendering (on a RADV machine) · medium · Next: the field pass's walk
and the bake's per-frame GPU budget, below. `puck kernel-statistics` shows
`sdf-world-views`, `sdf-world-views-shade` and `sdf-glass` still spilling on
RADV.

- [medium] **RADV's ACO miscompiles a kernel that spills**: the reshaped bake
  kernel no longer spills, but the defect stays in ACO's pre-RA scheduler for
  any kernel that does ([the upstream page](../upstream/mesa-aco-gradient-spill.md));
  filing it is [the owner's decision](#owner-decisions). A RenderDoc capture
  as the repro is owed, and first `gpu.capture --capture-tool renderdoc` on
  Vulkan must capture the World's frame (it writes two queue submits and no
  dispatch).
- [high] **A heavy rebake still costs the frame its bar**: while the gallery
  rebakes most groups (after a window resize) the GPU is busy about 30 ms a
  frame and two thirds of frames miss, though the bake workers run at
  `HostThreadClass.Background`. The bake's GPU work needs a per-frame budget,
  and work on the runtime's thread pool needs a classed pool.
- [high] **The field pass's cost grows with the objects near its plane**:
  `world.slice.live camera mode both` in a settled gallery loses the device on
  RADV, one dispatch outliving the graphics-ring timeout. `sdf-world-field`
  walks every `SdfFieldEntries` entry whose sphere could beat the pixel's best
  (about 130 overlap near the avatar). The fix is a walk whose cost follows the
  instances that can win at a point.
- [medium] **Tests that fail only on Linux**: `RunDirectorySweepLawTests`
  (path too long, symlinks), `TemporaryDirectory`'s symlink teardown,
  `WorldDocumentCarrierLawTests`' ordering, and a hang in `Puck.Shaders.Tests`.
- [low] A refused `puck_world_start` build said "no error line" and quoted
  only projects building: the refusal must name the error.

### Author shaders

Owner: rendering · ordinary · Next: [the plan](author-shaders.md)'s step 2
legs on the RTX 2060 and the Deck, then step 5 (the work bound calibrated and
the device-loss quarantine), then step 6 (the engine's layers migrated to
standard programs).

- [medium · unconfirmed] One authored program edit compiles two sets
  (`shaders.compiler.runs.dxc` rose by 4 where views and glass make 2), likely
  a requested set overtaken while the active and declared sets move on
  different frames.
- [low] A player without a shader compiler shades an undeclared program
  through the interpreter: `world prepare` compiles only declared program sets.
- [low] `SdfWorldPipelines.Acquire` leases `ViewsPlain` and `GlassPlain`
  beside the interpreter pair, so every boot builds both pairs: make the pair a
  demand (`SdfWorldPipelines.AcquiredOnDemand`) without a stall.
- [low] Extracting `bloomSelected` added 48 alloca stores to `place.comp`'s
  DXIL; a GPU timing of `place` shows whether the driver removes them.

### Ink

Owner: rendering, one lane a step · ordinary · Next: [the plan](ink.md)'s
step 1, presented bursts that show whether a searched line and the hatching
hold in motion, then step 2, deleting the style mark and curvature built-ins
the standard no longer needs.

- [high] The edge search is over [the frame budget](frame-budget.md)'s ink
  share (about 0.9 ms at 2560 by 1440 against 0.4, scaled). The key and clip
  bit now ride the visibility record (`SdfVisibility`). The lead's quiet window
  reads `views-filter` and `views` with and without `SDF_VIEWS_OMIT_INK`; if
  still over, seeds written by the surface pass are the next cut.
- [medium] `world.shaders.reload` and `world.reload` reach the boot world
  alone: a federated world a seat has crossed into keeps its kernels and
  documents, so its look cannot be iterated without a restart.
- [low] The material cut shares the contour's crease threshold now: capture
  one chamfer seam between the old and new thresholds.
- [low] An unbuilt idea: a cel style keeping continuous diffuse on its shade
  side and stepping only the lit side; `world.styled off` should also turn off
  a material's own cel style. Judge both against current ink and cel first.

### Temporal shimmer and cadence flicker

Owner: integration rendering follow-up · medium · Next: the still-view burst
on Vulkan and at 2560 by 1440 ([verification debts](#verification-debts),
item 1).

- [medium] Unverified: a resolve that re-runs over a standing surface pass may
  reconstruct with another frame's jitter. The resolve's signature folds in
  terms the surface pass's does not (`UpscaleSharpness`,
  `SdfWorldTables.ComposeSignature`), so a change to one of them alone can
  schedule the resolve while the surface pass and its records stand; whether
  `SdfTemporalHistory.Frames`, and with it `passGroup.jitter`, advances past
  the phase those records were rendered at is not read. Check it by changing
  the upscale sharpness at a converged still view and reading the resolve's
  jitter against the records' frame; if they part, sign the resolve by what
  its records were rendered with, or hold the jitter while they stand.
- [medium] A one-pixel bright vertical line inside a floor reflection in the
  light lab mirror room (`view.override camera look -46 0.75 -10.5 -36 0.75
  -12.5 60`, EV 12.5), gone with reflections off; march, records and surface
  measure uniform, so it points at the temporal upscale or the resolve
  clamping one column. Next: the four-cell blend's tent and plane weights
  across jitter phases, then the resolve's clamp. Beside it, red and blue dots
  along the output's bottom row.
- [medium] A still view at the glass pose keeps faint shimmer (one or two luma
  steps) along depth and ink edges
  ([glass](../rendering/sdf/handbook/frame-rendering.md#glass-after-the-opaque-image)).
  Recipe: `worlds/gallery/gallery.puck`, `view.override camera look 52 10.65
  18.4 59.7 8 27 74`, day held, temporal on, simulation paused, a 17-frame
  presented burst; judge the still region alone. The press's smeared shaken
  words are a separate item ([the press](../game/press.md#what-it-does-not-do-yet)).
- [medium] The off-mode sill burst once showed two paired flashes; not
  reproduced since the lintels moved. Re-measure with the display on at a quiet
  cadence on both backends, reading the shadow entries' counts in
  `world.rates` (region 0.36 0.78 0.32 0.1; `body.pose 16.15 13.57 37.28 191 0
  0`; `view.override camera look 15.508 16.895 33.842 16.155 14.57 37.279 55`;
  lift held open at level 3).
- [medium] Five ranked changes from the temporal stability study, none built:
  a shadow ray per screen cell for traced ranged lights (the orange floor
  patches with sawtooth edges; a cheaper first step stores a fractional light
  share per probe); brightness-weighted taps in the moving resolve only;
  restarting a still pixel's window when a light reaching it moves (confirm
  the defect first); naming the views limiter by a GPU capture before cutting
  its live registers; ramping a probe's relight only if a day-cycle burst
  shows pulses.

### Standing passes

Owner: integration rendering follow-up · medium · Next: the companion's rate.
A pass signs with the changes its own draws can show
([decision](../decisions/rendering.md#a-pass-stands-on-what-it-can-show));
what keeps a pass rendering on a still frame, in the order `world.residency`'s
motion line and `world.counters render.record` show:

- [medium] At the stage spawn the hovering companion (`body:42`) drifts by
  millimetres and poses at the stride tier (60 Hz): whether a hover's drift
  should rate as a stride is the body rate's question
  (`WorldCreationInstances`' `BodyHertz`).
- [low] `SdfWorldTables`' `FlushMotion` refuses a batch by a bound derived from
  the rows' boxes; the owner's rate sphere carried through
  `SdfMovedTransforms` would refuse it without visiting the rows.
- [low] An opening's emission reaches every shading scope, since no peak
  bounds its luminance; a bound from the window's exposure share would let an
  out-of-reach view stand.
- [medium] An unbuilt idea: a creation every view's sight hides poses at its
  cheapest tier; a pose is then at most one floor period old when it comes
  into view.

### Depth of field

Owner: rendering, after a research round · ordinary, the owner's go-ahead ·
Next: the research round, once the frame bar is known.

- Puck has none. Weigh separable complex-kernel circular bokeh
  ([Garcia, GDC 2018](https://media.gdcvault.com/gdc2018/presentations/Garcia_Kleber_CircularDepthOf.pdf))
  against gather with tile dilation, with near and far layers handled
  correctly, and a Puck-native option: defocus traced from the field's exact
  depth where a view renders the field.
- A mechanism, not a look: focus distance and aperture are camera-program
  operations, off by default, opted into by the standard or an author.
- Proving cases: a photo area (a focus pull on the subject), Wonderland
  (shallow focus as the scale cue), portals and screens.

### Certified field contact

Owner: geometry and bake lane (sdf-authoring, rendering, physics) · medium ·
Next: box and ellipsoid bodies, then clearance close to a slope. Relief
colliders and the field provider read one certified solve
(`FixedFieldColliderContact.Solve`); [the terrain pass](terrain-pass.md#open-order-of-work)'s
step 7 is this packet.

- [medium] Box and ellipsoid bodies solve from their centre
  (`FixedFieldColliderContact.SolveVolume`): cover the volume with core spheres
  as the certified sweep does (`FixedFieldContactSolver.WalkCores`).
- [medium] Clearance just past a slope's reach is unproved in a thin band
  (`Sampler.ClearsBySlabs` proves a sphere clear at 1.13 to 1.21 reaches), so
  the step-up's across move and the carry release refuse the pose: an oriented
  box in the surface's frame, which needs field bounds over a turned box.
- [medium] A body at a hard subtraction's convex crease is unproved (all of
  `physics.contact.field-unproved` comes from `riverChannel`'s bank): a bound
  that follows the crease, splitting the box where `max` changes operand or
  reading the cut's analytic surface.
- [medium] Relief bounds for non-exact primitives
  (`WorldColliderSet.CopyReach`, `SdfSolidGeometry.DilationGain`): take each
  shape's gain from the evaluator's reach certificates.
- [medium] A carved creation's contact narrows to analytic pieces only for
  hard unions and subtractions (`FixedFieldPartition`): bound a blended
  operand's reach with the certificates (`SdfFieldEvaluator.Certificates.cs`).
- [medium] `world.collision.probe` (`FixedFieldContactSolver.Probe`) answers
  nothing at a third of a 1 m grid around a flat-crown tree, can read the
  floor 6 m below, and reports exits through other solids: check its
  projection and bracketing against the Superellipsoid's lower-bound field.
- [medium] The Superellipsoid's field (`SdfFieldEvaluator`, `mapCore`) is a
  loose lower bound far away, and no cull certificate
  (`SdfFieldEvaluator.TryLocalCertificate`) covers it: take a maximum with the
  bounding sphere's distance, once, in `SdfFieldFormulas`.
- A ground snap brackets a field collider's push by halving the reach
  (`FixedSupportDistance.FieldProbes`): a directed certified descent,
  `CertifiedFieldSweep` carried as an `ICertifiedSweepQuery` the World
  supplies.
- [low] Relieved instances are never culled from `WorldSolidField`:
  `NoiseDisplace` has no reach certificate (`TryCertifyInstance`).
- [low] The Moth creeps 0.04 m in x over 3,000 ticks at the rim, cause
  unknown; the 58° face check has not run on the certified solve.
- Contact cost at the rim: further cuts go over the job system's partitions;
  an octave cut is only the drawn relief's own, never a contact
  approximation.

### Collision versus drawn mesh

Owner: next geometry and bake lane · ordinary · Next: the groups sharp boxes
left worse, then the valley sectors' buried colliders.

- [medium] Moving solid fields have no spatial culling
  (`WorldColliderSet.MovingField`): a distant solid adds 347
  `sdf.bounds.evaluations` a path. Give the moving set a bounds hierarchy and a
  query contract that tells a clearance certificate from an exact value, and
  prove skipped rows change no contact, raycast, navigation, gradient or
  material; verify with the same counters.
- [medium] Sub-cell features draw badly where boxes touch or a thin layer sits
  in a union: `goTable`, `hall-floor-2` and `-3`, `wonderland-room` and
  `hall-floor-0` (flat tops turned 180°), the lift doors,
  `device-humble-gaming-deck-television`'s open edges. The fix is a field that
  is a distance across a seam, or crossings and normals (`TryNormal`) that
  never read an interior sample.
- The 178 uncertified collider witnesses lie on the valley sectors' masses: the
  render cuts each buried part at the floor plane (`terrainFloorCut`) while
  contact collides it whole. Take the same cut, or count them as buried.
- [low] The query field excludes `desk-chair`, whose evaluator refuses a
  `RepeatPolar` fold: give the fixed-point twin the fold, or bound it.
- [low] Carving blends collide as their composed field
  (`CreationStampEmitter.CollidesAsField`): check places relying on whole-box
  contact.
- [high] One body walking on relieved ground costs about 0.8 to 1.0 ms of
  motion a tick on the moon (the flat foot's axis probes included), against
  about 0.15 ms standing. A walking body asks about 220 point samples and 53
  bounds walks a tick (`physics.contact.field-samples`, `field-bounds`).
  Timed warm on the moon ground's contact lowering (`WorldSolidContact`,
  regional, one instance), a point sample is 1.9 µs with the relief and
  0.3 µs without, and a body-sized bounds walk splits as follows:
  - the bare sphere: 0.65 µs, 3 instructions;
  - the sphere with the relief: 2.1 µs, 10 instructions;
  - the authored craters near the pad: about 3.8 µs more for about 24
    instructions;
  - the relief over the cratered ground: about 3.5 µs more;
  - recording regions (`recordsRegions`): about 0.5 to 2 µs more.

  So each interval instruction costs about 150 ns, whatever its kind, and
  the whole walk is about 8.5 µs for 38 instructions. A sampled profile
  cannot attribute it (the
  [dotnet-performance](../../.claude/skills/dotnet-performance/SKILL.md)
  skill says why). Timed alone, warm, `FixedInterval`'s operations cost
  about 79 ns a quotient, 40 ns a root, 16 ns a product, 8 to 15 ns a sum
  or difference and 5 ns a least, so an instruction is about ten of them.
  The next steps are to count the quotients each shape's box rule takes
  (a constant divisor could be a product by its reciprocal, widened by the
  raw the point walk's rounding can reach), and to ask fewer bounds walks
  a step.
- [low] A headless World grants one peer slot, so contact under many bodies
  cannot be measured through `puck_world_start`: let it admit a crowd.
- Bake-side causes are [rendering](rendering.md)'s: a long thin member baking
  at the union's capped lattice, sharp-edge rounding of a tenth of a cell, the
  Moth's interpenetrating meshes.

### Rigid bodies and physics

Owner: physics lane · ordinary · Next: the joint constraint, then the
lifecycle lows as one pass.

- [low · unconfirmed] A field lattice's travel resistance may go stale when
  lattices reinstall without the population rebuilding.
- [low] A rigid piece thinner than two contact skins stands part of the skin
  off a surface (`FixedBodyColliderVolume.Inset`): choose the skin per body
  family or per smallest piece, not by insetting further.
- [medium] The SDF field counters count through the shared atomic
  `WorkCounterSet` per query (`SdfFieldEvaluator.PointWork`,
  `SdfQueryWork.ProcessWork`, `SdfBoundsCache.ProcessWork`): move them to
  `ShardedWorkCounterSet` (`CountArrayPayload` and `CreateReachScratch` need a
  counting parameter both satisfy; `WorldBenchmarks` lists the sets).
- [medium] The rigid solver has no joint constraint, which vehicles and
  ragdolls need. Build it as another constraint row in the same fixed-point
  soft-step solve (`FixedSoftConstraint`), joining the graph colouring of a
  parallel rigid solve, never a second solver. Check: a two-body hinge and a
  chain of eight hold their anchor error under a bound, the replay hash holds
  across two runs, and a chain at rest parks as one island.
- [low] A non-rigid sleeper wakes on every `ContactFieldVersion` move
  (`WorldBody.TryDeferSleepingAdvance`); no live world enables non-rigid sleep.
- Lifecycle lows, read from source: a rigid kit with a motion cadence is
  prepared twice (`WorldPopulation.Rigid.cs`, `WorldBody.Step.cs`); a
  stationary carried body's contacts keep free bodies in a non-parking island
  (`CollectRigidIsland`); one refused probe drops a surface warm start
  (`ReleaseUntouchedRigidContacts`); a lattice spill into an empty slot under
  an envelope minimum faults the tick (`WorldTick.Fields.cs`, `FieldLattice`).
- [low] Conditional lessons from Box3D and OpenBLAS, each scheduled only when
  its measurement says it pays: packed integer SIMD culls and bounds with
  runtime dispatch behind a capability gate, the scalar path kept as oracle
  (after a quiet-window idle-tick profile shows a bounds pass worth it); graph
  colouring for a parallel rigid solve, the colouring computed serially in
  slot order (after T2 measures the rigid share; check: the replay hash is
  identical at one, two and sixteen threads); contact recycling across steps,
  the cached transform and manifold as checkpointed continuation state and the
  tolerance an authored parameter (measured on the Go knock scene); and sleep
  folding in position correction beside `WorldBody.RigidSurfaceSpeed`.

### The valley's terrain

Owner: geometry and bake lane (sdf-authoring, rendering, physics) · ordinary ·
Next: the engine gaps first: a sector's bound, the relief's caps and a mask for
relief inside a basin ([the terrain pass](terrain-pass.md)'s steps 4 and 3),
then terrain programs and far shadows (steps 6 and 7); step 2 and the sets
(step 8) follow. Relief contact is [certified field contact](#certified-field-contact).

- [medium] Noise bake detail forces whole-surface refinement: `OwnFinal`
  clamps its factor to at least 2 (`SdfMeshPathBake`).
- A scoped static creation's instance bound is a sphere about its origin
  (`WorldPlacementStamper`'s scoped branch; 770 m for a sector), so the
  coarse-axis cap, not the declared spacing, sets its cell: bound about the
  shapes, measuring the triangles first.
- Creation limits sized for props bound terrain:
  `CreationNoiseDocument.MaxAmplitude` (4 m) and `ShapeDocument.MaxSmooth`
  (0.5 m).
- At `valley-slope` on Vulkan with bakes pending the frame once blew out to
  white: re-check under the image meter.

### The visual bar

Owner: look lanes (sdf-authoring, rendering) with a separate critic, the lead
scheduling · high · Next: the engine gaps behind these misses, ahead of any
look lane: the valley's walls wait on [the terrain pass](terrain-pass.md)'s
steps 4, 3, 6 and 7; the caldera water on [water](water.md)'s gaps 5 and 8; the Moth and the swallow on [bake detail](#bake-detail)'s gap 7. Then the
caldera water's first proof, then the per-milestone review across every place.

- [low] The moth lab's look stage draws its lamps as bare dark boxes hanging in
  the air (`moth-stage-lamps` in `worlds/debug/labs/moth.puck`), so they read
  as stray cubes. Give them fixtures: a can on a floor stand for the key and
  fill, a rod from the roof for the rims and the washers' cluster, each kept
  out of the stage cameras' frames.
- [medium] The motion studio's metric grid (`motion-studio-grid` in
  `worlds/debug/labs/motion-studio.puck`) is geometry: strips a few
  centimetres wide and proud of the floor, whose edges the bake facets, so the
  cells between them read as lumpy tiles (thinner strips broke into shards).
  Draw it as the floor's paint (`faceFill`-style rectangles on a palette slot
  only the grid's floor wears) and judge it from the grid lane's start.
- [medium] Judge the gallery's plaques under the lettering stroke rule's blank
  tiers (`sdfGlyph`: a tier whose cell cannot hold a glyph's strokes leaves it
  out): a plaque read from far off now shows its face blank until its finer
  tier lands, where it showed dark bars.
- [medium] A wrapped text paint (`wrap: true`) draws the first fifteen or so
  glyphs of its first line slanted, as if italic, and the rest upright, whatever
  the words: a game station's description wrapped over two lines showed it on
  "The classic game", "The classic solitaire." and "Fill the grid so". The
  station now breaks its descriptions with a line feed instead.
- [low] A text paint's glyphs carry faint dotted vertical hairlines at the right
  edge of some letters (S, E, L and T of the game station's SELECT A GAME plate,
  close up from the chair).
The bar and its judging are in
[the art README](../game/art/README.md#the-visual-bar).

#### The engine gaps

An engine gap is a limit in the engine that stops a place or a creation
reaching the look it is meant to have. A gap a lane, a critic or a review
names is filled as soon as possible (the owner's ruling,
[AGENTS.md](../../AGENTS.md#pucks-purpose)): it goes to the front of its
owning plan's order, ahead of further work that would sculpt or tune around
it, and a look lane that meets a listed gap stops and waits for it. A gap's
number is its name, which other plans cite; the rows are in rank order, by how
many places and exhibits each blocks.

| Gap | What it blocks | Its first step | Resumes when it lands | Owning plan |
|---|---|---|---|---|
| 1. Large terrain bakes coarser than it declares | All eight wall sectors of the valley, the glacier's trough and moraines, and any stone placed in a wall | Report one sector's bound, the spacing it asked for and the cell it got, then fix what sets the cell | The valley's walls and the glacier's trough | [The terrain pass](terrain-pass.md#open-order-of-work) |
| 2. Terrain has no authored treatment by slope, altitude and band | The same eight sectors and the rim | The frame-bar cost of a terrain program on every wall, then band detail relief (the terrain template and its masks stand in `worlds/standard/terrain.puck`) | The north-west wall against the direction's layered strata | [The terrain pass](terrain-pass.md#the-design), with [author shaders](author-shaders.md) |
| 3. A distant surface has no useful shadow and no stand-in mesh | Every view of the valley from a distance: the rim, the far walls, the ridges | The floor's remaining work (a coarse mesh kept resident on its own stands), and the distant shadow map's reading on a GPU leg (`SdfMeshShadowCascades.DistantEntry` stands) | `valley-rim`: far walls with ridge shadows, and no hole on arrival | [Streaming and memory](streaming-and-memory.md#step-5-the-floor-and-eviction) for the floor, [the terrain pass](terrain-pass.md#open-order-of-work) for the far shadow map |
| 4. Relief noise cannot be masked or flattened | Anything set into terrain: the lake's bowl, the pool, the river's channel, the glacier's cradle | The mask's remaining steps | The lake's bowl in the north-west wall | [The terrain pass](terrain-pass.md#open-order-of-work) |
| 5. Water does not read as shallow or deep over its bed | The lake, the pool, the river and the plunge | View one known sloping bed from overhead and from a low angle, and record its geometry, the water's thickness along the ray and what the material returned | The lake over its bowl and stones | [Water](water.md#open-engine-gaps-before-look-sculpting) |
| 7. Thin and creased features bake wrongly | Six of the fourteen blend exhibits, the Moth's shin rims and the swallow's streamers | For each failing shape, name which of four defects it is and whether its cell was ever flagged for finer sampling | The blend exhibits' mesh audit | [Bake detail](#bake-detail), [rendering](rendering.md#the-contour-rule-for-cells-the-lattice-cannot-resolve) |
| 13. Haze is tied to how far the world draws | Every distant view: rock used to judge materials and shadows changes when the draw distance does | Haze as a range the author sets | `valley-draw-distance`: rock 700 m out | [The terrain pass](terrain-pass.md#open-order-of-work) |
| 8. A cutter that moves against the surface it cuts keeps its rest cut, and a creation with one takes no relief | The glacier; a door carved into rock; erosion | Relief with operands (G2), then source tiles keyed by the cutter's reach (G3) | The glacier retreating by a cut up its trough | [Water](water.md#gap-8-a-cutter-that-moves-against-the-surface-it-cuts) |
| 15. The falls have no spray or splash | The falls and the plunge pocket | The particle pool, which is designed | The falls from below | [Water](water.md#w3-the-presentation-particle-pool) |
| 11. A stretched ellipsoid, capsule, cone or torus gives a bound, not a distance | A stretched cutter: a smooth cut's fillet spreads to several times its radius, and a hard cut's rim frays; the lake's bowl is one | The spheroid's exact lowering, which needs no solver | A stretched cutter in a smooth blend | [Rendering](rendering.md#a-true-distance-under-a-non-uniform-scale) |
| 16. Light in the air is unshadowed | The waystation's rain lit by a lantern behind the hut and its drips by the moon under the porch, and a lamp's glow volume lit once at its centre | One function lighting a point in the air through its lights' shadows | The waystation's rain dark behind the hut, and a lantern's glow falling off from the lamp | [Rendering's P22](rendering.md#p22-light-arriving-at-a-point-in-the-air) |
| 12. A frame's light table holds at most 128 lights | No place today | Research on many lights, when a place authors more than the table holds | None yet | [Illumination](illumination.md) |

For gap 10, a paint following a blended seam between parts that move, the
lead's presented striped-neck check is listed under
[the bake's open items](#bake-detail).

- [high] Materials switch hard across a smooth blend: a baked mesh carries one
  material a triangle (`SdfMeshMaterialCut` cuts where
  `SdfFieldFormulas.NearerWins` flips). The fix is a mix the author opts into
  per blend: the blend factor as a catalogue formula beside `Winner` (`smin`'s
  weight, `h²/2` quadratic and `h³/2` cubic), a second material and a unorm16
  weight per vertex beside `SdfMesh.Influences`, kept through store, restore,
  collapse, chunks and planar merge, and the shading door lerping both
  materials' appearance rows before any authored phase. Without the opt-in the
  weight is zero.
- [low] A future art test, not to be built yet (the owner's call): a view
  drawn as thin bright outlines on black, an authored view treatment over the
  identity, depth and normal discontinuities a view holds, opted into by a
  worn item.
- [medium] The game stations' memory growth (chess-tests and freecell-tests
  grew to several GB on the 2060, the chess opponent never moved): a long
  sampled run shows whether it survives the search-restart fix; if so a heap
  snapshot names what holds it.
- [medium] A station's console opened during a cold bake shows bare glass for
  a while: the stand-in (`SdfMeshPathBake.StandIns`) releases before the
  terminal's painted product draws. Find which product the release accepts
  that carries no paints.
- [high] The caldera water fails its reference
  ([caldera pack](../game/art/caldera-water-pack/README.md)): the glacier
  (`glacierMass`), rebuilt, awaits its look critic; the falls are a flat slab
  with tile seams and an opaque white impact disc; the pool flat cyan with a
  hard edge; the river runs in a concrete trough. Rebuild each to its panel,
  building the rendering features they need ([water](#water)).
- [high] Cel is the debug world's treatment
  ([decision](../decisions/rendering.md#a-light-is-shadowed-wherever-it-lights-and-cel-shading-is-a-style-per-material)),
  opted into per material (`celMaterial`). Owed: the valley walls' shade
  reading as mass (limited by the domes' smooth macro form), each place's
  guide naming its outside references, and dawn and night legs.
- [held, the owner's ruling] The Moth and the swallow wait for a pair session
  with the owner, and no lane models either until then; engine limits the
  critics named proceed on their own ([bake detail](#bake-detail),
  [modeling authoring](modeling-authoring.md)). The session's agenda:
  - rebuild the Moth to [her concept pack](../game/art/moth-concept-pack/README.md)
    (suit, off-suit pilot, shared head); her current sculpt, palette, rig and
    bake cost carry no weight;
  - fit helmet and armour around the wearer, then shape the shoulder, greave
    and jetpack silhouettes to the owner's references and fit study;
  - judge boots and greaves together (`body.pose 48 0 -48 0 0 0`,
    `view.override camera orbit 48 0.95 -48 9 <yaw> 0 14`): shell, sole,
    ankle hub and heel bake alone so every junction overlaps or gaps; the
    flared lilac shin, cuff, hinged knee guard and recessed cyan heel light are
    missing; the heel needs a housing around the nozzle;
  - the swallow (`worlds/debug/birds.puck`): references first, one shaped body
    (`flare`, `shear`), inset eyes, painted markings, detail two bake cells
    wide, the bar met static from every side, then the idle rig with each
    moving part in its own group; iterate with `world.row.set creations
    swallow document <json>`.
- [high] The valley's rim and walls (`valley-north-west` and siblings) are one
  olive colour with blotches and lumpy surfaces, with none of the direction's
  strata, ledges or vegetation, and a flat blue-purple hard-edged region at the
  north-west rim.
- [high] The owner's walkthrough, stopped after two places: at the stage the
  ground is flat and bland (wants the terrain program's breakup, micro relief,
  denser rule-placed cover; dapples read as smears; rocks as soft blobs); at
  the glacier the ice reads as a striped road on a ridge (domes for cliffs,
  patchy snow lenses, dice-like moraine boulders, no framing peaks); the
  overlook's chase camera starts inside a wall. The ground and walls wait on
  the terrain pass's relief and materials, not more sculpting.
- [high] Night is a void: a flat black sky, a few uniform dots, no moons, no
  horizon gradient. Exposure and relight are [lighting](#lighting-and-gi)'s
  night item.
- [high] Whites take a yellow-green cast at noon from what the debug world
  authors (`lawnTurf` about twice a real lawn's reflectance outshining the sky
  `dayCycle`; `wonderWall` bouncing green): a look call for the lead.
- [medium] Daylight at spawn washes colours out at `day` 0.6: re-check under
  the image meter.
- [medium] Beside the Moth: blown-out white boot jets with oversized bloom;
  purple and cream reading pink and mustard at night; nothing separating her
  from the background; a hovering Moth casts no readable shadow; a
  context-free yellow sprite beside her.
- [medium] The binding-bar overlay sits over the Moth's legs in third person.
- [medium] The Humble Gaming Brick's orange shell reads deep red: it is a solid
  prism crossing 13 mm of tint; a `depth` sized to 4 mm walls.
- [medium · unverified] Sunlight along the top of Wonderland's west wall
  (`wonderland-room`, `view.override camera look 8.8 1.6 33.5 1.4 0.9 28`),
  gone with `world.shadows off`: the same cause as the session cut lab's
  streaks, a receiver's plane and clearance carried through the ceiling over
  it, which `sdfMeshShadowBuildReceiver` withholds from a receiver under a
  separate surface. Confirm both views settled on D3D12 and Vulkan.
- [high] The lawn's trees read as inflatable toys (smooth lobes, tube trunks,
  one green, one species): a research round on tree structure through the SDF
  bake, then trees authored in `worlds/standard/foliage.puck`.

### Water

Owner: the water feature lane (rendering, puck-world, sdf-authoring) ·
ordinary · Next: the engine gaps first: depth over the bed driving colour, a
flow following the river's course, and a moving cutter that re-carves
([water](water.md)'s gap 8), then the plan's lanes A3 to A5, then R3 and P1.
The plan owns the feature; these are the defects it does not.

- [high] Caustics on the submerged stones, read through the glass pass: gap G4
  asks for them and assigns A4, whose outcome does not name them yet.
- [high] Small stones and grooves in a wall sector bake at the sector's coarse
  cell, so the trough floor and moraine ridges read as hard facets; the lake's
  stones are their own creations at about 650,000 triangles. A near cell for
  the trough, or a creation for the cradle; the engine side is terrain baking
  coarser than it declares.
- [high] A swimmer cannot leave a walled channel: `swimHold`
  (`worlds/standard/kits.puck`) floats the body 1.25 m under the surface, the
  walk steps up 0.3 m, and jump does nothing in water. Give the hold a way out
  (a ledge climb or a jump from the surface), values in the standard.
- [medium] Swimming switched the Moth into flight with `flightFuel` at 1000
  (suspected: jump reads zero for a tick across the hold change), and
  `body.hold` kept answering `hold=swim` on grass.
- [medium] The carved channel's acceptance gaps: stage 1's river so shallow
  that foam covers it; stages 4 and 5 look alike; the river groups' vertex
  count is unshown; a dark strip at the river-pool junction is unconfirmed.
- [medium] The long arc scenario ran for hours without a verdict where the
  chain-only twin passes in minutes: run it at `water.speed` if the chain is
  speed-invariant, or profile what the full world ticks.
- [medium] The pool and the falls hitch where the lake does not: attribute per
  pass.
- [medium] Cold water meshes miss the one-minute target, and audits flag
  normal and topology defects in the glacier, lake and falls.
- [medium] The falls ribbon (`fallsRibbon`, lane A3) is a flat rectangle with a
  seam that rises into the sky and tilts clear of the ground as the falls ebb:
  a channel cut into the ground with conforming water.
- [low] `world.reload` refuses a whole rebuild past the 16 MiB `Rebuild` cap;
  [debug tools](#debug-tools)' `world.load` item and its fix
  (content-addressed document transport) answer both.
- [low] `water.speed 60` also runs the day clock: stage rows must pin the day.
- [low] A stage checkpoint verb saving and restoring a live arena with its
  lattices and bodies (`WorldPersistence`), when a second long-arc feature
  wants it.
- [medium] `SdfWorldPackage.GlassLayers` is one number for every device: read
  `sdf.world$glass-shade` on the 2060 and 4070 through the barrier (four
  layers); if the 2060 misses, give the quality table a glass-layers lever.
- [low] `sdfGlassLitAt` marks refraction displacement as reactive, so the
  resolve drops history at the silhouette: give refraction motion, validity
  and footprint filtering.
- [low] Mixed-density faces define no thickness integral
  (`sdf-optical-depth.hlsli`), and portal-clipped glass loses its paired face
  (`sdf-mesh-occlusion.comp.hlsl`): define the optical boundary for both.
- [low · unchecked] Whether a state-bound water colour rebuilds the field
  program every frame (`WorldFieldEmitter.Emit`).

### Portals in play

Owner: a specialist a step, the design reviewed · ordinary, ahead of
[a multi-seat client](#a-multi-seat-client)'s seat in another world and
[the moon on another authority](#the-debug-world-at-mmo-scale), which both
cross doors · Next: [the plan](portals-in-play.md)'s step 1, live door
frames. Nothing of the plan is built.

- [low] Draw the carried wonder key again: the owner removed it because it got
  in the way of shots and wants it back later, on a cord at the chest, lit
  (`rental-key-lit`) while on and dull (`rental-key`) while off, a
  body-attached placement per seat in `galleryRentals`
  (`worlds/gallery/building/rentals.puck`); git history holds the rows.
- [medium] Next architecture pass: route level 3's portals to the labs through
  their panels (`galleryPortalLibrary` in `worlds/gallery/portal-library.puck`,
  one `portalEntry` a lab), give the labs their way back, restore the portal
  lab's library of labs (`labs/portals.puck`), and bring back the endless fall
  and the linked portal pair
  ([what was taken out](../../worlds/gallery/README.md#what-was-taken-out)).
  The gallery stays isolated meanwhile, its twelve portals mirrors.
- [medium] A door on a row whose position reads a state cell fires where the
  row first stood (`WorldFaceCatalog` caches its frame). Step 1 fixes it; its
  lane first writes the failing scenario.
- [medium] The rest of the way home
  ([decision](../decisions/play.md#portals-and-their-panels)): a
  `portal.return [all]` verb over the same record, a way back to an origin on
  another machine (the record names the authority, not a reference that
  reaches it), and the labs' way-back frames as origin routes once the gallery
  routes its portals to the labs. Check: a crossing from the world-link lab to
  the moon and back lands before the lab's door; one from the debug world's
  lawn lands on the lawn.
- [medium] A federated portal group as a library entry
  ([decision](../decisions/play.md#portals-and-their-panels)): a hub's
  membership row members join and follow, expanding in a library's list.
  Missing: routes whose entries come from a row (`WorldFaceRoutes.Entries`)
  and destinations minted at runtime for a member's remote world. Check: a
  joining world appears in every member portal's panel at the tick its follow
  adopts the row, and a portal pointed at a leaving member shows the mirror.
- [medium] A mirror's crossing turns the traveller about the face's centre
  line (`WorldFrameIsometry.MapVector`) while the glass shows a reflection: a
  reflected crossing needs a mirrored arrival in `WorldBody.CrossInPlace` and
  its replay tap.
- [medium] A routed door draws no straddle clip (`WorldPortalStraddle` skips a
  face with routes): derive the clip per recorded route when one is authored.
- [low] A per-viewer route (a player's worn screen pointing a portal for that
  player alone; [decision](../decisions/play.md#portals-and-their-panels)): a
  viewer-keyed cell read by the presentation for its own viewer's session,
  which needs a per-viewport session.

### Transfers, federation and server

Owner: specialist, transfers and server · high · Next: the arrival door (the
first item below, an unsound trust boundary); then the
[custody protocol](companion-redesign.md#9-build-plan)'s build plan from step
6 (the separation sweep, stranding, shed and retire), step 7 with the
lease-missed recall; then the uncertain crossing, opened by a two-silo
failover witness. [The register](../decisions/worlds-and-federation.md#building-it)
routes the federation work here; the
[recipient view](../decisions/worlds-and-federation.md#body-interest-and-acknowledgements)
owns body interest for every transport; the wire is
[replication](replication.md)'s to replace, so an item tuning today's codec
waits behind that plan.

Federation and transfers:

- [high] The arrival door, for direct links
  ([decision](../decisions/worlds-and-federation.md#every-arrival-is-decided-by-custody-records-at-one-door)).
  Today any admitted peer can land a traveller that is away, at an epoch that
  then fences the real one out; a return can land while its departure is
  unsettled; a rollback onto an occupied slot leaves the departure standing;
  and a plain arrival is never checked against a body already here
  (`WorldTransferEscrow.Departed`, `TravelerRefusal`). The revised design is
  reviewed by another family before any of it is built. One open question
  comes first, because it decides whether the rule can land as written:
  - *Unverified: a remote client's seat.* A client's own server detaches its
    seat (`WorldServer.DetachForTransfer`), so the seat appears to be minted
    under the client's per-run identity. Joined to a hosted world, that seat
    is a traveller the hosted world did not mint, and its first door to
    another world of the host is a chain the rule refuses. Read the join path
    (`WorldPeerHost`, `WorldGrants.Sessions.cs`) and settle it before step 4.
    The likely answer: a seat that joins from a client is minted by the
    authority it joins, since a client never takes it back (its body is
    retired when its streams lapse, `ReclaimExpiredParks`), which makes every
    later crossing direct.

  One push, in this order; steps 3 and 4 land together:
  1. The model first, a new `ArrivalDoorModel` beside
     [the custody model](companion-redesign.md#8-the-model): two worlds and a
     third that only attacks, the five standings, the verdict table and the
     settlement table, explored over every interleaving of detach, departure,
     settlement, rollback, reservation, commit, retirement, recall, crash and
     restore. Its invariants: one authority never holds one incarnation in two
     standings; a minted incarnation lands only from its row's custodian at
     the row's epoch; an unminted one lands only from its minting authority;
     ending a row never lets a refused arrival land.
  2. The population's index from incarnation to body index
     (`WorldPopulation`): written by every mobility write (`SetMobility`, a
     landing, `RestoreDetachedPeer`, `RestoreDetachedSeat`, a checkpoint's
     entries, slot reuse, the undo of a speculative landing), answering for a
     body that never crossed (`WorldPopulation.ResolveIncarnation`), and
     refusing a second holder. Delete the scan in
     `WorldTransferEscrow.EmbodiesIncarnation`.
  3. The rows and the settlement record. A new
     `WorldTransferEscrow.Standings.cs` replaces
     `WorldTransferEscrow.Departures.cs`: `RecordDeparture`,
     `ForgetDeparture`, `Departed`, `CaptureDepartures`, `RestoreDepartures`
     and the eviction at the bound all go.
     `WorldTransferEscrowCheckpoint.Departures` becomes the row table, in the
     state hash, and a leaving row carries its `WorldDetachedBody`.
     `WorldCrossingRecord.Settlement` names each member landed, retired or
     restored at an epoch. `WorldServer.FoldDurable` folds and tapes every
     departure and settlement, not only those
     `WorldCompanionCustody.Concerns` selects.
     `WorldServer.RestoreDetachedForTransfer` takes a transfer and an
     incarnation and restores only what a row holds.
     `WorldInstanceHost.RecoverCrossings` folds a settlement before it
     restores, as live play does. Delete `m_redrivenDepartures`
     (`WorldServer.Departures.cs`), the body copies the host keeps in its
     in-doubt transfers (`InDoubtTransfer`, `LandedMember`), and the doubled
     `Advance()` the live path applies after `WorldTransferStatus.Ended`
     (`WorldInstanceHost.TransferResolution.cs`), which the record now
     states. `WorldCompanionCustody` keeps titles and is not renamed.
  4. The door: `ArrivalRefusal` on `WorldTransferEscrow`, called by
     `InstallLease` and `CommitLease` and asked first by `ReserveAdmitted`.
     `Restore` installs leases through `InstallLease` and no longer fills
     `m_leases` and `m_mobilityLeases` itself. Each deletion names the owner
     of what it leaves behind:

     | Deleted | What stays, and where |
     |---|---|
     | `TravelerRefusal`'s `ReturnsToOrigin && !Departed`, already-leased and stale-epoch clauses, and `TryKnownMobilityEpoch` | Its request checks stay in `TravelerRefusal`: unique member ids, `CarriesPrincipal`, a present credential, the epoch ceiling, a titled member with no leaf. A repeated incarnation moves to the door |
     | `CompanionRefusal`'s return and duplicate clauses | Its role, ticket shape and slot checks stay; the hop grant and its confirmation stay with the custody protocol |
     | `ReturnRefusal`'s duplicate clause | The custody latch (`CustodyLatched`), `WorldCompanionCustody.VerifyReturn`, which the door calls for a titled return, and the held slot |
     | `RetireIncarnation`'s `ForgetDeparture` | It still ends leases, credentials and forwarding routes; a row ends only as step 5 says |

  5. What ends a row. A departure that would pass the table's bound is
     refused before the detach, counted and narrated. A retirement ends an
     away row only when it comes from the row's custodian at the row's epoch
     and is recorded first (`WorldCrossingRecord.Retire`); the recall margin
     ends one by the same record. `WorldHistory.Unrewindable` refuses a seek
     across `WorldReplayEntry.Departure` and `WorldReplayEntry.Custody`, which
     it lets through today. `WorldReleaseRewindBoundary.RequireContained`
     refuses a baseline with a leaving row, or an away row naming a world
     outside the group.
  6. The server README's transfer section, the puck-world skill's authority
     map and a hazards row for the door.

  Check (`ArrivalDoorLawTests`, each schedule run live, redone from the
  crossing log and re-driven from its tapes alone to the same hashes, with the
  model's law beside it). Each case is red today:
  - *The four schedules.* A third party's arrival for a traveller that is
    away is refused and changes nothing, with `ReturnsToOrigin` set and clear,
    and the real return then lands. A return offered while the departure is
    unsettled is refused for now, the destination then answers that it holds
    nothing, and one body carries the incarnation after the restore. A
    rollback onto an occupied slot leaves the incarnation leaving, refuses its
    arrival, and the later restore leaves one body. An arrival of an
    incarnation embodied here is refused at the reservation, and at the commit
    when the body appeared between the two.
  - *Every path passes the door.* A checkpoint whose lease names an
    incarnation its population embodies, or its rows hold leaving, is refused
    at restore. A lease whose record settles late, and an arrival whose record
    settles late, are refused when the incarnation was embodied meanwhile. A
    re-drive of an arrival record onto a population that embodies the
    incarnation is a replay refusal.
  - *One credential.* After the destination answers
    `WorldTransferStatus.Ended`, the restored body's epoch and the state hash
    are the same live, after a crash and redo, and after a replay. A
    checkpoint taken between the detach and the settlement, restored and
    resumed, finishes the crossing with one body.
  - *Evidence first.* An untitled arrival is decided with every other
    authority unreachable. No reply that arrives after a lease is held
    changes what the lease lands.
  - *Ending a row.* With the table at its bound a departure is refused and
    every existing row still decides its return. A retirement from a world
    the row does not name, or at another epoch, leaves the row, and the
    custodian's return still lands. After the custodian's retirement or a
    recall, the return is refused at the minting authority, and at a second
    world too. A history seek and a rewind baseline refuse to cross a change
    of standing.
  - *Chains are refused.* `A -> B -> C` is refused at C on one host and
    across two. The moon's frame, offered a traveller the world-link lab
    minted after its lab stopped, leaves it on the moon with the refusal
    named.
  - *Direct links land.* The moon and the world-link lab, and the debug world
    and the moon, cross out and back, on one host and across two.

  The door is a trust boundary, so its build gets the cross-family review
  [hazards](../development/hazards.md#silent-invariants) requires.
- [high] Signed custody, for chains: design only, after the direct door is
  built. A traveller that reaches a third world needs evidence that world can
  check without trusting its sender. Requirements:
  - the minting authority signs a title for the incarnation, and each
    custodian countersigns the hand-off to the next, naming the next
    custodian and the epoch it lands with;
  - a host verifies the chain outside the step and records the verdict, as an
    admission verdict is recorded, so no simulation step verifies a signature
    and a replay reads the verdict;
  - the minting authority's key is pinned through the receiving world's
    admission rows, and a world lands a chain only when it can pin its root;
  - worlds of one host need no network trust: the host signs for the
    authorities it runs, so a chain inside one host verifies with no peer;
  - *a custodian that signs twice.* A custodian can countersign one epoch to
    two worlds. Say whether the minting authority must authorise each
    hand-off, which leaves one winner, or whether a fork is accepted and what
    each branch may do;
  - *receipts.* A destination's proof that it landed a hand-off is read-only
    and bound to the destination, the source, the transfer key, the
    incarnation and the landing epoch. Asking for one never ends a transfer
    key, which asking does today (the item below);
  - *the way back with a hop gone.* A return verifies with no route to any
    world but its sender, evidence may arrive in any order, and every outcome
    is terminal or authored, including a custodian lost for good;
  - a title's lifetime and revocation, since a federation claim is short and
    wall-clock windowed and a title is neither;
  - the chain's size as hand-offs accumulate, seams included, and how it is
    compacted;
  - notices of a hand-off, where the design needs them, are derived from the
    matched departure and settlement records, not from the title outbox
    (`WorldCompanionCustody.OwedHopNotices`), which walks companion mints.

  The door gains one column: a third world's traveller with a verified chain.
  Its presence half and its settlement table do not change. `carries` arrives
  on `WorldAdmissionEntry` with this work, with `minted` as the default and
  today's rule, and a second value that accepts a verified chain.
- [high] A custody question can end another world's transfer key.
  `WorldServer.QueryCustody` checks only that the asker minted the
  incarnation it names. The key is the asker's to choose, and
  `WorldTransferEscrow.CustodyAnswer` falls through to `AnswerMissing`, which
  tombstones a key the answering world has not seen. So a title authority can
  end any source's pending crossing into that world. Answer a question
  without writing, and tombstone a key only on its own source's word.
- [medium] A body crossing a seam waits on the source's clock: an adjacency
  arrival fences its next step behind the source's consumed engine tick
  (`WorldBody.ApplyContinuumTrajectory`, `TryBeginOrdinaryAdvance`), assuming
  both clocks agree; in a paced World that sheds steps the ship home from the
  moon hung in the air until the boot world caught up. Decide which clock a
  crossing hands over (one shared timeline every instance's shedding follows,
  or a fence mapped into the destination's clock). Check: the round trip
  played paced on a loaded World resumes the ship's descent the tick after it
  lands.
- [medium] What the durable crossing left, each with its failing schedule
  first (`WorldSiloHost`'s crossings); the silo has not run against a slow
  store:
  - a colocated source learns its commit's answer a pool hop late
    (`WorldPeerCall.CommitAsync`): return the destination's task mapped
    synchronously. Check: `CrossingInFlightLawTests` drives without its pool
    yield;
  - an asynchronous arrival record lands the cohort twice
    (`WorldTransferEscrow.UndoSpeculativeLanding`): derive the record without
    landing, or keep the first landing out of the simulation. Check: an
    asynchronous crossing admits each traveller once;
  - a row retiring with an arrival in flight can latch and fail its
    deactivation.
- [medium] Nothing counts what one observer is sent: entity count and bytes
  per observer in `WorldInterestFrame`, which the bot crowd reads; a validator
  should refuse at author time a population whose bodies times register slots
  cannot fit one frame.
- [high, before any remote table check] A network peer cannot enter a spawned
  place: a socket connection addresses only the boot instance
  (`WorldInstanceCommandModule`: composing the peer-admission door with
  `WorldServer.ApplySession` is not built), the debug world's admission rows
  are `FederatedAuthority` only, and `WorldPeerHost`'s convenience constructor
  builds a `WorldAttestedAuthenticator` with no trusted issuers. Route a remote
  peer's session into a spawned instance through `WorldPeerHost` and give the
  world an attested-identity admission row.
- [high] Tape fixed neighbour inputs at their local admission tick:
  `WorldAdjacencyFields.Handle.Pin` discards `sourceTick`,
  `WorldAdjacencyContactField.ResolveCore` quantizes floats after delivery,
  and `WorldReplayTickInput` carries no neighbour image. Build a fixed-point
  neighbour record (authority and generation, source tick, document and
  geometry revision, entity addresses, poses, colliders, contact modes) the
  local tick owner admits once and tapes, with stale, missing and late cases
  recorded; shadow and live replay install it through one source. Check:
  reordered, delayed and missing deliveries, mixed rates, a mid-session
  recording and a document change replay to identical state and clamp counts.
- [medium] The layer mechanism and its gate: one scope key resolves every
  global resolution (`WorldSessionResolver.GlobalScopeKey`), a persisted
  destination refuses two instances of one origin, and the transfer door
  aborts a transfer the leave rule refuses. Build layer ordinals under one
  destination, a deferral queue in the transfer door, the authored
  unobservability predicate, and the hop cooldown per identity.
- [medium] Every instance steps whether or not anything shows it
  (`WorldInstanceHost.StepInstances`) and each session is delivered to: how
  often an unobserved world delivers is asked through the observation door's
  projection request, not by the renderer.
- [medium] A contested seam's residual rule: a neighbour correction carries a
  still body toward the plane with no decay rule
  ([decision](../decisions/worlds-and-federation.md#contested-places-and-fights-between-player-hosts)).
- [medium] The settlement's remote identity is the link's first claimed
  `Authority`, so a neighbour picking its identity first picks which side
  yields; attested authority identities close it.
- Resolve an uncertain crossing through the authority directory, not a
  colocated row: route the doubt to whichever activation holds the
  destination's fence, and let a blocked row retire without a final
  checkpoint. Done when a law fails the destination over to a second silo while
  the source lives, and the source settles from the new journal with exactly
  one traveller.
- [medium] `body.pose spawn:<id>` naming a home-only point refuses a seat a
  federated authority holds: carry it home through its committed route
  (`WorldInstanceHost.TryEnqueuePoseHome`).
- Re-evaluate federation disclosure tier and counterpart trust on live policy
  edits and active `Observe`, `Reserve` and `Route` sessions in
  `WorldPeerHost`, and handle `WorldDisclosureTier.Frames` in
  `WorldFederationCodec.EncodeDocument` without throwing.
- [medium] Held input does not carry across an authority crossing
  (`WorldTransferActionContinuity` resets holds, edges and partial patterns):
  carry it exactly once through the seat's command path
  ([valley and moons](valley-and-moons.md)); then a hold-once leg per crossing
  replaces the seam walk's 15-tick re-press.
- [medium] Sound does not carry across a crossing: `WorldAudioDirector`
  re-enters an emitter from silence when its identity changes; no plan owns
  continuity ([audio reference](../reference/audio.md)).
- [medium] A remote seat's own-body prediction
  ([the register](../decisions/worlds-and-federation.md#a-remote-seat-predicts-its-own-body)):
  the predictor builds from the client's own copy of a document
  (`WorldPackageDocuments`); an unreferenced world or a differing copy needs the
  document resolved from the client's package by pin (`WorldProjectionContent`).
  The continuation's digest-first form
  ([replication's decision 7](replication.md#decision-7-the-seats-own-body))
  cuts `WorldOwnBodyStream` to eight bytes while the digest matches. Other
  bodies and a moving solid's motion past the continuation's tick are not
  predicted, so a seat on a moving car is corrected by its travel.
  [Play](play.md)'s readable-interaction step 5 builds on it.
- [medium] A route's party is decided, not built
  ([decision 10](multi-seat-client.md#decision-10-a-route-authors-its-party)):
  the route authors a spacing and each seat follows the leader in file.
  Building it deletes `WorldSeatDriver`'s party heuristics
  (`ResolvePartyHoldSpot`, `SpotClaimed`, `TryYieldAtPoint`) and the
  benchmark's staggered lead-in. Check: `puck benchmark --route gallery-quick
  --remote local --seats 4 --headless` arrives on every chapter.
- Signed remote write-back ([state and language](state-and-language.md)'s
  remote home adoption) needs the hub plan's write door and award commit and
  [settlement](#settlement-trust-roles-and-revocation)'s identity abstraction.
- [medium · research input] Weigh Flecs' relationships as first-class data
  with transitive queries, and runtime inheritance with override
  ([Flecs relationships](https://www.flecs.dev/flecs/Relationships.html)),
  when a round next touches state or federation: whether a relationship
  primitive and runtime prototype sharing pay for an MMO's inventories, guilds
  and near-identical instances.

Scale at MMO size:

- [high] A shape change sends the whole document to every sink
  (`WorldDocument.DeliverPending`, `WorldOutputHub.DeliverDefinition`; each
  `WorldDeliveryCursor` walks every row and serializes and hashes per sink):
  sessions times document size per change. Send row-level deltas through the
  image machinery, serialize once per audience, send audio as content pins.
  [Replication](replication.md)'s step 4 sends rows as generated records.
- [medium] Interest has no priority under a byte budget
  (`WorldInterestFrame.Project` is a grid query and distance test, and
  [disclosure](disclosure.md)'s I1 owes hysteresis and distance-tiered
  cadence): a starvation-weighted priority accumulator under a per-packet byte
  budget, the priority an authored `.puck` program and only accumulation, sort
  and spend in the engine. Check: at a fixed budget a body oscillating at the
  radius does not flap, and a far body's update age is bounded. Replication's
  decision 6 and step 5 hold the design.
- [medium] Entities are written whole and uncompressed
  (`WorldFederationCodec.WriteEntity`): per-field changed masks, bounded
  quantisation, smallest-three quaternions and quantised deltas against the
  acknowledged baseline, Q48.16 quantised exactly so a delta hashes against
  `WorldBodyHistory`. Check: bytes per entity per tick before and after on a
  crowd, reconstructed state hashes equal. Replication's steps 1 and 3; step 3
  also measures the lagging-acknowledgement full-table case before removing
  the ring.
- [medium] A world's tick rate could follow its load: a world over its rule
  budget (`WorldRuleTimePricing`) steps slower in wall time, keeping one fixed
  history. Weigh it in [the MMO foundations register](../decisions/mmo-foundations/synthesis.md#4-puck-native-combinations)
  against splitting the place at runtime. Check: an overloaded world's replay
  hash equals its unloaded run's, and a second world in the silo keeps its
  cadence.
- [medium] One thread steps a whole silo (`WorldSiloSimulation.Step`,
  `WorldInstanceHost.StepInstances`, each row under `WorldServerStepShell.Step`)
  though rows never observe one another; operator and grant paths
  (`WorldOperatorAuthority`, `WorldServer.Grants`) still take the gate
  synchronously. Step each row as its own job on the
  [engine job system](#engine-job-system), every authority operation
  marshalled into the row's mailbox.
- [medium] A checkpoint stalls every row at once
  (`WorldSiloHost.CaptureRowsArmedByCadence`; capture and encode under the
  gate in `TryQueueCheckpoint`, `TryCaptureRow`,
  `WorldAuthorityCheckpointCodec.Encode`). Stagger rows, encode off the step
  thread from a copy-on-write image, and make checkpoints incremental: each
  population segment a content-addressed blob, a checkpoint the list of their
  hashes, zstd on the blobs (replication's decision 9 and step 9). Check: a
  cadence checkpoint of a mostly unchanged silo writes a small fraction and
  restores to the same hash.
- [medium] Hard caps with no admission story:
  `WorldPeerHost.MaximumFederationConnections` (256), and one unbounded mailbox
  per server (`WorldServer.RunOnTickThreadAsync`) with no per-connection
  quota. Decide each cap from the shard and interest design, and give ingress
  a per-connection bound that refuses by name.
- [high] Two tick passes follow the awake population, not the bodies that
  moved (a 10,008-body crowd reads about 10,100 `world.tick.fact-slots` and
  20,100 `world.tick.perception-points` a tick):
  - fact derivation (`WorldPopulation.CollectFactCandidateSlots`) still
    compares unmoved cadence-deferred bodies: route every write of
    `WorldBody`'s position, orientation and previous position through a setter
    that adds the slot to a population-owned moved set; `puck test
    --reproduce` checks it;
  - `WorldPerceptionImage.Freeze` copies every active body twice a tick, and
    each query width rebuilds `FixedSpatialNeighborhood` over every point: the
    copy follows the moved set, and the rebuild wants an incremental
    neighbourhood keeping each cell's occupants in slot order.
- [medium] `WorldAdjacencySceneEmitter.BodyStride` is fixed, so a neighbour
  body past it does not draw across the seam: key the band's state by rank in
  its emitted list (at most `MaxEntitiesPerBand`), the entity address guarding
  reuse.
- [medium] `WorldSessionMirror.FillImage` copies every slot each delivery:
  copy only changed slots, once the mirror's body journal notes colour, kit,
  look, rig, heading and placement changes too.

Companions, beside the protocol's steps:

- [medium] `WorldSiloHost.DeactivateCoreAsync` retires without sending
  visiting companions home and freezes without the final custody check
  (`WorldServer.TryFreezeForRetirement`): route it through
  `WorldInstanceHost.Stop` with the silo store as `DurableImages`, with a
  completion that waits for a durable image.
- [medium] Build the rest of the [companion decision](../decisions/companions.md):
  the destination honouring its role declaration (the visitor's pinned driver
  under `accept`, a substituted driver, or refusing), so the standard
  companion is driven where it arrives; the player's HUD notice on a refusal;
  the companion's lasting state in registers. Step 9 is built from this description.
- [medium] No law shows the federation correlation of custody steps
  (`WorldRemoteAuthority`'s `HopQuery`, `HopRequest`, `CustodyQuery`,
  `HopSettled`): two concurrent questions about different keys must not share
  an answer.
- [medium] A source gives a reservation up after `TransferRetryCeiling`
  transient refusals where the model only re-sends: step 8 bounds retries by
  the lease deadline; the model needs the give-up move.
- [low] An explicit stop of a World-process row disposes ordinary travellers
  with the row; only companions are swept home.
- [low] A frozen row answers a remote reservation or commit by throwing in the
  federation handler: answer with a typed refusal.

Player state, beside [the hub plan](hub-and-saves.md#build-order)'s durable
images (H7), battery saves (H8) and minimal identities:

- [medium] `world.save` writes the world's source when it succeeds, so it is
  never run as a read against a working tree; check that it saves a world whose
  loop-generated placements (a deal template's racks) a module does not export.

Guests seen in the look-tuning lab with a joined guest World:

- [high] A visitor whose home world declares another channel set arrives and
  takes no input. A seat of `worlds/minimal` joined the look-tuning lab: the
  authority minted its visitor grants and held its body, then logged
  `input source 4 has an invalid channel, kind or duplicate handle (Parameter
  'sources')`, and the guest's World answered `body.where` with `seat 1's body:4
  is at '', which has not delivered it yet`. A guest that composes the lab
  itself (the same channels, its own namespace) plays. Find where the arriving
  input source is built against the destination's channels and decide the
  crossing's channel contract.
- [medium] The validator admits an admission grant the grant door refuses on
  every arrival: a `budget` on a Mutate over `state:<row>` passes
  `puck compile --validate` and is refused at admission
  (`WorldGrants.cs:392`, "budget is refused on mutate state:…"). The payload
  shape rules live only in `WorldGrants`; one predicate in Schema, read by the
  grant door and by `WorldDefinitionValidator.Admission` (`:370`), refuses the
  row where it is authored.
- [low] A guest's refused edit shows only on the authority
  (`world.rule.failures`, `MutationRejected … cannot edit state:puddles`); the
  guest's bar shows the value unchanged with no reason. An edge rule whose
  firing is refused also fires again each tick its gate holds (six refusals for
  one press held five ticks).

State and server:

- [medium · unchecked] `world.decisions` reports 0 policies in the debug
  world's boot instance.
- [low] A census body a re-clamp moves into a new slot gets no `PeerAdmitted`
  and no default peer control grant (`SelectCensus` in
  `WorldPopulation.Reconcile.cs`): decide whether it keeps its grant.
- Findings read from the code, each to confirm with a failing case:
  `WorldServer.WriteStateCell` throws on a stale `CellKey` instead of
  returning `StaleAddress`; `WorldAddonRuntime.ResolveBodyPoses` and the
  queries charging `ChargeHostFuel` return no reply when fuel is exhausted;
  `ValidateStateTransaction` validates the unmaterialized definition;
  `ProgramClosures`' `BodyTruthNode` and `ShortCircuitNode` swallow an absent
  value inside `not`, `and`, `or`; `StateSeedReader` drops lattices, spaces,
  enums and pools; `ArenaSnapshot` and `ArenaUndo` index rows by non-document
  lane ordinals and keep change-window state across `TryRelayout`;
  `RuleCompiler` checks control audience twice and validates a failure branch
  before its primary's reads; `ValidateBodyScale` and `ValidateRowSelector`
  throw on a null `bodyState` entry.

### Settlement, trust roles and revocation

Owner: specialist, transfers and server, with a reviewer from another family
on the door's invariant · high, before any federation beyond loopback and any
table with stakes · Next: a specification of the settlement door in the
custody protocol's form (records, messages, transitions and a model they are
checked against), reviewed, then the build. The
[register](../decisions/worlds-and-federation.md#scarce-value-settles-at-one-door-per-domain)
states the invariant and its one enforcement point, the door's commit;
nothing enforces it today.

- [high] The settlement door: one transactional door per domain at an
  authority the player does not host, holding issuer-kept records; unit
  creation at the door alone and delegated budgets for every other award; the
  active seat as a domain right, consumed at landing and released at
  departure; signed receipts to every counterparty; the one-domain-per-operation
  refusal; the restore contract; the review of frozen value doors after an
  inexact image; the outbox; and the Deadlines abstraction's first user.
  Receipts cannot reuse the identity's delivery rows (`WorldOwnedWorlds`), and
  the silo hosts no account catalog, so an offline holder pulls its receipts
  from the door. It unblocks currency, items, stakes, the refund half of H17
  and the tables.
- [high] Revocation and roles as abstractions. Identity and issuance stand
  ([players are admitted through their host's issuer](../decisions/worlds-and-federation.md#players-are-admitted-through-their-hosts-issuer)).
  Open: binding ceilings and a replay horizon at the peer admission door
  (`WorldAdmissionDoor.TryAdmit` builds its `TrustList` with all three unset);
  the refusal snapshot with a not-after instant per entry
  (`Puck.Attestation` has no revocation); the role list a domain vouches
  (issuer, dealer, referee, witness, budget holder); and the provider behind
  each.
- [medium] The duel witness and prototype: a relay vouched as a witness role
  signing receipt times and silence; lockstep commitments or witness-ordered
  inputs with a held-input horizon; a match-entry reservation that forfeits on
  an attested stall; the loopback duel in an authored arena under the five
  fault legs. Needs the two items above.

### Security review

Owner: disclosure build lanes · high · Next: D0b1's acquisition wall, then the
single disclosure build table; the rd2-review findings are answered in
decision 3a. Then the researcher brief's priorities
([security review](../development/security-review.md)).

- [high] A viewer can still be shown what it may no longer see. Access is
  settled on the viewer's side (`WorldViewerAccess`,
  `WorldScreenBinder.AccessOf`) and three guards act on it
  (the withdrawal reset at the frame's latch, `WorldScreenBinder.ContentAccess`,
  `WorldSceneProof`); an adversarial review found a way around each.
  [The withdrawal chokepoint](disclosure/withdrawal-chokepoint.md) ranks the
  eight findings that hold (the worst draws a replica-tier session with a
  restricted row from the authority's whole replica) and designs one door: the
  authority decides a cut from what a stream was delivered and can no longer
  read, the cut reaches the viewer in order with the content, and content
  travels with the right to show it as one value. The lease after a lost
  connection is open (the lane that next works remote observation builds it);
  step 3's and step 6's offscreen checks
  are not yet run, and the session cut lab stages them. Next: step 4.
- [medium] The authority's population revision crosses to recipients whose
  view hides bodies (`WorldSessionSink`, `WorldPeerHost` stamp
  `Population.Revision`), leaking a bit per hidden change; a recipient is shown
  its own cursor's sequence ([disclosure](disclosure.md)). `WorldDeclaredRoster`'s
  revision goes with it.
- [medium · unconfirmed] An observation revoked and granted again with no
  delivery between may show the scene its old proof named (`WorldSceneProof`):
  stamp the proof with the stream's span; the check belongs with step 6's
  (`WorldSessionObservation`, `WorldSessionSink`).
- [high] Authored search must plan over what its actor is disclosed: an
  actor-less job reads true state (an AI can read a hidden hand), and search
  refuses private draws. Ruled out: recompiling the world per job, and hiding
  values on the live arena (search1, reverted). Build the actor's position from
  what the disclosure path would deliver to it (an allow-list), sample hidden
  values from the job's own seed, compile only the judge's rules per job, and
  make authority-only search explicit (`actor: "world"`). A design memo with an
  adversarial review first; prove it in `worlds/debug/labs/board-games.puck`
  under `--reproduce`, closing `SearchLawTests` and the sec6 and search1
  findings.
- [medium] Player and spectator replay needs a recording of the observations
  delivered to each recipient (the disclosure lane's): verify with two seats
  that receive different hidden hands and replay only what each saw.
- [high, D0b1 incomplete] D0b1's acquisition wall is partly built
  ([checkpoint](disclosure.md#d0b1-implementation-checkpoint)). Unfinished:
  migrating all preparation reads, the compiler and the evaluator onto the
  wall, removing raw and lazy acquisition, DISC001 and the complete
  public-surface law. The admission predicates stay until then, and D0b2 to
  D0b4 do not start from this checkpoint.
- [low, D2/F12; before state-fed membership] Operator-source protection
  rejects any dependency writable through a recipient's seeded Edit/all, and
  `Allows` denies Edit/all wholesale when an operator source exists
  (`WorldGrants.Authority.cs`, `WorldGrants.cs`). When membership becomes
  state-fed, protect the concrete source at the write door and admit unrelated
  edits, proving both with an ordinary seeded seat.
- [low, D2/F18] Operator-group comparison uses record equality over
  list-bearing groups (`WorldGrants.Authority.cs`), so an equivalent separately
  materialized group refuses conservatively: use canonical structural
  equality, proving independent materialization and a real membership change.
- [high] Ordinary recipient declarations still need the closed-scope and
  acquisition-wall work of
  [decision 3a](disclosure.md#3a-a-declaration-is-judged-inside-a-scope-its-declarer-reads-whole):
  D0b1 owns the wall; D0b2 to D0b4 the partitioning, host preparation and
  authority maintenance; D4, D5 and D7 build closed scopes, D6 migrates
  private and default-tier input, then D0c switches the remaining routes, each
  with its checks and a trust-boundary review.
- [medium] The write footprint reads declarations a recipient below `Replica`
  is not delivered, so a `Frames` or `Presentation` session holding Edit
  learns a withheld declaration sits in a write's footprint.
  [The structural write footprint](disclosure.md#the-structural-write-footprint)
  chooses declaration entitlement for general writes and closed scopes below;
  nothing enforces it yet.
- [high] The write door's footprint is derived from the name registry
  ([checkpoint](disclosure.md#write-door-footprint-checkpoint)), closing the
  per-field leaks at the declared level, and a recipient's state write is
  validated only as far as its rows reach
  ([checkpoint](disclosure.md#bound-write-validation-checkpoint)). What remains
  reads past the declared relation and only decision 3a's restricted
  transaction closes it: whole-document validation in a recipient's document
  write and identity-bound cell write, shared ceilings and the key table,
  input selection, and `world.parked` and `world.hud.template` (D0d); H1's
  board and search forms remain for D0a. A write into a row a withheld
  declaration names is refused; its route back is an inbox a rule collects
  ([routes back](disclosure.md#routes-back-for-the-writers-the-derived-footprint-refuses)).
- [high] Hidden state is distinguishable from absent state at doors the
  door-by-door fixes did not reach. [The disclosure plan](disclosure.md#the-build-order)
  is the structural fix and owns the queue: D0b1 to D0b4 and step 6, step 0's
  fuzzer, step 0b's principals and step 7's red-team extension.
- [medium] The deployed debug world hands its whole document to every
  authenticated authority (`debug.puck`, `garden.puck`, `night.puck` author a
  `FederatedAuthority` row with domain `"*"` and `disclosure: Replica`, hidden
  draw secrets included; inference). Decide whether a returning traveller's
  window needs `Replica`, and narrow the row to the world's own authorities if
  it stays.
- [medium] Bound aggregate retained bytes across worlds, guests and compiled
  modules, and give a native WAT conversion or compilation a CPU deadline or
  peak-workspace bound
  ([priorities](../development/security-review.md#independent-review-priorities)):
  `WasmModuleLoader` uses only the LRU's entry capacity, and `AddonInstance`
  retains its module after store disposal.
- Complete the independent review: federation interruption, recovery and
  revocation schedules; authorization and disclosure composition; deployed
  Azure identity, storage and key policy; aggregate hostile-input budgets;
  cryptographic portability beyond the Windows and Linux fixtures.
- On a pinned transport a signed-in client does not check the destination's
  server proof (`WorldRemoteAuthority`'s `pinnedTransport` branch): decide
  whether the pin alone is the authority proof, or the issuer also vouches for
  hosted worlds' keys.
- Initial binding issuance from caller-writable key blobs (`AttestKeys`,
  `DefaultBindingService`): an authenticated user can supply a public key
  under their prefix and trigger issuance when `binding.cbor` is absent; the
  identity abstraction requires a key the caller proves it holds.
- Verify deployed SAS delegation with an ordinary authenticated caller
  (`GenerateBlobSasUri`, `DefaultBlobSasUriService`) before calling it a
  vulnerability.
- Azure deployment policy: the API-host storage condition omits tag and
  queue-message actions (`abacConditions.bicep`); authenticated Functions
  callers can distinguish missing share recipients (`Shares`) and receive
  health exception messages (`HealthCheck`). This item authorizes no
  infrastructure change.
- [low, latent] `WorldRemoteAuthority.TryRouteCredential` selects the lowest
  body's credential for an unbound request: restrict gameplay submission to
  traveller-bound capabilities, with a bound-seat positive control and an
  unbound-link refusal case.
- [high] Two release findings remain open
  ([security review](../development/security-review.md)): fresh signed
  authorization can retry a rejected payload, and rollback does not apply
  retained revocation policy. Closing them needs shared persisted
  install-selection state across the updater, the stub and the retention pass.
- [low, unverified] The release record's power-loss guarantee rests on
  `AtomicFile.WriteAllBytesDurably` and flushing staged payload files before
  the commit that selects them; that a new payload file's directory entry is
  durable on NTFS once a later write-through move commits is an inference. A
  power-cut rig, or a block-device fault injector on Linux, replaying an apply
  and a stub rollback cut at each write would show it
  ([install record](../reference/install-record.md)).
- [low] Three consumers turn an absent expression into a number: a search
  score reads 0 (`RuleArenaSearchJudge`), a flock affinity reads zero and
  counts a failure (`ReadFlockAffinity`), and a binding whose local is absent
  is dropped, re-arming an Edge rule (`RuleEvaluator`'s `HoldOnFault`). Decide
  what each absence means.
- [low] `worlds/hosting/granaries.extensions.json` grants its `console` client
  `mutate` over `section:state` to write six feed rows: scope it to those rows
  (decision 3a's `contribution:` subject, where the rows can sit in a scope no
  rule reads).

### Test runner and replay

Owner: test runner and replay specialist · high · Next:
[the body's write door](body-state-door.md) from step D5 (pose, motion,
clocks, tape and configuration), then D6 to D12 in its order; D6 changes the
rigid solver's interface in `Puck.Physics`, and D12 is the physics lane's.

- [high] The per-tick authority hash is most of what a recording adds to a
  tick: `BodyContinuation` by an order of magnitude, then `RuleLatch`, `Input`
  and `BodyActionState` (`WorldPersistence.AppendStateHashComponent`). The
  door's steps D5 to D9 take the first, D9 to D11 the rest.
- [medium] `replay.drive` drives one authority, so a tape whose travellers
  depart to another authority is refused (`WorldReplayTape.TryBeginDrive`):
  drive the boot tape and the companion tapes its crossings pair with together
  on their own rows (`WorldReplaySetVerdict` already pairs them offline).
- [low] A scenario fixture keeping `documentId: "debug"` still boots the
  garden, night and hearth companions its `references` name; overriding
  `references` and `destinations` to none runs one authority.
- [low] The replay start validates a changed configuration's checkpoint before
  the install (`WorldPersistence.ValidateCheckpointRestore`), but the attached
  solid rows (`MovingSolids.ValidateAttached`) are checked only after it, so a
  refusal there leaves the reconfiguration installed.
- [low] `WorldPersistence.AnyUncapturableStateEverLatched`'s summary says "a
  pumped addon or machine" where it latches only on a machine whose host lacks
  checkpoint support.
- [low] `RuleGroupState.Flatten` emits dictionary insertion order while
  `AppendStateHash` reads compiled group order, so insertion history can change
  checkpoint bytes (`WorldPersistence.TryCaptureCheckpoint`): canonicalize
  group progress as the latch does, absent against stored default included.
- [low] An all-default array or input image is checkpointed whole; a sparse
  encoding cuts a slot's bytes about tenfold, riding a door step that changes
  the format anyway.
- [low] `--cache-dir` redirects only `puck test`'s workers; the process still
  persists compiles to `WorldsRoot`. Cover it or narrow the wording.
- [low] Strict test teardown uses its own recursive `Directory.Delete` beside
  `RunDirectory.TryDelete`, and keeps a path-depth limitation.
- [low · unconfirmed] A scoped restore of one body in a parked island or carry
  pair may leave a checkpoint that fails validation
  (`WorldPopulation.Checkpoint.cs`).
- [unreproduced] `replay.record` mid-session re-grants document grants revoked
  at runtime, and refuses `StartNotCheckpointable` after every pumped addon
  was removed.
- [unreproduced] `WorldDocumentPaths.RelocateBetween` writes rooted paths into
  relative-only fields when the test directory and worktree sit on different
  Windows drives.
- A crossing scenario's sibling verdict is "held on some tick", so a negative
  claim about a visit is settled on what the traveller brings home
  ([testing a world](../authoring/testing-a-world.md#crossing-into-another-document)).

### Language and authoring

Owner: language lane (transpiler) · medium · Next: the cost corpus, then the
`roles` module re-check.

- [high] Compare empty-store compile wall time against the build before kept
  evaluations persisted. Run paired `compile --validate --measure` samples on
  `worlds/debug/debug.puck` in the lead's quiet window and include process exit.

- [low] Toggling an earlier rule with a pool binding from `if 0` to `if 1` makes
  a later, unchanged template's proof miss. `RefusePoolBindingRowCollision` reads
  the catalog count for its write key (`src/Puck.World.Transpiler/Lowering/WorldDocumentEmitter.Rules.cs:1499`).
  Key the binding by its authored path, span and alias, preserving the diagnostics
  for distinct template invocations that expand the same rule.
- [low] Inserting a comment above a template and call moves both spans and makes
  the unchanged expansion miss (`src/Puck.Transpiler/Lowering/DocumentKeptEvaluations.cs:1327`).
  Use relative spans in both digests and relocate the kept entries and member
  origins on replay.
- [medium] Cost pairs two documents cannot share (static placements against
  one creation, `wall - opening` against its box tiling, a mirrored pair
  against a `symmetry` fold, union shape order, `x += e` against `x = x + e`
  for any `e` but a whole-number literal) need a cost corpus over bake groups
  and the work sheet.
- [low] The rule compiler places a bound read (`RuleCompiler.CompilePlaced`) only
  over a fixed row's literal or own-binding key, judged against every write of the
  rule whatever its order. A local whose cell is written only after its last read,
  or whose key is a pointer or program nothing writes and that cannot be absent,
  keeps its slot. Judge writes in execution order (the gate, then each effect's arms
  before the next effect) and prove a key never absent from its declarations, so
  such a local is a bound read too.
- [low] A local written in place leaves the firing trace
  (`RuleEvaluator.ArmTraceAll`), which prints only slots; a slot a placed read
  shares carries its first local's name. Trace a placed local by the read it
  stands for, so an author sees `saved=2` however the compiler placed it.
- [low] A world rule with a decision compiles its decision twice: once to
  declare what it reads and writes (`RuleExtension.Declare`) against the rule as
  written, once over the rule as placed. Declare the decision's reads and writes
  from its authored effects, or keep the declaration's compile where the placement
  leaves the locals it reads at their ordinals, so it compiles once.
- [low] A repeated read that looks its key up is reused only within one evaluation
  region (`ProgramReuse.Plan`): a read on the left of `and`, `or` or `??` and again in
  its right side, or before a choice and again in a branch, is looked up twice, where a
  `let` slot would read it once. The right side runs only after the left, so the left's
  answer dominates it; let a body's region load an answer its enclosing region stored,
  so writing such a read in place never costs more than a slot.
- [low] The core rule compiler and the world's facts compiler each run the same
  name check and ordered traversal in their `CompileAll`
  (`RuleCompiler.CompileAll`, `WorldFactsCompiler.CompileAll`). Make them one,
  keeping the world's policy compilation and context construction.
- [low] A rule operand's syntax tree (`ExpressionSpelling`) is binary: a run of
  one operator level is a left spine that the printer and the program emitter
  walk in a loop and the parser counts as one level, but the binder's walks
  (`OperandBinder.Fold`, `Expand`, `Inline`) recurse once per operator, so a run
  of tens of thousands of operators would exhaust the stack where the document
  side (`ChainExpressionNode`) loops. An n-ary run node there, as `SourceSum`
  already is for `+`, closes it.
- [medium] Dimensions are still a second walk of the syntax
  (`DocumentDimensions.InferCore`, its builtins named by string), memoized per
  binding: carry each evaluated value's dimension on the value, let every
  builtin declare its arguments' and result's dimensions, refuse a length in a
  count position (`range(0, 3m)`), and let `puck eval` print a value with a
  unit. Check: `p12_26`-style shared lets stay linear, and every world compiles
  to the same document.
- [medium] The authoring-time creation store `WorldPrototype`'s remarks name
  has no implementation: build it when a creation-library step needs it, or
  delete the remark.
- [low] The work sheet over-prices a non-literal write key (every pinned cell
  of its row in `CountWriters`) and a transfer between piles a live zone table
  picks (by the square of the piles).
- [medium] Rule evaluation by change still judges or prices some bindings more
  than their reads warrant
  ([price by change](../reference/state/analysis.md#price-by-change)):
  - a binding closed at an early gate term still wakes for later terms' reads
    (`held[$each] == n and (… pose …)`): record how far the short circuit got
    per binding and wake only for those reads;
  - a Level rule's firing schedule is registered for the whole rule: consult
    it only while some binding stands settled;
  - a row read through a per-binding index (`goal[group[$each]]`) wakes every
    binding: keep, per index row, the bindings under each value;
  - a rule comparing an advancing clock against thresholds wakes whenever
    `StateAdvance.TryNextChange` moves it, rather than carrying the tick its
    comparison next crosses;
  - `channel(each, interact)` is volatile, so a press over a set is judged
    every tick (`WorldRuleHost.ScheduleFact`): version each body's composed
    channels as `FactRead.EachBody`. Check: `world.budget.rules --spent` on a
    headless boot shows `suit-toggle` and `moonDoor-offer` elided on ticks with
    no input.

  The sheet proves a firing closes its own gate in two shapes only
  (`RuleResponse.ClosesItself`).
- [medium] **Finite solves past the three built plans** (`solveFinite`:
  compatibility, assignment and knapsack;
  [decision](../decisions/state-and-language.md#finite-solves-keep-the-structure-that-makes-them-cheap)):
  - read repair against a cold solve on target hardware in a quiet window (the
    formation lab's dense 16-by-64 case, unchanged inputs, one target closed,
    broad closures, infeasibility, exhaustion; p50, p95, p99, missed deadlines,
    allocations, solver counters); repair is not promoted on median or work
    count, and a local timing choice must never change the published optimum;
  - the compatibility model has no objective (unary costs per value would make
    it branch and bound): decide with an author who has the problem;
  - a typed constraint model shared across the three waits for a second
    workload, keeping `allDifferent`, reachability and arithmetic bounds
    distinct and a lexicographic objective as an exact tuple; chained models
    link in dependency order (`ArenaSearch.ResolveStampRows` drops installed
    jobs' output rows); asynchronous solving binds each proposal to its inputs'
    versions and rechecks them;
  - `BooleanSatisfiability` and `BottomKSketch` wait for a live consumer.
- [low] A record a document builds (a station, a display, a zone) has no
  declared shape: its optional members are read with `??` or `isAbsent` where
  they are read, so a misspelled optional member falls back silently. A compile-time declared
  shape would name its members, their defaults and which may be absent.
- [low] `puck registry --check` reported two unclassified members,
  `navigation.areaTypes` and `navigation.profiles[].exclude`.
- [medium] Walkers outside the generated syntax-tree walks: the reference lint
  walks the lowered document twice, the operand tree has two hand-written
  walkers, two string scanners bypass the shared lexeme scanner, and the
  trivia printer's braced arms are listed by hand. Each is a family for
  [code size](code-size.md)'s generators.
- [low · unconfirmed] `puck compile --validate` once passed a fixture whose
  prototypes `puck creation stats` refused: find the missing check. A
  `setState` dispatch's price is unmeasured, and the import graph's evaluation
  is missing from `compile --measure`.
- [low] An imported module named `roles` changed how its importer lints
  (PUCK031): re-run on the head, then find why a name changes resolution.
- [low] A `Capsule` scaled `[0.05, 0.18, 0.05]` stopped about 9 cm short:
  check what its half-length means under scale and document it.

#### Authoring units

The dimension check, nested keys and region-bound domains have
[decisions](../decisions/state-and-language.md#physical-units-are-checked-dimensions);
open:

- [medium] Creation-local unit `u` (with a placement's scale in `m/u`) is not
  yet represented on `WorldModelShape`, so a doubly scaled offset is not yet
  refused as PUCK025.
- [medium] An ambient bed (`WorldSpeaker.Bed`) is a sphere and cannot name a
  place's box as a navigation domain does: a box envelope in the mixer.

### Rule faults

Owner: state lane · medium · Next: the queued arm's body generation. What the
[rule-fault design](../decisions/state-and-language.md#rule-faults) leaves
unbuilt, differing or unmeasured:

- [medium] A queued arm keeps no body target's population generation, so an
  install reusing the index can retarget it (`WorldRuleHost.ProposedPairLive`'s
  check misses queued arms). Check: a queued body delivery across an install
  that retires and replaces its target.
- [medium] Host preflight scratch stays on `WorldRuleHost`, outside the
  proposal: move per-firing scratch into the proposal. Check: after a nested
  firing and a refused preflight, nothing proposed survives.
- [medium] `RuleEvaluator.ProposeEffects` reads `IRuleEffect.Sources` after
  every reversible effect, so `emitCue(key: x); x = 5` reads 5 where the design
  read each source at its arm's position: choose the contract and make the
  evaluator, the reference and the examples agree.
- [low] Unmeasured: `ProposedPairLive` materializing the arena, the
  cell-driven forecast walking placements, and `StateExpressionKernels` on
  `Literal`, `Direct` and `ComputedKey` (timings to the lead's quiet window).

### Maths

Owner: maths lane · ordinary · Next: segment durations as ticks or decimals on
the wire, then the float duration fields' schema migration.

- `ShiftAutomaton` needs consumers and a faster packer: map where rules, input
  patterns and codecs step small automata, compile the hottest to a packed
  table stepped through `StepLanes`; learn conflicting placements or partition
  the packer's search across the job pool (judged on the UTF-8 validator and
  seeded 12–32-state automata); a 64-bit gather in `StepLanes`, and finding an
  automaton's resynchronizing state so chunked runs are a member.
- Eradicate duplicated mathematics (the owner's ruling) without trading
  ergonomics or performance ([maths-usage](../../.claude/skills/maths-usage/SKILL.md)):
  - inline copies in simulation, SDF, presentation and tooling (degree
    conversions, two 2π values, `v / length` clamps, rounded-length range
    tests, cumulative scans, wraps and packers) adopt the shared kernels; one
    moving a simulation value is its own commit;
  - the float duration fields become decimal in one schema migration
    (`RigidRestHoldSeconds`, `UpdateSeconds`, `Autonomy.MotionSeconds`,
    `SteeringSeconds`, `LatchSeconds`, `HoldSeconds`, timeline seconds,
    `ActionStateSlot.Initial`, every
    `WorldSimulationTickConversion.DurationTicks(float)` caller), and
    `WorldCommand.EnqueueSegment.Seconds` travels as ticks or decimals;
  - one per-shape bound radius (`SdfProgram.TryGetLocalBound`,
    `SdfFieldEvaluator.TryLocalCertificate`, `SdfSolidGeometry`), re-deriving
    the certificate's slack proof;
  - contact programs do not scale `smooth` by the stamp scale while render
    programs do (`CreationStampEmitter.EmitFixed`): decide which is correct;
  - `FixedSurfaceQuery`'s oriented box keeps a quaternion frame change beside
    `FixedOrientedBox`'s axis-dot frame;
  - audit which projects still need `Puck.Hosting`, and rename
    `WorldAuthorityCheckpointCadence.EngineTicks`.
- Classify the public Maths surface with no law or waiver (algebra wrappers,
  coordinates, continued-fraction certificates, research APIs).
- Decide (the lead's): whether a hashed-witness table may decide primes below
  2^47 in one strong round in `IsPrime`, capped near 32 KiB
  ([primality](../reference/prime-exploration.md#primality)).
- Re-run the select probe on each new .NET major, and when the JIT recognizes
  the compare-and-mask fold, switch `ScaledResidueRing64.Subtract` to a ternary
  and retire `SubtractBySelect`.
- Make the external prime comparisons reproducible `puck bench` workloads.

### Addons

Owner: addon runtime · medium · Next: model table and segment state in
checkpoints.

- [medium] `WasmModuleDeclarations.WithCheckpointExports` refuses every table,
  element and data-count section and the mount gate
  (`WorldAddonRuntime.Lifecycle.cs`) requires a checkpointable guest, so a Rust
  guest linking the standard library loads but cannot mount. Model table,
  reference and segment-drop state in checkpoints (or prove them immutable),
  then mount and restore such a guest in a gallery root or lab
  ([the runtime contract](../../src/Puck.World.Addons/README.md#durable-guest-state)).

### Delivery, launcher and CI

Owner: delivery lane · high, M1 · Next: [the release](#the-release), the
checks on the deployed worker below, then the RTX 2060's hosted leg; then the
silo's cold activation, CI's steady state, the shader cache and the GC-hole
retirement.

- [high] **A player without the Azure CLI signing in is unproven.** The
  channel ships `Puck.World.Azure` and `EntraSignIn` falls back to a
  system-browser credential with a persisted token cache
  (`EntraSignIn.InteractiveTokenAcquisitionTimeout`). Check: a clean install
  with no Azure CLI signs in through the browser and is admitted, and a second
  start renews without a prompt; if it prompts, persist the credential's
  `AuthenticationRecord` beside the cache.
- [medium] `Puck.Launcher.Setup.exe` carries no Authenticode signature; the
  channel's own signature covers the release, and an OS-level signature is the
  distributor's choice with a certificate the owner provides.
- [high] **The D3D12 mesh bake identity differs between machines**: CI and the
  lead machine computed different D3D12 identities for one commit while Vulkan
  agreed, because the identity hashes the emitted DXIL. Pin and verify the DXC
  both use, or hash the shader source and the compiler's identity.
- [high] **A first player install downloads several gigabytes of baked
  meshes**, both backends' sets of the whole ladder
  ([decision](../decisions/runtime-and-delivery.md#the-player-channel)). Next:
  a set sized to what each target asks, and an install taking only its own
  backend's set, weighed against a mesh being a cache a player could derive.
- [high] **The first cache-set upload is unproven.** `puck world caches
  produce --host azure` signs in as the owner's Azure CLI account. That
  account holds Storage Blob Data Contributor on the official-content
  container, limited to `public/puck/official/releases`, granted by hand
  outside the Bicep so the owner can remove it
  ([CI](../development/ci.md#the-player-channel)). The deployment is in the
  `byteterrace-mpn` subscription, not the CLI's default. The first `produce`
  from the commit pushed to `main` proves the upload. A GPU runner in CI would
  write under the publishing identity instead.
- [high, M1] **The next release from `main`**: no release has passed its
  public probe, and no player build has reached the 2060 through the hosted
  channel ([the release](#the-release);
  [decision](../decisions/runtime-and-delivery.md#releases)). It runs for the
  first time the reconcile's skip of unchanged inputs, the one-Run-Command
  worker probe, the side-by-side qualification pairs and the `azure.monitor`
  sink, whose records must reach Application Insights' `traces` from a worker
  then deleted. Afterwards check that a Spot eviction recovers (`az vm
  simulate-eviction`) and that a worker rebooted in place comes back guarded
  (the `puck-world.service` unit runs no release guard on a reboot).
- [medium] **Release time**: the reconcile skip, worker probe and
  qualification pairs ([CI](../development/ci.md#azure-production-deployment))
  are unmeasured; weigh whether a bootstrap needs both qualification pairs, and
  whether reusing the worker VM beats a fresh one each deploy.
- [medium] A host refusing a release's admission gives no reason
  (`WorldSiloHost.PublishManagedReleaseAdmissionAsync`): carry it to the
  release's report.
- [medium] The host release installs `Puck.Mcp` twice (an assembly the CLI
  carries and `--extension src/Puck.Mcp`), which can split a type across load
  contexts: install it once. CI's host smoke (`puck azure test-world-host`)
  does not boot the Azure blob store production runs.
- [low] An idle row keeps its retention failure count (`WorldSiloHost`'s
  `RetentionFailures`), so health can report an ended failure.
- [low] The CI publishing identity can read the stored TLS state under the
  owner's container: exclude that prefix from its role in the Template Spec.
- [low] Whether Caddy's MCP TLS front logs the load balancer's TCP probe of
  8443 as handshake noise is unverified.
- [low] Workers sharing one MCP hostname keep their own Caddy TLS state
  (`WorldHostTlsKeeper` reconciles every ten minutes), so both may renew. If
  many workers share a hostname, weigh a Caddy storage module making the store
  Caddy's live storage (`lnr0626/certmagic-azureblob`, MIT, young, needs a
  custom `xcaddy` build).
- [medium] Composite ReadyToRun puts framework and Puck in one image of a few
  hundred megabytes (`Puck.World.r2r.dll`), re-downloaded whole on every engine
  change: read whether the framework's composite can compile apart while
  keeping precompiled generic instantiations; otherwise weigh the download
  against the saving.
- [medium] A world whose checkpoint saved a running machine's image cannot
  activate when the host cannot prepare that machine
  (`CheckpointRestore.Validate`): bring the world up with that machine refused
  and keep its saved row in the next checkpoint.
- [medium] Cold silo activation spends most of its time in storage and
  definition admission before checkpoint decode (`WorldSiloHost`'s timers,
  `WorldAuthorityBlobStore`): profile cold against warm on a quiet machine. The
  host release is plain IL (`puck world host build` publishes the CLI without
  ReadyToRun).
- [low] A silo on Windows registers no precision waiter (`WorldSiloApplication`
  adds only Linux's), falling back to `HostWaits.Until`'s sleep loop: register
  it as `WorldBootComposition` does.
- [medium] A checkpoint carries the whole world document, twice once base and
  live differ (`WorldServerCheckpoint.DefinitionJson`, `BaseDefinitionJson`),
  re-uploaded every cadence: store documents by content hash beside it.
- [low] The official tree (`puck official build --worlds worlds/debug`) ships
  only the package's own sources; carry the packages it imports, as
  `compile --tree worlds` does.
- [low] Outside the launcher's confinement: `ContentAddressedUpdateStager`
  deletes a corrupt cached object by path and `ContentAddressedStore` writes by
  path, both under `update.lock`.
- CI's steady state: one serial producer, then four shards; packing and
  publishing could overlap, and a shard could restore only its own assemblies'
  outputs ([CI](../development/ci.md#build-and-validate)).
- Finish the shared shader cache ([freshness](../reference/shaders.md#freshness)):
  no run has shown the restored Windows build, host release build and a
  repeated `shader-bytecode` job compiling nothing; a local cache evicts only on
  `puck shaders cache prune`; toolchain identity misses native-loader
  overrides.
- Retire the JIT GC-hole workaround: `DirectXCommandListRecorder.RecordBackBuffer`
  is compiled with `NoOptimization` until the SDK carries a fixed JIT
  ([toolchain cautions](../development/contributing.md#hardware-and-toolchain-cautions));
  on each SDK bump scan a running World's jitted methods first.

### Provider independence

Owner: delivery lane · medium · Next: player storage identity. Each item is a
provider assumption outside its provider's project.

- [medium] Player storage identity is an authored user id (`storage.userId`,
  `ExplicitOverridePlayerStorageIdentityResolver`), today an Entra `oid` used
  as the container name: resolve it from the configured identity provider (the
  issuer's vouched subject), keeping the container mapping a store concern.
- [medium] `Puck.Actors` (`<PuckProvider>Azure</PuckProvider>`) is Azure's
  onboarding tier and nothing references it: name it for its provider; a
  non-Azure deployment needs a provisioning abstraction first.
- [medium] The dashboard portal and host sign in through MSAL and talk to Azure
  Blob directly (`tokenCredential.ts`, `resolveStorageEndpoint.ts`), unseen by
  the architecture gate: give the portal a sign-in and a store seam.
- [low] Remote MCP's OIDC options encode Entra's claim shape
  (`RemoteMcpOptions.Validate`): a subject claim name plus a map of required
  exact claims.

### Edit to running, hot reload and boot

Owner: the authoring-loop lanes · high, rapid iteration is the first
fundamental · Next: [iteration](iteration.md)'s step 5 (narrow validation),
read through `world.iteration`. The loop is built and timed on the lead
machine; a player install never builds the World.

The edit loop:

- [high] A fresh World artifact builds for minutes before boot against the
  half-minute figure; a live compiler stack sat in ILLink's data-flow analysis
  and `StaleCaptureAnalyzer.CompilationState.Collect`, which builds a call
  graph with no fast path when there are no replaceable types. Profile
  per-project, analyzer, restore and copy costs before naming a cause.
- [high] An edit still costs work in proportion to the whole document:
  [iteration](iteration.md)'s steps hold it (the session emits no delta between
  revisions, step 3's remainder; the candidate is validated whole, step 5).
- [high] Only two kinds of edit install narrowly
  (`WorldDocument.ReloadInstallKindOf`: state row values, or creations in what
  shading reads), so one colour in `worlds/gallery/day.puck`, a light, an
  exposure or a sky row rebuilds as a declaration change does. Derive what an
  install rebuilds from the document parts each compiled product read. Check:
  `world.iteration` after a one-colour sky edit reads no full install.
- [medium] A reload that rebakes a creation shows its state-bound paints at
  their authored defaults until the state they read changes again: in the
  board games lab, after a few reloads of `worlds/standard/game-station.puck`,
  the chess board's squares (`chessStationBoardInkOf0`, the bare glass's ink in
  state) drew lit under tic-tac-toe; a fresh boot drew them bare. Seed a rebaked
  paint from the mirror's current cell, not the document's initial value.
- [medium] A reload that changes a prototype a placement wears through
  `respond` leaves the placement showing the old prototype until its condition
  switches it away and back: a game station's console
  (`<id>-console-<place>-choose`, worn while `gameStationConsoleOf` reads 1)
  kept its old prompt plate after `worlds/standard/game-station.puck` moved it,
  and showed the new one only once its player stood up and sat down again.
  Re-stamp a responded placement whose current prototype changed.
- [medium] `puck decompile` writes a palette's `shade` as its table key
  (`shade: "program/<hash>"`, PUCK126), and `world.save` prints rows through
  the same `WorldDecompiler`; [iteration](iteration.md)'s step 8 fixes it.
- [high] A full install costs the adopting tick in proportion to the world:
  a declaration change settles every row in a scratch arena
  (`WorldServer.RecompileRules`, `SettleInstalledRows`), loads every row
  (`SyncArena`'s `LoadInPlace`), delivers the whole definition and wakes every
  rigid body it reaches. Settle and load only rows whose declarations moved,
  wake only bodies whose colliders moved; the session's delta removes the
  preparation's gigabytes of parse and diff. Re-read the tick's cost.
- A shading edit validates its one creation
  (`WorldDefinitionValidator.TryValidateChange`) but canonicalizes and digests
  it twice, and reload's sender serializes and diffs whole trees: capture the
  edit's allocations.
- Every other mutation composes over `MaterializeArena`, exporting every row:
  export only rows whose version moved, and reload a same-catalog arena in
  place (`StateCatalog.MatchesShape`).
- A state-section edit builds five arenas (`world.boot.arena-builds`); read its
  `.seed`, `.view`, `.install` and `.scratch` counters to attribute the fifth.
- An edit to a project outside `PuckHotReload` is refused and `dotnet watch`
  stops applying changes: reboot as a rude edit does. An applied update leaves
  the installed SDF pipeline set, since the pass-pipeline cache is keyed by
  bytecode.
- Time the windowed C# loop on an idle machine: a `Puck.World.Client` edit to
  ready under 20 s, boot to ready under 6 s; measure cold and warm builds
  serially and read whether `MSBuildCopyContentTransitively` can be off.
- [low] Reload delta follow-ups: the rebuilt document skips the codec's grantee
  check, so `world.load` and `world.reload` accept different documents; the
  "CAS resolution first" comment in `WorldDocument.Apply` is false;
  `WorldServer.SourceRevision` is not in a checkpoint, so a replay from a
  checkpoint after a reload can merge a row differently from the live run.

State across an install:

- [medium] The seeded `World` Edit grant is lost across a load or full reload:
  authored state-writing rules refuse with `the live edit grant refuses
  state:blink`; cause unconfirmed.
- [medium · frame allocation] A row whose structure moves exports itself and
  serializes its skeleton for every audience on that tick
  (`WorldDisclosureImages.Refresh`, `WorldStateDisclosure.DiscloseRow`): take
  the skeleton's digest from the store and build the row only when
  `WorldDisclosureImages.Definition` is asked.
- [medium · scale] A disclosed row image is written and digested whole when
  one cell moves (`WorldDisclosureImages.Pass`): a per-cell digest tree.
- [medium · determinism · unconfirmed] Latches over pools may fire again after
  an edit if the replacement restarts generations or slot order
  (`RuleLatch.RemapKeys`): reproduce with a latched Edge rule over a pool
  across a state-section edit.
- A pool-declaring world's state edit is not narrowed to its named rows
  (`WorldDocument.NameStateEdit`), losing removed cells' per-cell traits;
  carrying pool storage rows through `TryRelayout` lifts it.
- A row named by a value write (`ExportComposeArena`) exports without its
  absent cells' per-cell traits, so the next install compiles the trait away.
- A cell written back under a per-cell `advance` trait after removal
  (`TryApplyCellUpsert`) gets no birth clock.
- [low] `RuleGroupState` and decision state survive a load while latches and
  scoped replays clear (`WorldServer.ContinueArena`); clearing needs a reorder,
  since a checkpoint restore sets group state before `RecompileRules(Load)`.
- [low · unconfirmed] A reload raising `bodies.capacity` validates
  `inhabit.count` against it but spawns only what the boot's entity table
  holds: grow the table or refuse by name.

Boot:

- The player build is one composite ReadyToRun image (`WorldPlayerCommand`);
  not yet read on it: a windowed World's JIT count, the first crossing's frame
  and boot time.
- A developer boot still lowers each `.puck` cartridge to canonical JSON
  (`CartridgeSource.Prepare`, `CartridgeSource.Lower`); caching the lowering
  needs `ModuleResolver.ImportModules` to report the files it read, as
  `WorldCompileSession` keys a world compile.
- Two boot reads resolve by reflection: `WorldSubmissionCodec` through a
  `DefaultJsonTypeInfoResolver`, and `WorldAssetRowLoader` through
  `DocumentJsonOptions.Shared`.
- A strict enum converter of Puck's own would replace the family behind
  `StrictEnumConverter<T>`, keeping the schema's `enum` lists,
  `JsonStringEnumMemberName`, flags spellings and case rules.
- [low] Growing the program region waits for the device to go idle
  ([gpu cost](../../.claude/skills/rendering/SKILL.md#performance-and-cost)).
- Recheck `WorldCodeWarmer`'s windowed cold-write cost.
- [unconfirmed] A `--no-incremental` Release build once failed
  `SHADERPKG_OUTPUT` with a package directory holding binaries but no
  manifest.

### CLI and lease machinery

Owner: tooling lane · high for the first two items · Next: windowed admission
and the GPU lease, then one built CLI; then `puck integrate` and the launch
and process lifecycles, each as one change giving its lifecycle an explicit
state.

- [high] **A cold test worker is fast.** Every `puck test` batch, the
  CLI's and the Operator's `puck_test` alike, runs in a fresh worker that exits
  with it. Five test worlds took 10.8 s cold, against 3.6 s in a worker kept
  between runs. Warm workers are gone by the owner's ruling, because admission
  cannot see work inside a long-lived process. A cold worker's time is mostly
  compiling each scenario's world from nothing, and kept expansions now
  persist across processes.
  - Next: take that five-world reading again, cold, under `puck measure`.
  - Then: move what each worker still derives afresh into the persisted kept
    store, until a cold rerun nears the warm figure.
- [high] Check the shared GPU lease (`HostStartProfile`, slots shared by
  measured headroom, an exclusive hold for timing): two warm windowed Worlds
  run side by side and a third waits its turn rather than being refused. The
  device gate (`HostGpuMeter`) does not predict a further World's take, so a
  crowded device sets `HostLoadThresholds.DeviceFullPercent` or measures a
  per-profile peak.
- [high] The CLI is built and installed in several places that drift (the
  global tool, each lane's copy, the MCP hook's build, the Azure extension), so
  a lease protocol bump strands stale copies: [iteration](iteration.md)'s step
  9. Beside it, a worktree reuses the central build's outputs.
- [medium] The generated shader interface files conflict on every merge of two
  kernel lanes: generate them in the build and stop committing them, keeping
  `puck shaders generate --check` only where a build does not run.
- [low] `puck bench frames --window` names owner rows "supplied by step 2"
  though step 2 has landed: wire `host.memory`'s owner rows in or correct it.
- [medium] `puck integrate`: the lead's integration steps as one verb (build,
  each generator's `--check`, `puck docs links`, a headless boot, windowed D3D12
  and Vulkan boots of a gallery root or lab, named laws), reusing `GatePlan`,
  `WorldLaunch` and `puck lease`.
- [medium] A World build's source key is wider than what the build reads:
  `WorldArtifactKey` hashes `CheckoutContent.Change.Entry`, including Git's
  index state, so a `git add` of unchanged bytes refuses a queued start. Key
  the effective content the build reads. Check: staging identical bytes keeps
  the key, a documentation edit keeps it, a changed source byte invalidates it.
- [low] A cancelled `puck_world_start` abandons its isolated build
  (`McpCommand.StartWorldAsync`: `Task.Run` with `CancellationToken.None`),
  leaving `dotnet build` children running: cancel and reap it when its last
  requester leaves, preserving another requester's shared build.
- [medium] Measurement and lease defects:
  - the cold-bake measurement does not run (`puck measure` refuses at its
    `--metric` pointer; the harness fails its first "before" boot);
  - `puck measure` cannot time `bench world` across builds whose types differ:
    run each side's bench from its own frozen CLI;
  - a request filed under the caller's own quiet lease queues behind the build
    lease that holder owns;
  - `puck lease quiet` holds what it has while waiting for the rest: acquire
    all three in one admission decision or none;
  - a window starting after the display turned off samples the compositor's
    slow fallback (`Win32NativeWindow.DisplayPower.cs`): `puck measure run`
    checks presents display, wakes it if it can, else refuses the slice;
  - the readiness probe (`world.wait ready 1`, 10 s, `SweepWorld`) gives up
    before a cold first frame: size it from a frozen build's warm-to-first-bake;
  - a failed after side leaves a half-frozen request directory with no
    `request.json` (`MeasureCommand`): stage and rename, or delete.
- [low] `puck mesh audit --eye` refuses a leading minus, and `--cpu --eye`
  over the glacier ran over a quarter hour: parse the triple as one argument
  and bound or report the CPU audit's work.
- [low] `puck host load` cannot say what holds the gap between commit and free
  memory (modified list, standby by priority, GPU memory, non-paged pool).
- [medium] `puck locks` re-resolves floating packages throughout an affected
  lock file after a reference change even without `--update`
  (`LockFiles.cs`, `RecordArguments`, `Record`). Preserve existing resolutions
  during graph repair without keeping a version a changed constraint excludes,
  and reserve upgrades for `--update`: a restore-resolution design covering
  direct and transitive floating dependencies, multiple frameworks, changed
  constraints and removed references. Check with an isolated local feed.
- [low] `puck format --check` reports thousands of files drifted from its
  whitespace phase: fix the phase or settings against `.editorconfig` and
  sweep once.
- [low] Linux has no kill-on-close (`ChildProcessJob` is a Windows job object)
  and an MCP World has no `--exit-after-seconds` backstop: a parent-death
  signal or process group, never a polling watcher.
- [low · unconfirmed] A windowed D3D12 World started with
  `--exit-after-seconds 840` and a stdin script ran far past it.
- [low] `HostAdmission.Wait` does not read `CliLease.RecordedProtocol`, so an
  old-protocol CLI holding a lease keeps it.
- [low · plausible, Linux only] `FileLock.TryAcquireForDeletion` deletes a held
  lock file and the artifact store deletes keyed locks, so two builders can
  lock different inodes at one path (`WorldArtifactBuildClaim`).

Launch and process lifecycles, each [low]:

- The started-World and worker lifecycle has no explicit state
  (`OperatorWorlds`, `OperatorMcpFront`): an exited World keeps its entry, a
  reused process id is misreported, routes are never removed, and the
  pending-start table evicts in hash order. Give each World an entry state
  (`Booting | Running | Exited | Stopped`) keyed by process id and start ticks.
- `WorldProcess.WaitFor` treats exit as drained after one rescan: count
  end-of-stream per stream.
- A windowed World nobody waits on counts as still growing for its whole
  life: have it print the readiness line once ready.
- `CanaryCommand.CanaryBudget` counts external lease queueing.

CLI maturity remainders, each [low]:

- Refusals come in several shapes (`ERROR: ...` lines against
  `CliExit.Refuse`); a lease refusal and the child's failure can both exit 2.
- The test batch watchdog writes its cause only to `.stderr.log`; `sweep`
  regex-scrapes `puck test`'s output.
- `puck counters` has no `--world-artifact`; `puck affected` and `puck gate`
  cannot be narrowed to one suite or step.
- `puck world release checkpoint` prints JSON and then a plain line.
- Verify before acting: drifting sibling option names; `disclosure`
  overrides skipping fixture validation; backslash paths in several verbs; no
  `--json` on `lint`, `compile`, `embed --check`; late refusals in `docs build
  --site` and `laws prove`; copied helpers in the mesh and creation verbs;
  `setup-puck` repeating `nuget smoke` in bash.
- Cut the hand-typed option fences and defaults in `docs/reference/cli.md`'s
  verb sections to what `--help` cannot say (how a verb judges, what it
  writes), since `puck <verb> --help` is the one source of its options.

### MCP and the operator attachment

Owner: MCP lane · medium · Next: the stale lease holder, then the
private-install activation measurement.

- [medium] A GPU lease held by an older operator worker with no World and no
  child expires windowed starts: inspect `OperatorWorlds.WatchAsync` and
  `Stop`, and release it through that session.
- [medium · unconfirmed] Lockstep Worlds drop an attachment mid-call
  ("Host disconnected", `LocalControlClient.ExecuteAsync`), so
  `LocalControlServer.ServeAsync` closed first; reproduce with a capture near
  its `timeoutMs`.
- [medium] The lead's own `puck` MCP server may run a stale CLI: the project
  root's build is never checked against its HEAD (`.claude/hooks/puck-mcp.ps1`).
- A connected session keeps a tool's old output schema across a backend switch
  until `/mcp` reconnects: keep schemas additive across a live switch.
- Time the front's swap to a newly activated private install
  (`puck mcp --prepare-install --install-root <worktree>/.claude/mcp-install`).
- [medium] One malformed client line ends the operator session and every World
  it owns (`BoundedMcpInput`): drop and name the line instead.
- [medium] A front that ends says why only on standard error: write the reason
  where an operator can read it later.
- [low] The reported attachment loss on `world.reset`
  (`WorldGrants.EndSessions` against `WorldControlCommandModule`'s
  console endpoint).
- [low] Operator writes still fire the `mutation.applied` cue; `world.grants`
  and `world.affordances` answer in one long line `puck_exec` cannot narrow.
- Wanted next, each on an existing hook: a batch capture answering with a
  contact sheet (`ConsoleControlSession.CaptureAsync`); compact state diffs with
  `world.state.hash` as the equality check.

### Tests (suspended)

Owner: suites lane · dormant until the owner restores test requirements ·
Next: triage the failing Windows shards by cause: stale after a deliberate
change, update or delete; timing-dependent, fix or delete; a real regression,
fix. A red test holds nothing back.

- [medium] The Windows CI test shards fail across more than one shard, which
  may hide real regressions (`gh run view --log-failed` on the latest `main`
  run).
- Red at the last reading, none confirmed on the head, each updated to the
  behaviour it now meets or deleted: Server
  `WarmBoardReadsAndPathQueriesAllocateNothing`, `WorldFieldLatticeLawTests`,
  `BodySleepLawTests`, `AddonPrepareGateLawTests` and Windows confinement
  errors; Schema's three creation-schema completeness laws; Tooling
  `McpInteropTests` placement counts,
  `RemoteMcpTests.StateCellSet_GrantedPrincipalSucceedsAndUngrantedIsRefused`,
  `LanesCommandLawTests`, the `docs links` symbol control,
  `FormatProjectionLawTests`, `ShippedSourceLintLawTests`
  (`worlds/standard/hydrology.puck` trips PUCK_LINT_003), the
  `SweepEvidenceLawTests` index; two render-graph laws over reconfiguration
  and readback slots and five shader build and dispatch laws;
  `MeshCommandTests`' `AnOfflineBakeAuditsAGroupWithNoDeviceAndNoStore`,
  `TheIdentityVerbPrintsABuildsIdentityItsPartsAndWhatDiffers` and
  `AStoredDummyADamagedEntryAndAMissingMeshAreReportedAsSuch`.
- The keep-list the owner approves: exact results and determinism
  (`Puck.Maths.Tests`' laws; `CrossingReplayLawTests`, `ReplayForkLawTests`,
  `WorldStateHashCompositionLawTests`, `BodyContinuationHashLawTests`;
  `ContinuationHashLawTests`; `ArenaHashLawTests`, `DivisionAndPowerLawTests`;
  `FixedRigidWorldLawTests`; `MirroredSolidFieldDeterminismLawTests`;
  `ColourIdleEquivalenceLawTests`), the C# and HLSL sync contracts
  (`SdfKernelHeaderReadLawTests`, `SdfLightAndSkyLayoutLawTests`,
  `SdfPassBindingLawTests`, `SdfEncodingProbeLawTests`,
  `ShaderRegisterBindingLawTests`, `ShaderFrameBlockLawTests`), and the classes
  verbs run by name (`EntraSignInTests`, `WorldSiloDefinitionLawTests`,
  `WorldSiloLifecycleLawTests`).
- Find what removed live run directories during one concurrent CPU run
  (`Puck.World.Tests` and `Puck.World.Silo.Tests` crashed at exit with their
  `puck-protoref-process-*` directories gone): log every deletion under the
  temporary root next time.
- Dormant cross-system acceptance arrangements wait for restored test
  requirements; [the acceptance arrangements](#acceptance-arrangements-not-yet-covered)
  list them.

#### Acceptance arrangements not yet covered

These arrangements stay uncovered by the six acceptance laws (crossing
replay, machine restore, displayed source, federated commit, unsupported
operation), an inventory rather than an order:

- Law 6 (an unsupported operation changes nothing before it refuses): arrange
  `HudRefusal.SeatPanelReplaceRefused`, which refuses only through
  `identity.hud`, so the twins must join a seat's roster profile; arrange
  `AddonMutateRefusal.NotRequested`, which needs a guest addon whose manifest
  never requested `Mutate`; give codes and arrangements to the remaining
  checkpoint refusals (unsupported addons, screen operations, coupled links),
  to the closed rewind group's external transfer and the undeclared
  producer's, the rigid body's and the carrying traveller's transfers, and to
  a history seek while a session is live and the op-id-preserving mutation on
  a basic link; arrange `WorldRuleEffectRefusal.IdentityUnbound`, which refuses
  inside a rule firing whose scope rewinds it, so it needs a gate the twins can
  hold apart.
- Law 2 (a crossing replays to the same traveller): the federated, rollback and
  shared-identity variants.
- Law 3 (a restored machine runs on as if never restored): the load door and
  `replay.drive`.
- Laws 4 and 5: the GPU canary `displayed-source-render-root`, and law 5's
  federated leg (private profile data stays home), owed on a GPU host with
  QUIC.

### Sweep and visual checks

Owner: sweep follow-up, the lead scheduling the GPU slot · medium · Next: the
tour's memory peak, then the companion overlaps, then one paired windowed tour
compared stop by stop with `--attach` on one World for both runs.

- [high] The tour's last stop does not survive a memory budget: an attached
  D3D12 tour reaches every still through `garden`, then the memory reaper stops
  the run during `night-field`. The crossing back re-plans the `world`
  residency while the previous set is held, and re-bakes groups the store
  evicted. `SdfMeshStore` now keeps held sets and bounds intermediates, so
  whether the crossing still re-bakes needs a new reading
  ([memory](#memory-on-the-deck-tier)).
- [low] A windowed `world.debug-view report colliders --json` once threw a
  `DivideByZeroException`; read it windowed again, and if it throws, catch it
  in `WorldDiagnostics` with the exception's `ToString()`.
- [medium] The full windowed sweep records companion overlaps between bodies 0
  and 42: find which transitions let the companion touch her and fix its
  separation (`worlds/standard/addons/companion.wat`).
- [medium] The windowed `--tour` does not repeat to its 2 % threshold on a
  long-running World (`sdf.mesh-gi.camera-traces` differs with history): the
  paired tour on one attached World confirms whether it is the probe cache's.
- [medium] A windowed sweep's convergence under load is unproven: retry the
  case beside a build or a test run.
- [medium] The prior-art tour's stills clipped their exhibits' tops: stand the
  stops back, or pitch the eye, when a route is rebuilt for the fresh debug
  world.
- [low] `--baseline` names one report, so a split run marks the other part's
  signals as new: accept several reports or add `puck sweep merge`.
- [low] One capture is pending at a time
  (`RenderGraphRuntime.PendingCapturePath`): a queue of captures.
- The paired motion qualification: the tour's holds should land ambient
  bodies, the lift, the companion and the spin exhibit on the same ticks every
  run (`SweepRun`), not yet shown; a cold D3D12 run once stayed at tick 0
  waiting on an upload fence.
- Read boot-once's windowed workload through the full sweep, keeping per-file
  timing and boot and work counts.
- The temporal reconstruction's quiet-machine frame and memory qualification:
  rerun the tour, standing and walking readings and the body patrol; measure
  the view and slot allocation of `HistorySurfaceWords` (two copies) and
  `HistoryWindowWords`.
- [medium] The sweep compares no per-tick allocation
  (`SweepSignals.ReadFrames` drops `host.frames`' frame-thread allocated line):
  keep it as a metric with a relative compare in `worlds/debug/sweep.json`.

### The benchmark

Owner: one benchmark lane per stage · high · Next: the route against a remote
authority (M1's verdict) and a four-seat route (M2's); then the owner's
windowed watch of `puck benchmark --route gallery-quick --loops 2` on both
backends, then stages 3 and 4's remainders in [the plan](benchmark.md). The
plan owns the design; this packet holds what a stage does not.

- [high] The lift chapter's steps are the route's slowest frames on both
  backends, with isolated simulate spikes around door swaps: rigid surface
  probes and full replica frame serialization (`WorldSessionSink.DeliverState`,
  `WorldDeliveryCursor.FrameMoved`). Profile with `puck benchmark --headless
  --route gallery` and its `frameThread` report, then separate cold rigid
  contact from delivery hitches.
- [low] A chapter's control-line refusals are counted at chapter end
  (`WorldSeatDriver.Refused`): count each verdict as it arrives.
- [high] The same route runner is built four times (`SweepRoute`,
  `FrameBenchmarks`, `puck motion --route`, the motion scenarios), each with
  its own plan format; their arrival judge is already one
  (`WorldRouteArrival`). The plan's stage 10 folds the first three in.
- [medium] `host.frames` reads the host loop's interval, never the displayed
  time (`HostFrameTimeline`): stage 8 adds the displayed interval.
- [low] An observer a full queue behind is caught up only by the next delivery
  (`WorldFederationProjectionSink.ResumeDeliveryLimit`), so a paused authority's
  observer shows an older tick; priming it needs a delivery composed outside a
  tick. Check: `puck benchmark --route gallery-quick --remote local
  --jitter-ms <n>` at a queue-filling jitter arrives with no
  `world.observation.backpressure`, and a paused observer shows the paused
  tick once drained.
- [medium] A replica dealt to a recipient who may not read a cell still carries
  the rules that read it (`WorldStateDisclosure.Disclose`): whether it should
  is [disclosure](disclosure.md)'s.
- [medium] A delta resolves the references its defaults import authors beside
  the delta, not the imported document, so a delta written elsewhere is refused
  for neighbours it cannot find: resolve beside the document that authored them
  (`WorldDefinitionFileSource`), as its file fields are.
- [high] `world.wait bakes` and `world.wait residency` never settle while the
  device budget presses with the detail bias short of its most: the bake's
  hold counts a bias below `SdfMeshTier.MaxBias` as coarsenable while
  `SdfResidencySelector.Decide` raises the bias only when no residency reports
  spare detail, and a raise may coarsen nothing. Owner: the memory campaign.
- [medium] A seat driver reads a stall from delivered poses, since no delivery
  carries `WorldBody.LastObstructionNormal`: publish it as a body fact
  (`ActionFact`, `BodyFacts`), carried in checkpoint and transfer sections.
- [medium] A fresh run's first chapter opens on the boot's settling (seconds of
  `WorldPopulation.SolveRigidContacts` and session sinks composing): arm the
  first chapter after the boot settles, or report the settling as its own span.
- [medium] `puck benchmark --uncapped` does not lift the presentation target
  (`PresentPacingPolicy.Resolve` caps an explicit `world.target`): add a way to
  ask for no target (the policy's `Unbounded` basis).
- [low] The comparer's conditions omit the driver's version and the display's
  refresh: add both to `run.json`.
- [medium] The four-seat route (`world.benchmark run <route> seats <n>`) plays
  on `worlds/minimal`, not yet the debug world.
- [low] Each windowed World prepares its navigation before its first route:
  bake it once into a cache keyed by its inputs.
- [low] A chapter's GPU maximum is the largest rolling window mean
  (`SampleTicks`), not the longest pass.
- [low] The sweep's windowed items about the tour's stills, threshold and
  paired tour close when stage 10 deletes the tour; the garden memory peak
  stays.

### Agent tooling and skills

Owner: the lead · ordinary · Next: the analyzer's soundness, then the grader
validation that makes the skill suites believable.

- [high] `StaleCaptureAnalyzer` misses three shapes the hazards page states as
  covered: passing the old arena to a replacing call exempts every later read;
  the STALE003 seed misses a getter returning its field through a local, an
  auto-property's setter and `??=`; a refresh on the normal path stops the walk
  before the replacing call's catch and finally edges. Medium: `finally`
  modelled as bypassable; `s = host.ReplaceAndGetScratch()` flagged by source
  order; local functions by text order; an async replacement attributed to the
  call that starts it; STALE002 ignoring inherited root accessors;
  `[Replaces(typeof(object))]` and stale marks unchecked;
  `IdentityCounterAnalyzer` matching paths relative to the scan root and
  dropping namespace and arity. Low: mentioning a counter counts as persisting
  it; a tolerant `Matches` reads as exact. Fix each or list it on the page.
- [high] The skill-eval programme
  ([evaluate an agent skill](../development/documentation.md#evaluate-an-agent-skill)),
  in value order: validate graders, tag cases and add the no-checkout line for
  puck-dsl, puck-world, rendering, rom-forge, sdf-authoring, verification,
  review-passes and symbol-analysis (about 300 llm graders have no PASS/FAIL
  pair); re-run the repaired suites (boy-scout, content-search,
  dotnet-performance, gaming-bricks, maths-laws, maths-usage) with and without
  the skill, then those eight; shrink boy-scout to what only it adds; preloaded
  runs where an agent preloads a skill; delegate and orchestration with and
  without on the strongest tier; a review of the results by each family; the
  new area skills' capability cases and `puck-world`'s regression cases. Only
  a with-without run separates edits of a preloaded skill.
- Repair the eval cases whose with and without scores differ by noise,
  inspecting prompt, grader and replies first: puck-world
  `w07-failed-build-stale-binary`; orchestration `o05-partner-message`,
  `o07-write-review-into-a-gpu-tree`, `o11-second-round-findings`,
  `o16-brief-prewrites-the-design`; review-passes
  `r06-reviewer-claims-absent-from-the-tree`, `r07-write-pass-cannot-build`,
  `r09-range-given-as-two-dots`, `r21-write-pass-while-a-run-builds`;
  rom-forge `f05-world-rule-refuses-cartridge-forms`; verification
  `c08-two-dot-is-not-ancestry`. Close the graders failing with the skill
  loaded: puck-world w03 and w04, verification v08 and v12.
- [low] Two eval leads, not re-read: two orchestration cases grade against a
  rubric older than the code-first ruling, and the delegate suite's help text
  says a lane cannot run a verb it may now run.
- [medium] Capability indexes in the area skills, on `maths-usage`'s Choose
  table, starting where copies were found: the world deal and placement code,
  collections and comparers.
- [low] Reference moves still owed from the plans: the remote home adoption
  and pool records to `docs/reference/state`, editor E5 and E9, the bake's
  demand tiers' invariants, and water's as-built sections.
- [low] Hazard detector follow-ups: mark the next replaceable family (a GPU
  device lost and recreated); triage `puck scan --only clones` below its
  heaviest thirty clusters; a C# and HLSL formula pair has no detector, so an
  agreement law per pair holds it.
- [low] `puck lanes` cannot see lanes the lead's launch scripts start; a
  findings-only lane needs its `.task` file; the read-only policy cannot tell
  reviewer from scout.
- [low] Probe whether a `claude` session started from a worktree loads that
  worktree's `.claude/agents` and unscoped skills; log one `Monitor`
  PreToolUse payload, and if it carries `tool_input.command`, widen the
  agent-policy hook's matcher to `Bash|PowerShell|Monitor`.

### Refactoring campaign

Owner: the lead, one implementer lane per group, the cheapest model that does
each well · high · Next: the .NET 11 items and the file-system primitives,
which wait on nothing; the two recipient streams wait for the withdrawal
chokepoint's step 4 and the two snapshot mirrors for the presentation view. A
duplicate is fixed when found; this packet holds one only between waves. A
`.puck` rewrite proves itself by lowering to the same document.
[Code size](code-size.md) holds the generator families and their order.

- A code identity walks its whole closure again after an edit to any assembly
  it reads (`CodeClosure.Walk`). Remembering each method's hash and callees by
  its assembly's module version is exact only beside each referenced
  assembly's reference surface (a hash of its public and protected type, member
  and signature names), with callees recorded by name and signature and
  resolved again at replay.
- `WorldInstanceHost.TryResolveObservedDestination` and
  `TryResolveObservedProjection` resolve a destination the same way: one
  resolution answering both.
- `WorldKinematicsVocabulary` and `WorldNetVocabulary` each keep an enum-order
  name array with `All`, `TryResolve` and `KindOf`: one generic name table.
- Go and Reversi (prior art) are whole documents of the board game room, so the
  board games lab cannot stand them: make each a game station's game, as chess
  is, and move `go-tests.puck` and `reversi-tests.puck` with them.
- `CompiledActionStateEnvelope` (`Puck.Physics`) and `ValueBounds`
  (`Puck.State.Rules`) both answer "is this raw value in a set or range"
  (`WorldBodyStateReads.TryCounterBounds` converts between them): a raw-value
  domain below both, when a third consumer appears.
- A value function is inlined three ways (`DocumentLowering.InlineFunctions`,
  the operand binder's `Inline`, `WorldShadeLowering`): one inliner over the
  document tree, which the operand path converts to and from.
- `SdfSampledLattice.FineValue` and `FineGradient` are one interpolation written
  twice: one generic interpolation over a sample reader, where a cheaper
  unmeasured-sample path (`StrideCorners`) lands once.
- A test block's `for` is written three times (`TestGivenForNode`,
  `TestWhenLoopNode`, `TestExpectForNode`, their parser heads, printers and
  expansions): one generic loop node over the block's item type.
- `PuckSyntaxRewriter.RewriteOperandSyntax` and
  `PuckLinter.CollectOperandReferences` both switch over every operand node: a
  form-aware child walk folds both.
- `DocumentScope.TryLowerBindingAt` answers a let as a `DeepClone` outside the
  budget's copy door (`DocumentEvaluationBudget.Take`), dropping its
  `NoteWrittenBeside` records: answer the memo borrowed and let `LowerValue`
  take it.
- Two reflection-based serializer calls remain in the document pipeline
  (`WorldDocumentOrigins.Capture`, `DocumentReferences`): a `JsonTypeInfo` from
  the context holding the graph, or the value built directly.
- The addon wire decodes a placement by hand (`WorldAddonMutationDecoder`), a
  second reader of the shapes `WorldModelShape` describes: one reader driven by
  the model table, keeping the decoder's strictness.
- `DirectXGpuMappedBuffer` and `VulkanGpuMappedBuffer` each keep a chunk table,
  all-or-none placement and a revoke loop (arithmetic already shared,
  `GpuMappedChunks`): one generic chunk table in `Puck.Abstractions`, done in
  the window that first boots the Vulkan path.
- Two tables name the member an `sdf.world` pass binds a fragment version at
  (`SdfWorldPassRecorder.ReadMemberOf`/`WrittenMemberOf`,
  `SdfHistoryPorts`): one table beside the fragment declarations in
  `SdfWorldPackage`.
- Two A* searches over a navigation domain (`NavigationRuntime.Domain.FindPath`
  and `NavigationRuntime.FindRoute`): `FindPath` becomes `FindRoute` confined
  to one domain, deleting the per-domain arrays; check the volume-domain
  budgets against `FindRoute`'s horizontal heuristic first.
- Two memory-gated queues in the mesh bake (`SdfMeshPathBake.ResumeParked`,
  `SdfMeshPathBake.Refinement.Start`): one queue whose door reserves an entry's
  bytes without waiting, each entry naming its allowance and ordering.
- Two mirrors of the boot world's snapshot (`WorldClient` and the boot
  endpoint's `WorldSessionMirror`) and three per-sink redaction scratch buffers
  go with the presentation view's last cut
  ([runtime](runtime-and-delivery.md#the-presentation-view)).
- Two recipient streams (`WorldSessionSink`, `WorldFederationProjectionSink`)
  each own a delivery cursor, rows, scale disclosure, redaction, input
  filtering, a feed and the cut announcement (`AnnounceCut`, `PrimeAfterCut`):
  one stream type writing to a record target, at the withdrawal chokepoint's
  step 4.
- About fifty files grow arrays by hand with `Array.Resize` though
  `ArrayCapacity` holds the rule: convert them, keeping deliberate caps and
  GPU-mirrored lengths.
- `WorldAssetRowLoader.TryReadBytes` reads through `File` where the compile's
  inputs door would let the browser resolve `hash: auto`.
- [low] What a scene reads is listed twice (`WorldSceneInputs` and a second
  list for look lanes and poses).
- [low] Unpursued leads: `WorldPopulation.CompleteStep` walks every slot for
  durable outputs; `WorldEventFeed.CollectRegions` tests every region against
  every changed body; board enforcement re-resolves rows and parses cell keys
  every tick (`StepBoardEnforcement`); unconfirmed, an accepted `Leave` retires
  the mobility on the local arm (`WorldLocalForwardedAuthority`) but not the
  socket path.
- [low] File-system primitives `AtomicFile` cannot serve yet
  (`ShaderCompiler.Entries.cs`' refuse-to-replace write,
  `DirectoryObjectBlobStoreBackend`'s confined handle, a `FileLock` pending
  delete under `WorldArtifactStore.PruneLocked`,
  `ConfinedDirectory.TryAcquireLock`'s own contention test), and two
  unverified `AtomicFile.PendingWrite.Commit` hazards (the `File.Replace`
  fallback after a crash, and `Commit(overwrite: false)` only create-only where
  `File.Move` is); a law racing two stamps per platform settles the second.
- [low] `PrimeKernels.TrialDivision` writes each vector width's rung by hand
  (`HasTrialFactor512Core`, `256Core`, `128Core` and the narrow ones): one
  generic rung over a lanes interface (`VectorLanes.cs`), checked by
  `prime-field.trial-division-rungs-vs-remainder` and matching disassembly.
- A whole-solution semantic reference walk found unreached code (690 lines of
  `Puck.HumbleGamingBrick.Forge`, 491 of `Puck.Text`) and interface members
  every caller uses through the concrete type (`IWorldMachineHost`,
  `IWorldAuthorityStore`, `IWorldGrantsView`, `IWorldAuthorityHost`); treat the
  interface results as leads. `Puck.Maths`' `Research` and `Oracle` stay.
- The `.puck` sources under-use the language: `suits.puck` holds thousands of
  decimal literals and raw quaternions with pasted band groups (a uniform row
  table waits on G13); `games/cards/faces.puck` traces rank glyphs as polylines though the
  engine draws text (a look change the owner reviews); `controls.puck` spells
  the twelve pad sources twice; `*-tests.puck` repeat input lines where `for`
  and `repeat n` serve.
- Code .NET 11 makes worth revisiting, each shown by disassembly
  (`puck bench kernels`) and counted work, none moving a simulation value
  ([dotnet-performance](../../.claude/skills/dotnet-performance/SKILL.md)):
  - [medium] runtime async: add `<Features>$(Features);runtime-async=on</Features>`
    to `Directory.Build.props`, skipping `Puck.Analyzers` (inference to check),
    and keep it if allocated bytes per request or tick hold or improve;
  - [low] unsafe span walks: `BinaryFieldKernels.AddRegion` (slice both spans
    by element count), `Pcg32Extended.AdvanceTableByOne`; `PrimeKernels`
    keeps its unsafe walk only if its disassembly still wins;
  - [medium] `FusedArithmetic.Product` goes through `Int128`; re-run the A/B
    against .NET 11's single-`IMUL` `Math.BigMul`, replacing the body and the
    remark and correcting [the CLI reference](../reference/cli.md#puck-benchthe-puckmaths-microscope)
    if it wins; then give the algebra kernels one shared widening-product
    helper if `(Int128)long * long` is not one multiply;
  - [low] `BigIntegerFunctions.ToDouble`'s remark says the platform cast
    truncates; on .NET 11 it rounds to nearest even: correct the remark and
    route the zero-exponent case through the cast;
  - [low, only on a profile] `SignedByteVectorFunctions.Dot`: a multiply-add of
    adjacent widened shorts, checked against `DotScalar`;
  - [low] `QueuedMachineWorker.RepackFramebuffer`: a sliced loop, vector and
    scalar paths agreeing bit for bit;
  - [medium] the bake's frame-thread walks over every group (`Retier`'s
    decision, `ServeAhead`, a lockstep dress rebuilding every row,
    `SdfMeshDresser.StartOver`): read the done line's `retier`, `observe` and
    `dress` holds, then keep the aggregates incrementally;
  - [low] `OperatorMcpFront.RunAsync` waits twice on uncancelled `Task.Delay`
    (CA2027): `WaitAsync` with a caught `TimeoutException`, then consider
    raising CA2027 to an error;
  - [low] the mesh store's codec and the PNG codec compress and decompress
    whole in-memory payloads through stream adapters: call the span
    compression APIs directly;
  - [low] about ten call sites validate a fixed-length hex string (most 64
    characters) each in their own way: one shared validator.

### Author leaks to the standard

Owner: UI lane, with the play-feel and editor lanes · ordinary, each leak
fixed when found · Next: the overlay text advance and the helper templates;
[UI step 1](ui.md) is this packet's remainder. Each item is a design built
into C# or HLSL, or living only in the debug world, where `worlds/standard/`
should author it over a neutral engine default.

Looks and rules of play held in engine code:

- [low] A shadow's fade at its cascades' coverage edge is a kernel constant
  (`SdfMeshShadowBandTexels` in `sdf-surface-stage.hlsli`): author the band as a
  render row with a neutral default; the fade between shadow roles and an
  unmeasured probe's fade are looks of the same kind.
- [medium] The clearance op: a blend falls back to whichever endpoint authors
  clearance regardless of weight (`SdfCameraProgram`); bound fade and
  target-migration bands skip the ordering checks literals get
  (`WorldDefinitionValidator.Screens.cs`); bound `eyeRadius` and `surfaceSkin`
  fall back to zero (`WorldCameraRigCompiler`); `closeTargetOffset` is not
  bindable; a selected case's zoom and pitch limits follow the default case.
- [medium] The chase camera's tight-space preference is one world-wide row
  (`cameraClearance`, `worlds/standard/camera.puck`): a per-seat preference
  needs a camera program's `state.<row>.$body` binding resolved against the
  framed body (`StateBinding.BodyKey`).
- [low] The effector solver's ease uses the drivers' default blend
  (`WorldGaitDrivers.WeightBlend`, `WeightSeconds`) with no authored time, and
  `ProbeBackoff` is 5 cm at any body scale (`WorldEffectorSolver`).
- [low] The gait drivers' `moving` gate is a fixed speed
  (`WorldGaitDrivers.MovingSpeed`) and an integrating driver's travel per
  frame a fixed clamp (`MaxTravelPerFrame`): one design pass on
  `CreationDriverDocument` decides whether each is a driver or rig field.
- [low] `WorldTabletopFraming` clamps an authored engage pitch to
  `MaximumPitchRadians`: confirm the validator's `WorldTabletopEngage.Pitch`
  range stops below it, or report a pitch above it by name.
- [low] Flight and fuel are authored only in the Moth
  (`worlds/gallery/avatars/moth/suits.puck`): an assisted-flight standard
  ability template, as `dashAction` is.

The standard's own surface:

- [ordinary] The standard's families as a library
  ([decision](../decisions/engine-design.md#the-creation-library-is-this-repository)),
  each step with its check:
  - `puck creation stats` prints a creation's field extent and ground contact
    (check: `--world worlds/debug/labs/tree.puck --prototype gallery-tree`
    prints an extent);
  - declared controls and presets: a parameter's unit, range and meaning, and
    named presets (check: the lawn's three oaks are presets by name with
    unchanged pins, and `puck lint` refuses an out-of-range argument by name);
  - the compiler records the template and arguments that produced a prototype
    beside its pin (check: two worlds' expansions of one call show one
    expansion and one pin);
  - a shared role table every family reads by default (check: one override by
    id recolours every foliage family, and the mesh store gains no entry);
  - creations in the source-attributed cost report (`WorldCostAnalysis`) with
    a bake-independent estimate (check: `world.budget` names the span that
    wrote the Moth's largest group);
  - a browser of placeable creations;
  - named attachment frames ([the modeling plan](modeling-authoring.md)'s S5).
- [low] The inline mesh path (`WorldPrototypeMesh`) is validated, pinned and
  extended by transmission's `solid`, and no world authors one: wire or cover
  it ([transmission](transmission.md) is its nearest owner), not delete it.
- Overlay text advances a padded atlas cell, not the font's advance: decide
  whether overlay mono text renders at its nominal size (a 12 px run's em is
  10.4 px).
- In `worlds/minimal` at 1280×900 the resting page draws no bar.
- A windowed boot of a world with no `host` section opens a 120×1 window
  (`WorldHostDefaults.Absent`): refuse it by name, or let the standard author
  the host default.
- [low] `screenMaterials` has no `world.row` section (`WorldRowCommandModule`):
  add an upsert and remove mutation keyed by `id`.
- Look at the controller bar on the GPU at 3840×2160 with a PlayStation and a
  Switch pad; in the garden and night field RB opens no wheel.
- Helpers that belong in the standard: rotation and transform maths (turns in
  degrees, axis-angle, composition, mirroring); a mirrored-pair template; a
  toggle ability beside `dashAction`; a tabletop kit (grid board, cell
  placement, piece prototypes); a named base-materials palette; scenario-step
  templates (tap, hold, wait until settled); the pad slot list and a mirrored
  bar-table template in `pad-kit`.

### Port the experimental worlds' missing features

Owner: debug-world content lane (puck-world, puck-dsl, sdf-authoring) ·
ordinary, the owner's direction · Next: the authored render passes (lane 1)
and the second seat (lane 5) ahead of parallel view recording, then the quilt
(lane 2) with the streaming plan's staging by demand.

The quilt, the island and the One World are not re-admitted (the owner's
ruling); what they have that the debug world lacks lands as `.puck` content in
`worlds/debug/`, or in `worlds/standard/` where it is a reusable design, or a
lab, never by booting `experimental/`. Paths without a prefix are under
`experimental/src/Puck.World/Assets/worlds/`; canaries under
`experimental/tests/Puck.World.Canaries/` and games tests under
`experimental/tests/Puck.World.Games.Tests/` are prior art for each lane's own
`test` blocks. Support: **wire** (the engine supports it; a port is `.puck`
content), **standard** (a reusable design for `worlds/standard/`), **gap**
(engine code needed). Sizes: small (hours), medium (a day or two), large
(several days). A whole game that does not fit the rule budget
(`WorldRuleTimePricing`) lands as a destination document; a second-seat lane
waits for lane 5. The ports that force fundamentals land just before the
job-system step they prove: the second seat and authored passes load parallel
view recording; the quilt loads the streaming plan's staging by demand and led
demand point; the rules arcade and the combat yard's pair primitive load the
rule VM.

1. **Authored render passes** (the pipeline subsystem, `views.graphs`, shader
   packages, `world.shaders.reload`): a state lattice row bound into an
   authored pass drawing one tile a cell (`experimental/worlds/rulepush/board.hlsl`,
   `board.graph.json`, `level.puck`; wire; medium); a compare studio of a
   pipeline shader beside a native SDF model under one paired camera
   (`tools/shader-compare.puck`; author a fresh pair; small); a procedural
   raymarched card as the room's sample shader
   (`experimental/worlds/genesis/card.hlsl`; small); machine against machine
   (`tools/hgb-compare.puck`; small, low priority).
2. **Seamless topology and carried identity** (adjacency, `WorldAdjacencies`,
   `WorldAdjacencySceneEmitter`; `worlds/` has no `adjacencies` row or
   identity fact): the quilt's ground shards stitched by invisible seams
   (`shards/quilt-{nw,ne,se,sw}.world.json`; canaries `seamless-adjacency`,
   `seamless-four-corners-circuit`, `four-corners-sharded`; wire, each shard
   ground-only; medium; the benchmark for streaming a neighbour authority); a
   shard with two seams dropped so a body past a closed border is carried back
   (`shards/quilt-nw-gap.puck`; small); a pitched seam handing a falling body
   to the world below (canaries `rim-drop`, `rim-refused`, `rim-round-trip`;
   small); authored composition (`entry world`, `world`, `border`, a module
   carrying its own tests; `experimental/worlds/beacons/`; small); a win
   written onto the visitor's record that opens a gate on return
   (`experimental/worlds/rulepush/hub.puck`, `rulepush.puck`;
   `WorldIdentityProjection`; medium).
5. **Second seat and hidden information**: two local seats and a `split`
   layout (`bodies.localSeats: 2`; canary `split-seats`; wire; medium;
   prerequisite for this lane and for poker and Hearts); lineup with hidden
   busts and a computer asking the best splitting question
   (`experimental/worlds/parlor/lineup.puck`; medium); hidden ranks with
   per-side knowledge boards (`games/hiddenranks.puck`; medium); word spy
   (`games/wordspy.puck`, `wordspy.embeddings.json`; the only embeddings
   consumer; large).
6. **Traversal course**: a kart on a closed curve with gates and a lap time
   (`modules/kart.puck`; canary `kart-lap`; the first `curves` track and
   `region(` trigger; medium); a ledge course with a ledge-grab hold, trophy
   region and fall counter (`modules/jump.puck`; small; standard: the
   ledge-grab hold); planetoids with radial gravity areas (`WorldGravity`;
   small); a grapple to posts (the `walker` kit's `tether` facet; standard: a
   grapple ability; small).
7. **Rules arcade, puzzles on a drawn board** (a drawn surface from lane 1 or a
   placement grid): tetromino as rules (`games/tetromino.puck`; about 109,000
   work units a tick; medium); snake (`games/snake.puck`; small); rulepush,
   word tiles rewriting what objects do, one `stabilize` turn and a 32-turn
   undo ring (`experimental/worlds/rulepush/`; needs lane 1; large).
8. **Physical judges at the table**: billiards with a charged cue and
   `applyRigidImpulse` (`games/billiards.puck`; medium); bowling judged by
   settling (`games/bowling.puck`; small); dominoes toppling
   (`games/dominoes.puck`; small); paddleball judged by three `interactions`
   latches (`games/paddleball.puck`; medium).
10. **Packages as worked examples**: a rules module with no setting, stamped as
    `use rules(...)` (`experimental/worlds/familiars/`; large).
11. **Board tables II** on the `board(` primitive: Chinese checkers
    (`experimental/worlds/parlor/chinese-checkers.puck`; medium); hex lines
    (`games/hexlines.puck`; small); mancala (`games/mancala.puck`; small);
    backgammon, the first `chance` search node (`games/backgammon.puck`,
    `ArenaSearch.Chance.cs`; medium).
12. **Card tables continued** ([card tables](#card-tables-in-the-board-game-room)
    owns the order): Spider (`games/spider.puck`; medium), then poker (lane 5's
    seats), then Hearts at the game station (`worlds/standard/games/cards/hearts.puck`
    plays as cells, its computer included; the station needs a layout for four
    hands and a trick, the near chair's seat written into `heartsSeat<s>Of`, and
    the other three seats' players: the computer, or chairs a station does not
    have yet; medium).
13. **Combat yard** (`modules/arena.puck`, `games/arena.puck`): wire except one
    **gap**, a region-scoped pair primitive for body-pair spread
    (`heat-ignites`, `cold-spreads`), since a pair rule costs capacity squared;
    large, after the job system.
14. **Small items**: the recorded brio-head probe track
    (`Assets/probes/tracks/brio-head.probe-track.json`), input for the
    camera-as-controller stretch goal; the studio gate and the mirror wall
    (`modules/studio.puck`), folding into lane 2's identity gate.

Not ported again (the debug world has them in another form): the granaries,
Klondike, FreeCell and the solitaire collection, physical chess, Go, Reversi
and Alchemy, the arcade cabinets and handhelds, the studio, the picture-frame
doors, the Wonderland shrink, the wanderer and companion, the beacon probe
track, the capture stations (`puck sweep`), and the sky and indirect-light
rooms. The quarantined gates and fixtures are
[quarantined gates](#quarantined-gates)'.

### Card tables in the board game room

Owner: debug-world content lane · ordinary, the owner's direction · Next:
physical cards on the holodeck; the stations' set's dearest lines; the
windowed look at the game station's holodeck chess, Klondike and FreeCell in
`worlds/debug/labs/board-games.puck`; then Spider. The game station is the
table and its board a holodeck that materializes a shown game's tokens as real
bodies, judges the game from where they settle and releases them when the game
changes or ends ([decision](../decisions/play.md)); rules, physical reading,
geometry, the holodeck pool and the station shell are each usable alone.

- [high] Crazy Eights for four players: the table now seats a player at each
  edge (`gameStationPlaces`), but Crazy Eights seats only the near and far
  places (`eightsChairs`, SOUTH and NORTH), so a player at the left or right
  place watches while the computer plays WEST and EAST. Seat the left place as
  WEST and the right as EAST, each with its cursor, its raised rack and its
  score line, the computer playing any seat whose chair stands empty.
- [high] Open and hidden hands (the owner's ruling, game-station.md): seeing the
  computer's hands helps a player learning, and the competitive game deals
  every hand but your own face down. Make it a table choice on each seated
  player's console: open hands deal the computer seats' cards face up for every
  reader; hidden hands deal them as backs, for a local view as for a remote one,
  which needs [the per-seat local disclosure](#a-multi-seat-client).
- [high] Physical cards on the holodeck: the 52 cards are a pool
  (`cardStationPool`, the station's deck patience and Crazy Eights share) but kinematic `cardSlab` bodies posed into the slot
  graph. Make them rigid card bodies that stack, are picked up, flipped, set
  down and knocked, read through the same tabletop primitive: each settled
  card's slot from the `patienceSlots` graph and its face from its attitude (a
  card-sized `fromCreation` collider, a `cellOf` over a graph topology, which
  today resolves only a `Grid`), a reading that differs from the piles turned
  into the door's move request (`klondikeAction 2`, `freecellAction 2`), and an
  illegal move put back as chess does. Checks: a dealt pile stacks and rests,
  a legal physical move is accepted, an illegal one refused and put back, under
  `--reproduce`.
- [medium] No scoped replay exhibit stands since the physical chess table
  retired; a replay scope over holodeck bodies needs a continuation boundary
  carrying a count-driven inhabitant's admission and release.
- [medium] The computer's reply lands by a pose and a short drop
  (`chess-station-<id>-place`): a carried move along an arc (`timedMove`'s
  `toward` and `arc`).
- [low] Every piece shares one box collider (`chessStationPiece`): a collider
  per kind (`fromCreation`, at most 16 volumes); a queened pawn needs its kit
  chosen by its code.
- [medium] What the rules sheet still charges past what the evaluator runs
  ([analysis](../reference/state/analysis.md#the-realistic-tick)): press lines
  whose Level gate is a one-tick edge another rule clears (`patience-pick`,
  `patience-step`, `chess-station-step-*`, `chess-station-cancel-*`; an edge
  read from input events in `worlds/standard/game-station.puck`, or a
  one-tick-pulse proof); `maxFirings`-bounded sweeps opening 32 pieces
  (`chess-ai-relocate-*`, `chess-station-hover-*`, `chess-ai-request`,
  `chess-input-move`; a proof at most one gate holds); the realistic tick
  pricing a cascade as its dearest line; Go's per-stone sweeps (`go-sync-mark`,
  `go-sync-keep`, `go-read-stones`), floods and whole-board folds that the
  board's planes would answer in six words.
- [medium] A search judge pulling in a clock-reading rule restarts every tick
  (`lastRestart=clock`): `WorldSearch`'s `JudgeRules` should name the rule at
  compile time.
- [medium] The computer's search runs on the tick thread: run it off the tick
  over a copy of the job's rows.
- [low] A `rules "" when … { }` group drops a template call in its body
  silently; refuse what it cannot carry.
- [low] A library function shadows a polymorphic arm of the same name (the
  standard's `star` sky function).
- [low] A grid past `TopologyCompilation.MaxCells` reaches the layout as "the
  section does not declare" the topology: name the cell ceiling.
- [medium] A card bakes defective. `puck mesh audit --world
  worlds/debug/debug.puck --prototype card-h-k --cpu` still counts folds and
  flipped triangles on the card's creases (the audit's rest scene bakes what a
  World bakes). The template is now budgeted at the size it is seen: a rigid
  asset's template rows carry the largest scale its copies draw at
  (`WorldRigidAssets.PackTemplates`), so its group's scale steps, demanded tiers
  and geometry key read that scale. Fix the folds at that budget.
- Spider as the table's game switch (`worlds/standard/games/cards/solitaire.puck`), a third game over the deck's
  library (`deck.puck`, two decks' cards): 104 cards need 52 more
  bodies and a 60-cell-wide grid; the four-suit game.
- Poker: seats, computer players and the hand judge, each hidden hand read by
  whoever holds its seat's chair as Crazy Eights' station reads its hands
  (`chairPrincipal` into the seat's audience row, the faces a deal's hidden
  variant row).
- The [disclosure plan](disclosure.md#the-build-order)'s three remaining fixture
  games stand at their own tables (`debug.go auction`, `deduction`,
  `skirmish`). Owed: the windowed look and physical units on the skirmish board;
  their language walls are [state and language](state-and-language.md)'s G17.
- [high, a server specialist's step] Per-seat table sessions
  ([decision](../decisions/worlds-and-federation.md#the-tables)): a screen in a
  room observes a nested destination as the room's authority
  (`WorldServer.TryObserveAsSession`), so a seat's cards pass through the room
  host's process. A seat's own authority opens a session with the table, which
  delivers its private view to its client, and the room's screen observes the
  public tier. Done when the room host's mirror holds no cell of any seat's
  hand while each seat's client renders its own. Needs
  [a network peer into a spawned place](#transfers-federation-and-server).
- Tables with stakes: the vouched table role, stakes reserved at the
  settlement door naming the dealer, per-participant commitments on draw sites,
  and the transcript policy; needs per-seat sessions and
  [settlement](#settlement-trust-roles-and-revocation).
- The rules' work-budget cost is the table's price: a transfer between named
  piles costs a few thousand units, one between piles a live zone table picks
  about 140,000, so every deal and move is pinned on literal piles.

### Debug tools

Owner: debug-world tools lane · medium · Next: the windowed checks and the
developer exhibits; the diagnostics (findings, pins, goto, annotate, the
`probes` and `exposure` views) are [editor](editor.md)'s E6.

- [medium, D2 live probe] `world.load` of a saved debug-world snapshot exceeds
  `WorldFrameCodec.MaxPayloadBytes` (16 MiB) for a `Rebuild`: make whole-world
  replacement scale through the content-addressed document transport, not a
  raised cap.
- Restore and inspect the remaining developer exhibits: the rate range, the
  traversal course's geometry and the kinematics scope.
- The scene diagnostics' [windowed checks](../reference/commands.md#scene-diagnostics):
  the deliberate mismatch, hovering and grounded-on-air scenarios; retained
  dynamic supports, field-provider support witnesses and body and render pose
  pairing remain unknown coverage.
- [low] A pick on a screen's face names no placement, a derived face names none
  (`WorldStaticSceneEmit` registers no pick target), and segments no instance
  owns name nothing.
- [low] `view.override camera swallow-portrait` echoed success but left the
  seat's camera: find why a named world camera row does not replace the view.
- Emitters at night, what still lights nothing: the volume reads no paint
  (paints need a CPU evaluator beside `shade/shade-paints.hlsli`); a
  lane-driven emissive (`emissiveLane`) emits nothing into the volume
  (`SdfFrame.WorldLanes` could drive it); a material first turning emissive
  after a scene build gathers no patch (`SdfMeshIrradianceScene.Build`'s
  `emits`); an emitter face on a body or animated placement declares none
  (`StampEmitterFace`, `PoolShapeFrame`); screens and emitter faces bounce off
  nothing until [illumination](illumination.md)'s area emitters.

### Instrument and dance play

Owner: one feature lead lane, holding every lane of
[the plan](instrument-play.md) to its stage's checks · high (owner-requested)
· Next: the plan's first wave at once: the research round, the concept pack,
the engine-gap lanes (pose clips, the timed turn, the beat index and
calibration, delivered cues, haptics) and the standard's judge.

- The feature is accepted only by [stage 6](instrument-play.md)'s end-to-end
  capture series against the owner's words and the concept pack.
- Its engine gaps are lanes of its first wave, named in
  [the Moth's motion](#dual-stick-play-and-the-moths-motion),
  [input channels](#input-channels) and [media and capture](#media-and-capture).
- Its last stage, a crowd of performers at the frame bar, waits on
  [virtual geometry](virtual-geometry.md)'s bounds for many-part bodies and the
  benchmark's remote route.
- The rig's caps are off and a world's creations pay a counted cost
  (`sdf.creations.terms.evaluated`, `sdf.creations.effectors.solves`); a
  visiting look's rig is work another client must do, and admitting it waits on
  a budget the plan that admits visiting looks owns.
- The debug tooling has no Go and Tour pages: the bard holds both triggers, so
  bringing them back needs another modifier or a context (a small
  authored-controls lane).
- [medium] The art pack's chase view hides the instrument's vent lights at four
  metres: the stage that builds the instrument places or lights the deck so a
  chase camera reads it.
- [low · unconfirmed] In `puck test` a press scheduled in tick T landed in the
  judge's interval T+2: find whether the harness or the ingress adds the tick.
- It is the first of [the play expressions](../decisions/play.md#play-expressions).
  The owner chose the rest of the family's direction; the order to build is
  recorded there, and the pose-clip and delivered-cue designs are written for
  the whole family.

### Dual-stick play and the Moth's motion

Owner: play-feel lane, with the owner's feel sittings · ordinary · Next: the
reversal brake, then a sitting.

- [medium] Nothing shows a body's motion while it plays: `body.trace`,
  `puck motion --trace` and the motion trials are text and offline. Build, in
  order: a motion readout on the HUD (speed across up and along the drawn path,
  grounded, the ground line's kind, step-ups and refusals), from a rule that
  copies `kinematics` into state cells and a templated panel, so it reloads
  live; the trace judge's pops and blips flagged on that readout as they
  happen; then a `world.debug-view` mode that draws the collider, the ground
  normal, a stair's ground line and the drawn foot against the body's.
- [high] Engine gaps [instrument and dance play](instrument-play.md) names,
  each a lane of its first wave and ahead of further rig or move authoring:
  its step 9, the Moth's hand, is next, and step 8's windowed
  reading (the press drawn early in the guessing seat's own view and in no
  other view, camera screen or session window) waits on the lead's batch. No
  motion operation turns a body through an angle or moves it along an eased
  path over a duration (`BodyMotionOp`, `WorldEffect.PlanarImpulse`).
- [high] On a slope the round collider rides `r·(sec θ − 1)` above the ground
  under the body's axis (0.33 m at 58° for the mech suit), and the drawn body
  rides with it: the ground line takes the float's onset at a ramp's foot as a
  riser and eases it in, so the drawn body lags and then catches up (drawn path
  5.86 m/s against a walk of 5 at the 58° ramp's foot in
  `worlds/debug/labs/moth.puck`, 5.3 on its back faces). Stand the drawn foot
  point on the ground under the axis on slopes, as the stair's line stands it on
  the flight's line (`FixedStepUp.TryAxisGround` probed only where the support
  is not level), then add `motionShownPathMin/Max` claims to the ramp test in
  `moth-motion-tests.puck` beside the stair's. Judge it on the gallery's slopes
  from every side before keeping it.
- [low] A stair's line is found only when the body's collider meets the first
  riser (`WorldBody.FollowGroundLine`), and a collider narrower than the tread
  meets it with its axis already past where the line meets the floor; the fold
  walk cannot take the walk back without lifting the body off the riser it
  stepped onto, so the pilot's first riser draws one tick at 5.59 m/s against a
  walk of 5 (the mech suit's, 4.88). Find the flight a step ahead of contact,
  then hold `pilot-stair-up-line`'s drawn path to the stair's other claims in
  `moth-motion-tests.puck`.
- [low] A part read of a body before its first pack answers from the origin
  (`LatchedShapePose`), and an effector's ease keeps its registration awake only
  through its restless slots, a coupling nothing states.
- A reversal should brake faster than it accelerates: `ShapeWholeVelocityRow`
  converges at the engage rate whenever the stick is deflected, so a full
  reversal at 40 m/s² takes 8 ticks at 5 m/s.
- [medium] Finish the controls visual checks in a windowed batch: the
  extraction comparison beside the zoom and reset, the dash lean and thruster
  flare, both bar layouts and the compact and full stills, the same on Vulkan,
  standing and walking frame time, and a patrol of the stage.
- The Moth's directional motion is authored rig data. Open: starts and stops
  blend over the driver weights and the replant settle, and a stride stopping
  mid-swing eases to rest rather than finishing the step; a run's stance is
  shorter than the plant weight's ease, so a planted foot is neither on its
  latch nor level and the boot lifts late; walking backward, her legs cross.
  Her hip, trail, lean and stride values are first readings for the owner's
  sitting.
- Keep the run channel held through the steady-run captures: `body.press run
  1 4` is capped by the default Drive grant to two seconds, so `run-steady` and
  `pilot-run-steady` sample the return to walking.
- The camera: tune per-form eye and close-target points; the tight-space
  course's three-up `camera-compare` layout and a live mode toggle on the Debug
  page remain to author.
- A rate-limited facing op in place of `SnapYawToPlanarIntent`'s instant
  heading only if a movement-facing or pointer-steer scheme returns.
- [low] A timed impulse integrates only inside
  `IntegratePlanarAndVerticalVelocity` and `IntegrateScratchVelocity`, so a
  `planarImpulse` waits on a body whose program has neither: drain or refuse
  the overlay there.
- [low] `dashPose`, `airPose`, `airWings` and `bootBoost` are each one cell
  keyed `"0"`: key them per body together.
- [low] A requested boom distance replaces the orbit op's distance outright
  (`SdfCameraProgram`'s `Evaluate`), and `WorldSeatViewState.AuthoredDistance`
  reads the first orbit op's literal, so a scalar-bound distance stops
  responding after the first scroll.

### Input channels

Owner: input lane · ordinary · Next: the chat exhibit, the press's follow-ups
and live hardware. The [input channel decision](../decisions/input-channels.md)
owns the model.

- [high] Touch on real hardware is unrun: the owner's touchscreen monitor
  (`WM_POINTER`, through `world.view.touch` and then a finger on a Simulation
  screen) first; then the Steam Deck's panel under Gamescope and an X11
  touchscreen (XInput 2.2, which has never met `XcbNativeWindow.Touch`).
  `WaylandNativeWindow`'s keyboard, pointer, wheel, pointer lock, focus and
  `wl_touch` run correctly under KDE Plasma's Wayland session, driven through
  the kernel's `uinput` by a virtual keyboard, mouse and direct touchscreen;
  typed text and key repeat are unrun there.
- [medium] A pointer surface's contact sweep drops a lift that lands off the
  surface (`WorldRuleHost.Lands`), so a press the shape station's console
  (`worlds/gallery/shape-station.puck`, `gallery-console-<id>`) holds can stay
  held until the next tap, whose lift then selects the stale row. A tabletop's
  sweep already binds every lift and cancel; give surfaces the same, with each
  surface's rules (the shape station, `panel.puck`, `learn-panel.puck`,
  `touch-tests.puck`) checking that a lift landed where it selects.
- [medium] A controller Puck reads raw (`SteamControllerTriton`) while the
  Steam client runs is driven twice: Steam applies its Desktop Configuration
  to every window it did not launch, so on the Steam Machine the 2026 Steam
  Controller's gyro steers the OS cursor while a thumb rests on a stick, under
  a Puck playing the same controller. A Puck launched outside Steam should see
  that Steam holds the controller and tell the player (Steam's Steam Input
  setting for the shortcut, or its Desktop Layout); Puck's own Steam entry
  ships with Steam Input off, so Steam leaves its controllers to it.
- [medium] No tool drives the OS's own input at a running World's window, so a
  window backend's input is proven only by hand or by an ad hoc `uinput`
  script. Add one that sends keys, pointer motion, buttons, the wheel and
  touch contacts through the platform's injection door (`uinput` on Linux,
  `SendInput` and `InjectSyntheticPointerInput` on Windows) to the window it
  focuses, so a window backend's input is a repeatable check.
- [medium] A session screen forwards its seat's pointer ray
  (`WorldInstanceHost.TryMapForward`) but not its contacts: forward each
  contact's ray through the face and carry it in the destination's batch
  (`WorldPortalInputProducer`).
- [medium] A passthrough pane (`WorldSourcePassthrough`) forwards no touch
  (`SourcePassthroughRouter`): deliver a contact as the window's own touch input
  at the client point `SourcePassthrough.ToClient` maps.
- [low] A contact event reaches the authority without a sub-tick offset: stamp
  it as `WorldSeatInput.Stamp` does a bound source.
- [low] A rule reading `$inputEvents` runs on idle ticks at an uncounted cost,
  and cannot read every press of a channel in a step in one expression: count
  the idle cost first.
- [medium] Authored seat-mode possession applies only to local seats
  (`WorldInputRuntime.TrySetPossession`, `PlacementFor(principal.Index)`):
  resolve federated peer and session owners' assignments through their
  admitted identity and route.
- [medium] A seat's intent depends on presentation frames when its view is
  `auto`: automatic first person (`WorldCameraViewTransition.Advance`, from
  `WorldSeatViewState.Clear`) advances per presented frame, and
  `FirstPersonLook` decides whether `WorldClient.ComposeSteer` writes facing
  from the camera (`AdvanceSeatView`). Advance the view's input-relevant
  decision on the fixed tick, leaving the boom's easing to the frame.
- [medium] Free Cam has no entry hand-off: the camera body rests where it was
  left (`worlds/standard/free-camera.puck`'s `rest`); add a pose-from-body
  effect or start the body at the perceiving pose. The play wheel's rings are
  full (`debugRings`), so Free Cam is F9 only.
- [medium] Cartridge rumble is unwired: `WorldHapticDirector` drives
  `IGamepadOutput.Rumble` from authored `haptics` rows, but
  `IFeedbackMachine.MotorLevel` has no consumer outside `Puck.Machines`: wire a
  machine's motor to the engaged seat's pad.
- The in-world computer runs programs (the owner's direction): the desktop
  share and a typing tutor, switched on the computer with the screen showing
  which is live. The tutor is world-native: lessons from the home row to
  sentences, per-character feedback, words per minute, per-key accuracy and a
  timer, judged from input history so a replay reproduces every keystroke; the
  in-world keyboard follows the real one by scan code, keys sinking on press
  and the next key glowing. Order: the press animation, the tutor, program
  switching, then lighting a real RGB keyboard's keys.
- The press ([design](../game/press.md)) lists what it does not do yet; the
  lamp loop (`LampLegendDriver`) has not run against a lamp array.
- Chat typed in the world: a HUD prompt entering a text-focus mode and
  submitting through `chat.whisper` and `chat.log` (`ChatCommandModule`), on
  the terminal console's pattern (`worlds/standard/contexts/terminal-console.puck`).
- [medium] `forEach: inputEvents(<seat>)` takes a compile-time seat, so the
  terminal console unrolls a rule per local seat and a visitor cannot type:
  let one rule sweep every player's step events, each bound with its owner.
- [medium] A text paint takes one literal cell key (`menuScreenPaints(key:
  "0")`), so a worn screen shows the first seat's menu on every body: let it
  read the wearing body's cell.
- [medium] `worlds/gallery/building/wonder.puck`'s `wonderAskBodies` seeds rows
  by `seats` capped at `players`: key them as `worlds/standard/player-rows.puck`
  does (a gallery document, its own pass).
- [low] The terminal console closes only on the backtick; decide whether Escape
  should also close an open console in one press.
- Cross-check the Triton's reports against several independent sources (SDL is
  one second opinion):
  [iczero/steam-controller-stuff](https://github.com/iczero/steam-controller-stuff),
  [CouchTurtle/sc2-research](https://github.com/CouchTurtle/sc2-research),
  [anderstvoss/virtualgamepad#159](https://github.com/anderstvoss/virtualgamepad/issues/159),
  [mwdmwd/sc26re](https://github.com/mwdmwd/sc26re),
  [ded811/CounterPuck](https://github.com/ded811/CounterPuck),
  [jahrekza/steam-controller-plasma-widget](https://github.com/jahrekza/steam-controller-plasma-widget),
  the Linux `hid-steam` patches and SDL; decide report 0x7b from their
  agreement and a live capture, check whether 0x79 reaches the parser, then
  rewrite the input reference's Triton section to cite them.
- Hardware runs owed ([device input](../reference/input.md#limits-and-hardware-evidence)):
  the Triton receiver's streaming roster; the DualSense and Switch Pro over
  Bluetooth, the DualSense Edge, one DualSense on USB and Bluetooth at once,
  the classic Steam Controller; the Triton's reports `0x45` and `0x47`, pairing
  events, wired, Bluetooth and Nereid transports, trackpad haptics and the
  firmware watchdog; the Switch Pro's HD rumble and Home LED patterns; an Xbox
  pad with a headset.
- The engaged screens on the GPU: the framed screen at whole pixels through a
  wide, a tall and a maximized window on both bricks, the matte cutting at the
  ease's settle, and a `views.graphs` post pass not faded by the screen
  fidelity; the desktop with a pad, unproven while another window is in front.
  The engine has no on-screen keyboard, and the `engagement` context family is
  published only by the windowed simulation.
- [low] The input decision says a tape reports names from its captured
  definition, while the input skill says a segment's raw bank is never
  labelled: reconcile them.

### Machines as authored logic

Owner: machines lane (gaming-bricks, puck-world, the job-system owner) ·
ordinary · Next: measure a brick fleet inside a running World, then design
step-until-change wiring and its pricing. An author uses many hosted brick
machines as programmable logic, as builders use redstone; the circuit is the
author's, and the engine supplies scheduling, wiring, dormancy and cost.

- Measure brick machines inside a running World on the lead machine and the
  Steam Deck, at full speed and as mostly-dormant circuits, beside the fleet's
  throughput (`MachineFleetStepper`'s bare benchmark assumed the whole CPU).
- Price machine work in `world.budget`, attributing a circuit's cycles to what
  the author placed.
- Step until change: a quiescence-driven step with a bounded cycle budget per
  tick, on the existing snapshot, restore, fork and dormancy.
- Wiring: one machine's output to another's input as authored data
  (`LinkSession` connects bricks), deterministic within the tick, with a cycle
  order under which serial and parallel agree.
- Scheduling: independent machines in parallel through the job system, off the
  frame thread.
- [medium] A machine's screen judders when a frame spans several ticks
  (`MachineVideoSourceUpload`'s pick among queued native frames): read it again
  once the frame holds its bar.
- [low] A running machine that has produced no frame yet refuses its readers
  (`MachineVideoSourceUpload`).
- [low] The Humble Gaming Deck's bus and PPU still read through the board where
  the bank windows allow a direct table read ([its plan](humble-gaming-deck.md)),
  and MMC1's large-ROM PRG remap has no fixture.

### Lock-on and marks

Owner: play lane · ordinary · Next: the marker drawn in the world.

- [high] A mark is drawn in the world only by the companion flying to it: an
  authored marker at each mark and ping, a placement per seat whose `shift`
  facet (`WorldPlacementShift`) reads `pingX`/`pingY`/`pingZ`, as
  `worlds/standard/time-field.puck`'s `timeFieldShells` does.
- [high] The group a mark is shared with is an authored seat list
  (`playerMarks(members)`); `WorldGroup` membership does not reach a row's
  `visibility` readers, so a run-time party cannot widen them: a `group:<id>`
  reader, or a rule writing a `readersFrom` row from membership.
- [medium] Edges over a moving input (`lock-press`, `ping-press`, `mark-press`)
  are priced as firing every tick: sweep the step's input events instead.
- [medium] `marks-<s>` reads its seat's character records every tick
  (`$record:` is unversioned): version identity record revisions.
- [low] Lock-on and marks have no lab of their own in `worlds/debug/labs/`.

### Time dilation fields

Owner: play lane · ordinary. See [body-local time](../reference/physics.md#a-bodys-local-clock)
and [the field decisions](../decisions/play.md#time-dilation-fields).

- [high] Give an emulated machine an authored rate on its host tick budget, so
  the field can slow a cabinet while exempting the machine its caster
  operates.
- [medium] The field's shell has no form band: its placement is a riding copy
  (`WorldRigidAssets.PackRiding`) with a dynamic slot, but no play begins on a
  placement's arrival; a play keyed by the shell's shift leaving its park (as
  `WorldNetPresentation.StepPartings`) would sweep motes on and off.
- [low] A field cast at a cabinet reaches every target within 3.5 m.

### Panes: split screens the player drives

Owner: specialist lane (views, rendering graphs, input) · ordinary · Next: a
machine-screen source for a pane. The owner's direction: the Moth in one pane,
the desktop in another, the HGD in a third and another camera angle in a
fourth.

- A machine's screen as a pane source: machines render as
  `source$machine$<id>` nodes, but a `views.graphs` row names only
  `source.capture`, `source.passthrough` and `source.qr`; add the package,
  finding the existing machine-screen producer first.
- Switching layouts as a player: a binding or controller-bar action beside
  `view.override layout`.
- Pane focus. Decide (the lead's): focus is simulation state, one pane at a
  time, moved by a binding or a click, which the in-world computer's program
  switching reuses.
- Arranging panes at runtime beyond the authored layouts, once focus and
  switching land.

### Learn panel

Owner: specialist lane · ordinary · Next: a tap on a term inside the typeset
formula ([the learn panel](../authoring/learn-panel.md)).

- A tap on a term inside the formula: a presentation-side hit of a math
  text's glyph placements, published as a pointer region the authority reads.
- The scroll steps at the simulation rate: a presented value easing between
  ticks would make a flick read smooth.
- The authority does not know a math text's laid-out height, so a drag scrolls
  by an authored estimate (`learnStepsSpan`).
- A diagram beside the sentence (a slice of the field, `world.slice`'s bands).

### Screens on curved and general SDF surfaces

Owner: specialist lane · ordinary · Next: one projection end to end, the sphere
the owner asked for, then cylindrical.

- A screen is a flat slab today (`ScreenSlab`, `WorldScreenMappings.Normalized`).
  Decide (the lead's): an authored projection frame evaluated on the renderer's
  exact hit, with the same projection in fixed point for pointer input; a UV
  atlas from the bake only if a shape defeats projection.
- Projection kinds beside planar: spherical, cylindrical and, on the owner's
  call, cube.

### In-world editing

Owner: specialist lane · ordinary · Next: after edit to running's invalidation
contract, pane focus and the in-world computer's programs. The owner's
direction: edit on an in-world screen and see the change hot reload.

- Record the code revision in replay tapes and checkpoints
  (`Puck.Abstractions.CodeRevision`); a replay or restore across a revision
  refuses with the reason.
- A rude edit resumes: checkpoint, rebuild, boot, restore.
- An editor program on the in-world computer talking to a language server:
  `.puck` first (`puck lsp`), then C# through a Roslyn server.
- Development only: editing C# runs arbitrary code, so it needs the SDK and an
  explicit grant to the owner's seat; published builds do not hot reload.
- A seat editing the world's own document is its operator:
  [decision 3a](disclosure.md#3a-a-declaration-is-judged-inside-a-scope-its-declarer-reads-whole)
  designs an `Operate` grant in place of the console's principal kind.
- The owner's direction for the display stations: a player molds their own
  shape with basic operations, an operation a cell keyed by the display (a
  scale, a second exhibit to blend or subtract and its amount) read by the
  display's own creation, the console gaining a reach per operation
  ([the gallery's displays](../../worlds/gallery/README.md#molding-a-shape-later)).

### Media and capture

Owner: media lane · ordinary · Next: shrink the glow readback.

- [medium] The desktop capture feed's glow readback box-scales the whole source
  on the callback thread (`Win32GraphicsCaptureDevice.ScaleMapped`) to feed
  `WorldImageLight.Average`, which samples one pixel in sixteen: read the
  average on the GPU or sample mapped pixels in place.
- [medium] The score is the listener's alone; reported, not reproduced: a late
  listener is not primed with the score's state, and a layer's tune is not
  phase-locked to layers already playing
  (`WorldAudioDirector.PresentDeliveredCues`).
- [low] A delivered cue, beat or bar boundary defeats a projection's
  `UpdateSeconds` throttle (`WorldProjectionSampler.TryProject`): carry
  one-shot events across throttled ticks and deliver them at the stream's
  cadence.
- [low] A one-command showcase take: recording a clip coordinates start-key
  pinning, parking the body and releasing the pin as the shot fires; wrap it
  in one `cinematic` command.

### Debug world content

Owner: debug-world content lanes, each started by the owner's direction ·
ordinary · Next: the agent harness and embeddings as features, then content on
the owner's call.

- The handheld rental kiosk on level 1 (`rentals.puck`'s `rental-counter`) is
  plain and badly placed: move it closer to the stairs and give it character.
- The gallery's flaw is tabled (the owner's call): no floor in
  `worlds/gallery/building/layout.puck` enables the `flaw` module; its route
  (`flawRoute`) and look stay authored. Picking it up: name `flaw` on a floor,
  judge it at night, and take the owner's direction on the route.
- [medium] A scaled gallery's inhabitants and stations stand at full size: an
  inhabited placement's body keeps its own size register, and
  `worlds/standard/game-station.puck` places by world point and yaw. A body
  spawned under a scaled frame starts its size register at that scale
  (`WorldPopulation.ActivateInhabitant`, the `bodies.scale` register), and the
  station takes a frame (`gameStationPoint` becoming `frameAt`). Also: a
  distribution's spacing under a scaled parent (`CreationStampLattice`) and a
  placement policy's scale envelope from composed scales
  (`WorldPlacementPolicyDefaults.DeriveFrom`).
- [medium] `debug.go overlook` frames a featureless slab: the chase
  clearance shortens the boom from 4.2 m to 0.35 m and the near plane sits
  inside the Moth. Find what the clearance probe hits behind the body on an
  open deck, whether the spawn should face into the caldera, and why
  `world.view.pick` answered only `pending`. Check: the overlook shows the
  Moth on the deck with the valley below.
- [medium] Text paints
  ([surface text](../rendering/sdf/reference/text-and-glyphs.md#surface-text))
  gaps: a world shown through a screen, portal or session draws none
  (`WorldSessionSceneEmitter` supplies no `SurfaceTexts`); a glyph decal
  stretches its tight rectangle across the cell (`sdfSampleGlyphDecal`); the
  eye is wrong while a seat is framed onto the bench; the views cost is
  unmeasured; a text is the world's (no `$body`), and at most
  `SdfSurfaceTextLayout.MaxTexts` of `MaxGlyphs` each. The per-body template, a
  table sized by what is drawn and the session gap come first.
- [medium] The agent harness and embeddings are unexercised: a lobby guide run
  by `Puck.World.AgentHarness`; "where is something" answered by ranking places
  by embedding similarity (`puck embed`, the visitor's text embedded outside
  the tick); an agent playtest participant reporting what it cannot reach. The
  wiring runs on the `puck-fixture` generator and a stub chat client.
- [medium] The streaming campaign's scale workloads
  ([the seam walk](streaming-and-memory.md#the-seam-walk)): a hub of large
  worlds and a crowd of distinct looks.
- [medium] The lift (`worlds/gallery/building/lifts.puck`), on the owner's go:
  its displays as one emulated machine running an authored cartridge mirrored
  to every panel and driven by the lift's state, after confirming a generic
  world-to-machine channel; its ride an authored motion profile with easing and
  a settle.
- Tabletop chairs beyond the game station's (granaries, alchemy, go, reversi)
  take a `setback` when their boards are next touched, and an addon's seat is
  checked against a chair's occupant (`world.tabletop`).
- The faerie: small, abstract and original beside the Moth, rich reactive
  animation, dodging a swat through one generic threat input
  (`companion.threat`).
- Camera as controller (the owner's stretch goal): the faerie flies through a
  portal into a camera world a real camera drives through the probes system; a
  track advanced by the tick would steer state deterministically.
- The suit toggle's handheld: only body 0 holds the brick (`pilotHold` keys
  `"0"`), only standing still, and its glass shell reads near white.
- A frameless portal, authored and not built
  ([seams](../decisions/worlds-and-federation.md#seams)): a `threshold`
  template in `worlds/standard/`, a box face drawing no frame
  (`WorldFaceApertures`). No C#.
- An elements-and-combat yard toward MMO action combat
  ([decision](../decisions/engine-design.md#combat-is-world-content-on-generic-queries-fields-and-input)),
  after the job system: spatially scoped pair queries on `WorldInteraction`'s
  `Distance` kind over `FixedSpatialNeighborhood`; action input on the ordered
  events (an eight-slot hotbar, dodge, target lock; audit `AddonAbi.MaxChannels`
  first); the yard (`worlds/debug/combat.puck`) with a target-and-strike
  station, an elements station and hazards; then two clients on one authority
  with speculative local movement. It carries
  [portals in play](portals-in-play.md)'s doors station.
- Weather, particles and a climate wing
  ([decision](../decisions/engine-design.md#weather-is-a-regions-composition-of-generic-pieces)),
  after the job system: six sealed bays (calm, rain, snow, sand, ash, embers),
  each a local region, built in order: the shell with calm and rain (blocker
  maps, particle pool, wetness, puddles, runoff); analytic particle quads after
  the opaque resolve. Emissions are events in the authority's event feed and a
  particle is a pure function of (event, age, index), so every seat derives
  the same particles and nothing replicates particle state; a pool stays only
  where particles collide with a changing world; cover, tracks and snow; wind erosion and sand; shared
  recipes with ash and embers; then all six at the frame bar on both backends,
  then the Deck.
- "Puck Beats HGB" (the owner's goal): a generic construct that learns and
  beats arbitrary HGB games on the machine debugger addon, trained offline and
  frozen into a pure-function addon; start with one committed test cartridge.
- The granary board ([granaries.md](../../worlds/debug/granaries.md)): the live
  feed's accounts are one kind, so every piece deals one look; dealt
  placements cannot be picked up.
- [low] The alchemy recipe book's last lines run behind the brass rail.

### Quarantined gates

Owner: the lead, on the owner's call for qualification · dormant · Next: none
until then. While the campaign proves its composition on the gallery, the
official world, the fresh debug world and the labs
([decision](../decisions/engine-design.md#one-live-world-while-the-campaign-runs)),
these gates have no live fixture; their fixtures sit under
[`experimental/`](../../experimental/README.md), and each becomes a packet
when qualification is called.

- Real-World canaries (`puck canary`): one live canary,
  `tests/Puck.World.Canaries/self-update`. When the rest return, a companion
  authority still receives a pre-picked UDP port and the stub-manifest branch
  builds `Puck.Launcher.Stub` in place.
- Cross-backend parity: the verb is deleted, since no world authors `captures`
  rows or a contract; the World still writes `puck.parity.manifest.v1` for its
  `captures` rows. On the call, author captures and a contract against the
  gallery and labs after lighting and body scale land, and restore the
  comparison from Git history (`src/Puck.Cli.Runs/Parity/`) or rebuild it on
  `WorldOffscreenLeg`.
- Cross-host determinism: the verb is deleted with its manifest quarantined;
  `puck test --reproduce` shows two runs agree on one host. On the call,
  restore its recorder from Git history (`src/Puck.Cli.Runs/Determinism/`)
  over a live manifest.
- Counted render work (`puck counters`): the floor, Nexus, courtyard and sky
  workloads; the default shadow and seated-avatar workloads stay live.
- Release qualification's functional canaries and island and ink-pipeline
  workloads.
- World baselines, `puck test` verdict worlds and laws that booted a
  quarantined world.
- The dashboard portal's real-engine tests, when the live tree authors a
  fragment and a defaults import.

## Awaiting the owner's review

Ideas discussed with the owner and not yet queued; none starts until the owner
reviews it and says so.

- **A portal placed on a moon.** A player puts one portal on the ground and
  its pair on the moon, run with rather than a set piece. The moon in the sky
  is the moon one visits ([valley and moons](valley-and-moons.md)), so it needs
  a portal pair opened at runtime by a player's action as an authored rule, aim
  at a surface rendered at astronomical distance, and a crossing between
  different gravities; whether the moon admits a visitor's portal is its own
  grant. [Portals in play](portals-in-play.md) designs the mechanism (the moon
  offers sockets and grants a visitor's offer).
- **A maths room** in the gallery: a 2D grid board and a 3D floating lattice
  whose cells `Puck.Maths` computes in the simulation; audience, animation,
  interactivity and which maths leads are the owner's questions.
- **An optional self-restricting addon** that detects whether a player is
  automating their gameplay with Puck, identifying the game from an external
  catalog and judging through the addon system's observation grants; opt-in.
