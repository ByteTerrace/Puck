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

The lead session orchestrates on the integration branch `lead/next`, and
every lane lands there. The next lead rewrites this section when it hands off.
A new lead can act from this section alone: where things stand, the first
lanes, [the release](#the-release), the
[verification debts](#verification-debts), the
[tooling caveats](#tooling-caveats) and the
[open owner calls](#owner-decisions).

### Start here: the latest hand-off

This subsection is the newest state. Where it and the older text below
disagree, this one holds.

**Focus** (the owner's rulings, AGENTS.md):
- The CPU, GPU and memory foundation: engine flaws and performance, together
  with the avatar modules and the state solvers.
- Visual flaws are engine flaws. The small labs are cleaned first.
- Proof runs on the gallery root and the labs, never on the debug world.

Two rulings from the last session lead the queue below:

- **Reliable measurement.** The owner: "ensure that our measurements aren't
  noisy or corrupted by mistakes in our design/programming… Measurement
  should be as reliable and predictable as possible."
- **The gallery benchmark routes.** The owner: "you shouldn't have to
  generate anything for these walkthroughs… boot a world and have your
  benchmark walkthrough measure things properly."

**Lanes on the lead machine** (AGENTS.md):
- At most two Claude lanes and two non-Claude lanes at a time.
- The non-Claude lanes go to Codex (Sol; never Astra) and Antigravity in turn.
  Launch them as [orchestration](../../.claude/skills/orchestration/SKILL.md#codex-lanes)
  describes, from a worktree the lead creates under `.tmp/wt/`, with the
  brief in that worktree's scratch folder. The previous lead's local launch
  scripts (`codex-lane.sh`, `agy-lane.sh`, taking `<lane> <worktree> <model>
  <effort>`) sit in the main checkout's scratch folder.
- An Antigravity lane that has written no code after about 15 minutes is
  stopped (the owner's direction: they can loop and burn tokens).
- Fast-forward the main checkout to `lead/next` before launching any lane:
  the session-start provenance hook names a mismatch, and lanes load the main
  checkout's skills.

**Where things stand.** The integration head is `lead/next`, pushed, with every
lane's finished work merged. The gallery root, `worlds/debug/gallery-root.puck`,
was read on each machine as follows.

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
- **Settled:** 95 missed refreshes in 600 frames, from probe and bake jobs
  overrunning their service deadline (29–36 ms fences).
- **At the glass:** half rate, GPU-bound, 1.77M glass triangles all at
  collapse level 0.
- **`views` grows over a D3D12 session:** about 2 ms at the settled spawn,
  then 50–65 ms at the same spawn about 20 minutes later. Fresh Vulkan reads
  6.8 ms. Not explained.
- **Shading-program specializations recompile on every boot** on a warm
  store, 37–157 s each, and cel+ink compiles twice under two identities.
  Lit at 365 s on D3D12.
- **Vulkan's first frame waits 172 s** for the glass, sky-environment,
  bloom and display pipelines.

Steam Machine, RADV, 2560×1440:
- **Settled:** 15.1 ms busy against the 22.2 ms (45 FPS) bar. views,
  views-filter and views-probes are 9.2 ms of it.
- **The primitives station collapses** (frames to 1.3 s) while its bake runs.
  Thread priorities do nothing on Linux, so twelve bake threads starve the
  frame thread.
- **No device profile exists for that adapter**, so there is no memory bar
  to read against.

**The queue**, ranked:

1. **Measurement reliability.** Every instrument gives a reading you can
   trust, or says why it can't:
   - Every figure in a windowed report belongs to its window. `host.frames`
     prints a since-boot "service ran past its deadline" maximum right after
     a reset.
   - One shared `settled` answer stamps each timing, capture and benchmark
     reading `settled` or `partial(<what is still moving>)`. That answer
     covers bakes done, all landed, lighting settled, programs specialized
     and the GPU clock.
   - Per-residency ledgers: the `world.cadence` ledger is process-wide, so
     laws move each other's counts.
   - Frame-counted, not host-timed, law rigs.
   - A probe readout picks the probe by its weight at the named receiver.
   - `gpu-timing` says which figure is per submission and which per frame.
   - The rule goes into the verification skill: a reading names its window
     and settled state.

   Started, and pushed as `wip/tidy-18` (not merged):
   - `host.frames` now takes its service overrun per iteration, so a reset
     clears it.
   - `IMeasurementState` and `MeasurementState.Stamp` exist in
     `Puck.Abstractions.Counting`, but the World doesn't register an
     implementation yet, so the stamp prints `settled=unknown`.

   Merge that branch and carry on from there.
2. **The gallery benchmark routes**, on the existing route machinery
   (`world.benchmark`, `puck benchmark --route`, the standard's `walker`
   seat program, `worlds/debug/benchmark-route.puck` as the model). The
   gallery root imports no route today, so every walkthrough is driven by hand.
   - `gallery`, a few minutes: in through the entrance, each floor walked end
     to end, up by lift or stairs, until every wing is covered (the lab wing,
     the glass, the painting wing, the stations).
   - `gallery-quick`, about a minute: short chapters, each spawned at a
     stress area, since a chapter starts at a declared spawn and faster than
     real time is refused.
   - The gallery root joins the standing `puck benchmark` set while it is the
     main test.
3. **Station-arrival hitches:** capture, prepare and pack spikes and
   collections on arrival, on the 4070 and the Steam Machine both. Take a
   .NET trace on the new route. Look for large-object allocations and
   per-arrival rebuilds.
4. **`views` growing over a session on the 2060** (above): read it every few
   minutes on a fresh D3D12 boot, then take a PIX capture.
5. **Specialization and pipeline caching:**
   - Key compiled specializations by program identity so a warm store reuses
     them, and find why cel+ink has two identities.
   - Build the Vulkan frame-critical pipelines first, so the first frame
     doesn't wait on glass and bloom.
6. **The views chain**, the largest GPU cost on every machine. Look for the
   structural answer: views-probes at a lower rate or resolution, reused
   while its inputs stand; shading only the tiles moved draws cover on a
   moved-only frame.
7. **Memory:**
   - One resident bake per look shared across bodies: eight bodies each hold
     the four Moth looks, `forms-dormant-bytes` 145 MB. Key the bake by
     content, and land dormant looks from the store.
   - Then the shadow layers and the screen-size targets on the 4070 (above).
8. **Glass draws at collapse level 0 only** (1.77M triangles): give glass the
   opaque draws' level selection.
9. **Background GPU-work overruns:** probe and bake jobs past their service
   deadline. The probe commit and trace now record a fixed number of
   dispatches. If the overrun label then names `structure-bottoms`, bound
   bottoms per job by host cost (`SdfMeshProbeGpuWork.Rays.cs`).
10. **Lighting laws:** 26 `SdfMeshIrradianceLawTests` failures. The RTX 2060
    session was partway through splitting them:
    - Reflection breaks: `WindowLow`'s arity, `Layout.Of`, `RefreshLighting`.
    - A stale budget law: the 8192 arrival batch against 1–500.
    - Its own relight changes: the `Trace` helper waits on `!Settling`,
      which no longer waits on the history fill.
11. **The light lab's corner leak at medium:** first, a probe strictly behind
    the receiver's offset tangent plane weighs zero when any probe in front
    carries weight; then probe classification. Check at the corner pin and
    at a pillar silhouette, at both qualities.
12. **On the Steam Machine**, in order. Thread classes (`HostThreadClass`)
    have landed: Linux threads lower themselves, and the station walk went
    from a 218 ms p99 to 25–41 ms. Next:
    - A bounded `world.slice.live` field dispatch (in progress there).
    - A per-frame budget for the bake's GPU work: a rebake after a window
      resize holds the GPU about 30 ms a frame.
    - Classes for the thread creators still at Normal (recording, audio,
      the camera and gamepad threads, the console writer).
    - Its device profile.
    - The instance-level field walk.

**Verification debts** (merged but not run in a World):
- **Probe jobs, Shapes lab, D3D12 and Vulkan with debug layers:** the
  overrun label names its job kind, and the commit and hit-cache copies are
  now compute writes with compute barriers.
- **Views with different shadow layers:** a caster moving in one view's near
  layer leaves another view standing.
- **Climbing lab, settled:** `pose.displacements` near zero and the posed
  line reaching `buffers=1`. The net mirror now holds an endpoint when both
  ticks agree.
- **Moth lab:** one `tables.meshIrradiance` move when the history fill ends.
- **An off-view caster's shadow sweeping the floor** leaves no ghost.
- **The Moth idle:** no dark plume at the jetpack nozzles or heels, and
  `volume[n]` standing in `world.cadence status`.
- **Host thread classes on Windows:** bake workers now run at BelowNormal.
  Check that boot bake time hasn't regressed in the Moth lab's `world.iteration`.

**Open owner calls:**
- Whether to restart the paused Antigravity crease lane (its work is in
  `.tmp/wt/agy-crease`).
- Whether to file the Mesa ACO spill bug upstream. SPIR-V now compiles at
  `-O0`, which avoids it.
- Whether a skinned creature should exercise the skinning path, which nothing
  at runtime uses.

- **The aim is structural change** (the owner's ruling, AGENTS.md "Change is
  the default"). A system whose shape is the limit is replaced, not tuned.
- **The order** (the owner's rule): first the bounds that keep the
  performance targets from being met; interleaved with them, never starved,
  the development and testing the MMO work needs; then places and features.
  [Next](#next) is ranked that way, around two milestones the owner set. M1:
  the debug world is hosted on Azure and the RTX 2060 plays in it as a
  consumer. M2: four-player split screen on the RTX 4070, all four seats
  joined to one remote host.
- **The rhythm** ([orchestration](../../.claude/skills/orchestration/SKILL.md#the-rhythm)).
  Lanes write code and hand back after compiling what they changed. The lead
  merges, then builds and tests in bulk windows on the lead machine's RTX
  4070. A green window and a green Azure validation run let the lead push the
  integration branch to `main`, which deploys (the owner's standing approval).
  The RTX 2060 machine then plays the release as a player does. No lane takes
  a timing reading on a shared machine, and a windowed check never holds a
  landing or a push back.
- **The owner's direction for the next session: few agents, huge passes.**
  The owner: "All of them need SERIOUS work and I'm tired of us taking
  incremental steps to get there. We need to make huge leaps during the next
  session... Collapse as much as you can into a single pass, as I want as few
  agents as possible to get as much code written/implemented as we can." The
  session runs four campaigns, one strongest-judgement lane each ([the roster](../../.claude/skills/orchestration/SKILL.md#the-claude-roster)), and the RTX 2060
  partner session on the city. Each campaign is one long lane that carries
  its whole list to its success line, merging into its own branch as it goes,
  and hands back only at the line, at a named engine wall, or when its context
  runs out (then a fresh lane takes the exact remainder at once). No
  per-step hand-backs, no small lanes beside them unless a campaign names a
  wall that blocks it. Fewer agents also means fewer collisions: the last
  session lost three re-merges to lanes in the same files and hours to
  windowed admission waits with eight lanes holding memory.
- **Where things stand** (the rendering integration branch at the session's end; all readings
  are attribution on a shared machine unless marked quiet):
  - **Released:** `0335a67b44` is live on Azure (admission open). The player
    channel is held: no mesh cache set exists for that build, and the player
    build's device checks failed on the rtx2060 device budget and on Vulkan
    tiers. The refusal half is fixed (`bd1cc960bb`); the Vulkan tier misses
    are diagnosed only as far as the shedding tables' re-dealt groups
    (`SdfMeshBakeReport.RungMissed` now names geometry and path).
  - **GPU, RTX 4070, 2560 by 1440, D3D12:** 13.7 to 18 ms a frame over the
    route (the main view 10 to 14 ms: views-probes 2.9 to 4.6, views 1.4 to
    2.3, resolve 1.9 to 2.8, surface 1.3 to 1.9, views-filter 1.3 to 1.7,
    mesh 0.5 to 1.1), 42 ms in the lift where device memory crossed the
    process budget. The 8 ms budget and its architecture are in
    [the frame budget](frame-budget.md). Device oversubscription is the
    worst frame problem: a chapter over the budget slows every pass.
  - **Memory:** the 4070 held its 8 GiB device bar on the route after the
    tier ladder continued past the floor, then memory step 2 (the bias stops
    at the floor, so near detail and the plaques hold) gave some of that
    back. The rtx2060 bars fail (device 6.4 GB against 4.3, host 10 GB
    against 6 GiB); the fixed class is the largest holder (the lighting's
    hit cache, bottom levels, irradiance volume, feedback volume and trace
    scene, and the programs, once per residency); a world is now resident
    once (one mesh region, `SdfMeshRegionStore`, and a second scene of the
    boot world that follows its tiers and shares its meshes), so the fixed
    class is what is left over the bars; every sky-layer session is its own
    residency; host private is 13 to 20 GB.
    The budgets by class and the ordered steps are in
    [streaming and memory](streaming-and-memory.md).
  - **CPU frame thread:** 8 to 12 ms an iteration (capture 4.2 to 4.5,
    record 2.0 to 2.5, pump 1.3 to 2.2, pack 1.5 to 1.8). Eight residencies
    are captured almost every frame whether or not a view renders them
    ([the frame-production plan](frame-production.md)).
  - **City simulation** (`worlds/debug/city.puck`, 1,920 citizens and 100
    vehicles, headless): the quiet RTX 2060 read about 22.5 Hz against 30
    before the `cpu` campaign's first pass, which has not been read there
    since. That pass made a citizen at rest sleep, moved the kit plan into its
    partitions, and cut the per-body walks of the input standings and the
    step's end ([the CPU frame](#the-cpu-frame), item 6, holds what is built
    and what is left). The source watch reads on the host's change
    notification, not on a timer: on the lead machine
    `world.boot.watch-stamp-reads` stood still over 300 ticks. Rules are
    evaluated by change, collision events only for listeners, kit bodies in
    partitions.
  - **The moon:** `world.benchmark run moon` flies the round trip from the
    launch pad through the sky seam to a landing at the moon's pole and
    back, on the ship's own camera, and the painting reaches the pole. The
    moon is lit in the valley's sky by the day both worlds run, the sky
    fades to space with height, and past the seam the seat sees the moon's
    own scene with the ship drawn as it looks. Not continuous yet: the
    valley's exposure blows out above about 1,500 m, the valley drops out
    of view below at the seam, and the crossing stalls
    ([the trip to the moon](valley-and-moons.md#the-trip-to-the-moon)).
  - **Landed:** the frame-production work (one owed capture a frame,
    residencies packed and their uploads recorded side by side) and the GPU
    architecture work are both on the integration branch; their branches are
    deleted.

### The next lead's partners and queue

The owner's direction for the next session: two dedicated partner machines take
the lead machine's graphics bottleneck off it, and the lead relies on them
heavily to validate and benchmark changes quickly, or recruits them for other
work when that serves better. Each is a remote Claude session the lead messages
by name (`SendMessage`; `ListAgents` shows whether it is connected):

| Session | Machine | Use it for |
|---|---|---|
| `puck-mmo-rtx2060-remote` | the RTX 2060 machine | windowed runs and benchmarks against the RTX 2060's own bar (60 fps at 1920 by 1080), look reviews, code review, test and review of a pushed branch |
| `puck-mmo-steam-deck-remote` | the Steam Machine (SteamOS, AMD RDNA 3 through RADV, Vulkan only) | first, bringing Puck's GPU path up on it; then runs and benchmarks on Vulkan, AMD and Linux beside the 2060 |

The Steam Machine is the first machine to run Puck's GPU path on Linux, on AMD
and on RADV (the owner's ruling: the hurdles it meets come first while it
works). Each one it meets (device creation, the window and display seams,
SPIR-V and shader compilation, driver faults, the toolchain on a read-only
root) is an engine or tooling defect fixed at its cause, in the area that owns
it, ahead of anything else the machine is asked to measure; a fix that needs
the lead machine's own work as well gets a lane at once. Its display is an
external 2560 by 1440 panel, not the Deck's own, so its readings are judged
against no device bar until it runs the Deck's native configuration.

On the lead machine, Antigravity is a partner beside Claude's agents (the
owner's ruling, while Codex is unavailable there; the partner machines have only
Claude): its coding lanes are used liberally, because it often brings its own
ideas, and it takes the hazard reviews where a review pays, without a review of
every change. A wave the lead briefs mostly to Claude is a routing lapse to
correct at the next launch.

What worked with a partner this round: hand it a pushed branch and a brief with
the exact checks and conditions, and have it report before and after under the
same conditions with the clock and render scale recorded. A partner pushes only
its own branch; the lead merges. A partner cannot see the text of the owner's
permission prompts. Two habits kept prompting the owner: shell writes to tracked
files (use the edit tool) and computed program names in commands (write program
names literally); both are AGENTS.md working rules now.

The queue, ranked by what limits the bars:

1. **The per-pixel pipeline** (below, and the [frame budget](frame-budget.md)): the gallery's world node is 20 to 27 ms against 16.7 ms whatever content is shown. Measure on a partner with the clock and render scale recorded.
2. **The swap and restart continuity, to verify** (below): a suit swap is a rebinding of resident forms, and a restart pairs groups by what they are and draws stand-ins through their own materials; the lead's runs in the Moth lab decide it.
3. **Memory** (below): the ranked byte audit, none landed.
4. **Constraint solvers follow-ups:** the knapsack counts its best choices and reads another back; what remains is the [assignment's alternative optimum and the compatibility plan's count](state-constraint-planner.md#counting-and-optimising-over-the-same-model), each with the check named there. The lab wing has no free bay left for another door: the assignment lab's stands on a pier between two bays, so another lab needs a second row or a wider wing.
5. **Arithmetic in the right place,** from a review of current main: affine bounds in `RuleBounds` where repeated reads of one value correlate, and units of measure on live state slots and rule parameters, erased before the tick loop.
6. **Tooling:** one observed case is the source watch: a World that watches its sources reloads an edit on its own, and an explicit `world.reload` after it answers "source unchanged", which is true but reads as a failure; the answer should name the loop (`world.iteration` #n) that already took the edit. `world.reload` reports "source unchanged" after some lab edits. A probe over the Moth lab's import closure (a numeric edit to each source, with the compile cache directory named as the World names it) found no edit that moved the composed document without moving the content pin `WorldReloadDoor` compares, so the cause is not in the compile or composition proofs (`CompileInputs`, `WorldCompileSession`, `WorldDefinitionFileSource.TryComposeChainBytes`). What it leaves: an edit to a file no compile reads (a comment, an unused `let`, a document the running World never started), a reload that reads another checkout's file than the one edited, or a file the loaded definition reads beside the document (machine content, voice sets) that the pin does not cover. The next occurrence should record the edited file and whether the importer's compile reads it.
### The gallery frame: where the next push starts

The owner's direction for this push: no more incremental fixes; the next lead
takes the per-pixel pipeline, the swap and lighting hitches and the memory bar
as structural work, from the measured state below. The readings are attribution
on the lead machine's RTX 4070 (D3D12, 2560 by 1421 window, sky pinned at day
0.5, bakes and residency settled, every program specialized); their commits
carry the full figures.

**Read every GPU timing with the clock and the render scale beside it.**

- *Clocks.* Under vsync a light scene lets the driver lower the graphics clock
  until the frame only just makes the interval: the Moth lab ran at about
  1.3 GHz of a 3.1 GHz maximum, the gallery at about 2.9 GHz. Lab
  `world.gpu-timing` figures are therefore inflated roughly twice and sit at
  the frame interval by construction, and a burst of work at a lowered clock
  drops frames while the clock ramps. `world.gpu-timing` records no clock; a
  timing instrument that reads the adapter's clock with each window is a gap to
  fill before more per-pass work is judged, and timing claims go through
  `puck benchmark`, whose report records clocks and refuses a disturbed run.
- *Render scale.* The Moth lab renders with automatic scaling (ceiling about
  0.87, so native size is not measurable there); the gallery renders native.
  Pin the scale (`world.render-scale pin <s>`) and record it with every
  reading. `resolve` and `composite` run at output resolution and do not fall
  with the render scale.

**The gallery's per-pixel cost (native, about 2.9 GHz, ms per frame):**

| Shot | surface | views-filter | views | views-probes | glass (raster, probes, shade) |
|---|---:|---:|---:|---:|---:|
| hall | 2.4 | 2.6 | 6.1 | 1.0 | 0.4, 0.6, 0.8 |
| atrium | 2.4 | 2.6 | 6.5 | 1.0 | 0.3, 0.3, 0.4 |
| toybox | 3.1 | 2.6 | 7.1 | 1.4 | 1.0, 0.8, 1.7 |
| east end | 2.3 | 2.8 | 4.8 | 1.2 | 0.6, 0.5, 0.7 |
| bay (stained glass) | 3.1 | 2.4 | 5.2 | 1.2 | 4.0, 1.2, 4.2 |

`resolve` adds about 3 ms and `composite` about 1 ms at every shot. The world
node is 20 to 27 ms against the 16.7 ms bar. Switching whole gallery modules
off live (`gallery.module <name> off`) moves it by at most about 2 ms, so the
cost is the pipeline's fixed per-pixel work, not content. The code sites, from
reading the kernels: four passes re-read the full-resolution visibility buffer
(surface writes it; views-filter loads a 16 by 16 tile per 8 by 8 group; views
re-reads it per pixel; resolve loads a tile of 12 by 12); views walks the lights
per pixel after a flat per-tile cull; resolve's 8-phase window and tile load
dominated it, not its history taps (a 5-tap history measured no gain), and both
are rebuilt ([reconstruction](frame-budget.md#reconstruction)), unread since; glass
behind the nearest layer was the largest glass cost and is now shared with the
nearest layer. The [frame budget](frame-budget.md) holds the design and steps
this measures against. A fused views and filter pass measured slower (one heavy
kernel lost occupancy across the program-specialized jobs); its work is
preserved on `agy/pixel-views` and is not a design to resume as it stands.

**The suit swap.** A body keeps resident every form its look's selectors can
choose, beside the one it wears (`WorldCreationInstances.Forms.cs`), so a swap
only names another kept form: no registration comes or goes, the program is not
composed again (`WorldCreationInstances.EmissionRevision`) and the bake plans
and bakes nothing; the new form takes the draws the next prepared frame its
groups stand. Forms built of shared parts share their meshes, so a suit costs
what its parts add. The bake work a cold boot still owes runs under the
background budget the frame leaves (`SdfGpuWorkBudget`), and the head's eyes no
longer cut on a moving slot. What a swap still does is the hand-over itself:
two forms' rows restaged, the shadow cascades redrawn for the changed body, and
the clock behaviour above. To verify in the Moth lab
(`worlds/debug/labs/moth.puck`, settled, `moth.suit` cycling through every
form): no `[sdf.mesh-bake] start` line and no program build per swap
(`world.counters sdf.mesh-cache` `groups-baked` and the composition's build
count unchanged), `world.residency` `forms-handed` one more per swap, and frame
times at the bar through the cycle. The cost to read beside it: the dormant
forms' groups and bytes on `world.residency`'s forms line, and the rest pose
the dormant forms write while the body moves. To verify: a session that turns
`world.render-scale auto` on keeps its view's storage at the native ceiling and
prints no `[world.render] allocation-shrink` line unless the device pool is past
its limit, with no GPU stall about 600 frames later.

**Engine flaws seen this round, still open:** the gallery entrance's haze, the
blocky reflection inside its doorway and a floating black blob seen through
it; a shimmer around both glass lifts seen from the tree, unnamed: if a
presented burst from the tree with `world.temporal off` shows it gone, it is
the resolve's eight-frame window at the lifts' thin glass silhouettes (each
jitter phase covers other pixels of glass and of what stands behind), and
otherwise the glass lookup, whose interfaces past the nearest gather afresh at
each frame's jittered receiver; the views reading the irradiance volume's
relights before they finish ([illumination](illumination.md#after-the-gpu-trace)
owes the published table); and a live render-scale change still costs every
view's probe lookup its history, since `sdfProbeHistoryReads` reads the
preceding render's entries only at an equal grid, so each cell gathers afresh
in the frame after any grid change, a likely share of the 70 to 100 ms frame
(unmeasured) and of the floor's shift. The probe histories are moving to one
world-space cache a residency, which ends the grid's part.

**Continuity across a program restart.** A reload or a population change is a program change. A restart pairs each new group with what it is, never with what stood at its selector (`SdfMeshPathBake.Predecessors`: its shape, its emitter's part key, and for a reshaped group its part's predecessor), and every mesh a group draws names its own materials at one offset (`SdfMeshNumbering`), so a stand-in draws the old mesh through the old group's own materials and a group whose palette only moved keeps its meshes with no landing ([the bake reference](../../.claude/skills/rendering/references/mesh-bake.md)). To verify in the Moth lab: the look-stage walls, the floor and the body through `world.reload` of an unchanged document and of an edit to one creation, with captures each frame after the reload; `world.residency`'s `handed` and `ahead` and no hole (`holes` zero) on the floor line. What remains open: a palette whose places move apart inside one creation (an edit reordering its materials) renumbers its groups' meshes, which are out of the frame until their triangle materials land. The fix at that cause is meshes numbered by place with a per-draw material map in the draw records, which changes the mesh library's variants and the store codec, so it goes to the mesh store's owner.

**Memory against the 8 GiB host bar.** A D3D12 device allocation is charged to
the process's commit, so device bytes come off private bytes one for one
(gallery: about 8.5 GiB private, of which about 5.6 GiB driver-mapped device
memory and about 3.2 GiB host memory). Built from a code audit's list, each owing
`host.memory families 0` and `world.residency` readings before and after: a
cascade's glass extinction in one wrapping 32-bit word a channel
(`sdfShadowOpticalAccumulate`; 16 bytes a texel with colour where it held 28); an
anchor no view reads giving its layers back after `SdfWorldShadows.AnchorKeptUploads`
(16 uploads) whatever room the pool shows; the mesh region's 12-byte vertex
(`SdfMeshVertexGrid`, where it held 24); no pooled array on the large-object
heap (`RentedArrays.MaxPooledBytes`, 64 KiB); and every idle job-pool worker
returning its thread heap's free pages (`MemoryAccount.ReturnThreadMemory`).
Still open:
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

### The first lanes

At most two Claude and two Antigravity lanes run at once on the lead machine (AGENTS.md, the owner's ruling). Four campaigns, started together in the first hour, one strongest-judgement lane each (orchestration's roster), with
the two milestones folded into them rather than queued behind them (the
owner's ruling). How they run:

- **Integration.** Each campaign lane merges the integration tip into its branch
  often, and the lead merges a campaign's branch into `lead/next`
  whenever it builds and boots, so the four branches stay close, no work is
  lost and a regression names one campaign.
- **Measurement is the lead's instrument** (the owner's ruling: observations
  that are reliable, quick and never misleading). One `measure` lane builds it
  first, from [the benchmark](benchmark.md): a single quiet-window run that
  takes both backends over the route, the moon round trip, the four-seat
  route and the remote-authority route, and reports frame-time statistics,
  counters, a memory census and captures from every side. The lead runs it
  under an exclusive `puck lease quiet` at the start, whenever a campaign
  says it is near its line, and after each merge batch; campaigns work from
  load-independent counts between windows.
- **The RTX 2060 session is the second judge** (the owner's ruling). It takes
  clean visual captures on its own player install and judges them beside the
  lead's, alongside the city.
- **Release first.** A green validation run, then the push, so the 2060 has a
  consumer baseline from this head before the campaigns move it.

The foundation's own reading of the four (the owner's ruling): the moon trip
is foundational, because it proves how the planet, space and another body
connect and whether memory, CPU and GPU are allocated as they should be; the
gallery's near-black exhibits and the still shimmer are likely foundational
defects, not looks.

0. **`measure`** · the instrument above, landed before the first campaign
   checkpoint.

1. **`gpu-frame`: the GPU frame to 8 ms at 2560 by 1440 on the RTX 4070.**
   Build [the frame budget](frame-budget.md)'s architecture end to end in one
   lane. Built and unread (the `gpu-frame` readings under
   [verification debts](#verification-debts)): the coarse probe lookup, the
   shadow classes ahead of the filter, the samples' air for the resolve, and
   the counts of what the probe slots give up. Left, in
   [the budget's order](frame-budget.md#the-steps): light lists replacing the
   128-light masks; the rest of the resolve's sample record (motion and
   identity); windows allocated by octave; main view storage under 1,000 MiB
   (the stationary window, glass by coverage, the history surface); the
   prefiltered environment and ink's edge search, each after the reading that
   says its share is still over. Success line: the whole route at or under
   10 ms in the quiet window, the look held in motion on both backends; 8 ms
   is the budget it keeps going toward.
   It owns, first, the diagnosis of the gallery's near-black exhibits and the
   8-frame still shimmer ([verification debts](#verification-debts), item 1),
   since its rewrite is judged against the gallery, with the 2060's captures
   as the second judge; and M2's rendering: four views of one world inside
   the 4070's bar.
2. **`memory`: every device inside its bars, and streaming where it pays.**
   One mesh store per presentation, so a mesh any number of residencies name
   is placed once (ends the duplicate debug world and the sky sessions'
   copies); a residency's fixed tables given back when unobserved and woken
   ahead of need; irradiance stored per measured level; the host heap's
   program copies and unnamed tenants; draw rows shed on a refused growth;
   far and unseen content streamed rather than held. Success line: a fresh
   boot under `world.device-profile rtx2060` holds its 4.3 GB device and
   6 GiB host bars on the route with the city painting; the 4070 sits under
   6 GiB device; the player build's four device checks settle (with the
   Vulkan tier misses fixed, which this lane owns since it owns the bake's
   residency and tiers); the next release publishes the player channel.
   It owns M2's residency: four seats on one client hold one world
   resident once however many views show it.
3. **`cpu`: the frame thread under 3 ms and the city's authority at 30 Hz
   with headroom.** One lane over both, since both are the same discipline
   (work proportional to change, off the one thread). Its first pass took the
   authority's half without a GPU grant: [the CPU frame](#the-cpu-frame)'s
   item 6 lists what it built and what is left there, most to least. The
   frame thread's half is untouched and needs a windowed leg to choose and to
   check each step: [the frame-production plan](frame-production.md#what-is-left-of-the-architecture)
   orders it, and `world.counters sdf.captures` over a route chapter says
   which of capture, pack, pump and record a step moves. It leads the
   authority's half: on the RTX 2060's player build the frame thread binds
   the frame, Record and Capture first, and stepping the worlds is a small
   share. Its first step is a frame-thread trace of a settled route on each
   backend (`puck host samples --pid <World> --focus RecordWave --depth 5`,
   the same with `--leaves 3`, and both again for `CaptureFrame`), which any
   session that holds a windowed World can take.
   Success line: the
   frame thread under 3 ms on the route at 2560 by 1440 and in the city
   through its painting; the city's headless authority at 30 Hz on the quiet
   RTX 2060 with the step thread under 60% busy.
   It owns [a multi-seat client](#a-multi-seat-client) (M2), since it
   rewrites the input runtime around seated bodies: four seats on one
   client, each admitted to one remote authority under its own identity,
   with a remote seat's input moving its body (M1).
4. **`moon-trip`: the flight seamless from every perspective.** The moon lit
   in the valley's sky; the pilot's view past the seam correct, with the
   neighbour drawn from the shared mesh store, not a second bake (coordinate
   with `memory`); altitude in the air, so sky, fog and exposure fade from
   blue through the limb to black (the view clock in the plan's gap 5); a
   pilot camera rig the seat takes while it drives a body; boost on a
   scripted tape so a flight is one line.
   Success line: a recorded continuous round trip, pad to moon landing and
   back, presented in motion on D3D12 and Vulkan with no visible seam.
   It owns [a hosted world on a client](#a-hosted-world-on-a-client) (M1):
   a world delivered from another authority shows its text, machines and
   session screens, which the moon on its own authority needs as much as a
   client of the hosted debug world does.

**The city stays with the RTX 2060 session** ([the city plan](city.md),
stage 7 zoned districts, then stage 8 platform-generated sections, then the
perspectives in stage 6). Its engine gaps go to the campaign that owns the
area, not to new lanes.

### The release

The last release run from `main` committed and admitted the hosted world, the
first run to do so, and failed one step later: the public QUIC probe timed
out. Public `/healthz` was answering unhealthy because checkpoint
retention failed, retention failed because the store's role could not delete
blobs, and the role lacked that right because a Template Spec's source had
changed under a version already published. The next push's deploy then refused
because that release's admitted operation still held the group's pending slot,
and the pipeline never finalizes.

Fixed on `lead/creature` since, and not yet deployed:

- A deploy follows whatever its predecessor left
  ([CI](../development/ci.md#world-maintenance-and-recovery)): it accepts an
  admitted release in the write that claims the group, admits a committed one
  first, and abandons or recovers an unfinished one, so no failed release needs
  a hand-run resume. Run 44971428829 showed it working: it began over the
  admitted operation, then refused at qualification because the hosted
  checkpoints predate the irradiance budget's rename.
- A source whose exported state this build cannot decode is reset rather than
  refused (hosted data is scratch): the deploy qualifies and starts the new
  release fresh and records the reset and its reason in the operation's history
  ([CI](../development/ci.md#world-maintenance-and-recovery)). The next push's
  deploy resets the hosted world this way.

- Template Specs `world-silo` 0.0.7 and `public-flex-api` 0.0.6 are published.
  The lead publishes and republishes them in place (AGENTS.md), and
  `puck azure build-infrastructure` refuses a pinned version that differs from
  its source ([CI](../development/ci.md#build-and-validate)).
- A retention failure no longer fails public health (`WorldSiloHost`'s health
  answer); private health still reports it.
- The MCP front's TLS state persists across workers.
- The documentation link the run's link check failed on.

What to do next:

1. Run the bulk window on the head, and produce each backend's cache set for
   the commit being pushed
   ([the player channel](../development/ci.md#the-player-channel) has the two
   commands). `puck world player` now fills every tier and checks each
   target, and it refuses a folder whose check did not settle; Vulkan has not
   run it yet. The bake identity has moved since the last set, so without new
   sets the `player` job holds its publish and names what to run.
2. Read the validation run the last lead started (`gh run list --workflow
   azure.yml --branch lead/creature -L 1`; it ran with `-f deploy=false`
   on the code the head carries, since only documents landed after it). If
   it is red, or the head has gained code, start another:
   `gh workflow run azure.yml --ref lead/creature -f deploy=false`. The
   owner asked for this deploy directly, so a green validation run is enough
   to push; the bulk window may run beside the release rather than before
   it, and step 1's cache sets only hold the `player` job, never the deploy.
3. When that run is green, push `lead/creature` to `main` and
   watch the release to its end. It should deploy, pass the public probe
   (`puck azure test-production` reads the worker's `/healthz` first, so a
   withheld readiness names its reason) and publish the player channel. A red
   step is fixed on `lead/creature` as ordinary work. The hosted dev store is
   scratch and resets at this deploy.
4. Tell the RTX 2060 session to install the release through the launcher from
   the player channel and to run its two legs at 1920 by 1080 on both
   backends: local, and against the hosted authority. Its readings are
   `world.device-profile`, `world.quality`, `world.iteration`, `host.frames`,
   `world.gpu-timing`, `world.rates`, `host.memory` and a `gc-verbose` trace,
   over `world.benchmark run debug`.
5. [Delivery](#delivery-launcher-and-ci) holds what to check on the deployed
   worker afterwards.

### Verification debts

Windowed checks lanes asked for and nobody has run. Run them in one bulk
window on the head: boot each backend once, read every request for that
backend in the one World, and hold new builds while it runs
([tooling caveats](#tooling-caveats)). A packet's own checks stay in the
packet; these are the ones owed now, most valuable first.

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
     `puck lease quiet --wait 600 -- puck benchmark --route debug --backend directx vulkan`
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
     `lane/g5`'s recipe, and the moving-blend bursts over a whole cycle on
     every exhibit.
   - A cold bake per backend from a fresh `--cache-dir`, paused and under
     lockstep, reading the `[sdf.mesh-bake] done` line: its counts are the
     reference the next cache sets are checked against, and the 24 tour
     exhibits' stored meshes are audited from it
     ([bake detail](#bake-detail)).
9. **`gpu-frame`: the frame budget's built steps, unread.** One windowed World
   a backend at 2560 by 1440 with `--debug-layers`, bakes and lighting
   settled, `world.cadence off`, `world.rates off`, `world.gpu-timing on`:
   - `world.gpu-timing` at the stage standing, at the hall's level 0 and on
     the lawn, then over `world.benchmark run debug`: `sdf.world$surface`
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
10. **Two render-graph laws wait on one run each.** `SdfWorldPassesLawTests`
    holds both, and each fails on the head after the plan changes of the GPU
    leap, with a cause no reading has named:
    - `CadenceRunsExactlyTheChangedClass(palette, both)`: the cadence
      assertion in its `Cadence` file fails.
    - `PickingCopiesOnePixelOnlyOnDemandAndWaitsForCompletion`: three copies
      where none was asked for.

    Run them by `--filter-method`, with
    `AMovingPointerGetsAnAnswerEveryRoundTripWithOneCopyInFlight` beside the
    picking law, and read the failing assertion before changing either.
11. **`SdfWorldPassesLawTests` run whole: one re-run owed.** A rig whose
    irradiance volume never settled used to fail about fifty laws and leave the
    process holding about 15 GB. The stuck term was `worker`: the probe scene's
    root was never uploaded while views stood, which
    `SdfWorldPasses.StageOwedCopies` now stages. `TemporalRig` releases its
    residencies, runtime and feed when its constructor throws, so a failing law
    no longer leaves native storage held. Run the class once under
    `puck lease heavy` and read what still fails; a law that still waits out a
    volume names its cause in the `settling=` term of `world.probe`.

### Tooling caveats

What this session met on the lead machine; each is true until the named fix.

- **The installed global `puck` is stale.** It speaks lease protocol 4 and the
  tree is at 5 (`CliLease.Protocol`), so it is refused at the lease root. Run
  `dotnet src/Puck.Cli/bin/Release/net11.0/Puck.Cli.dll <verb>` from a CLI
  built at the tip, or reinstall the tool
  ([contributing](../development/contributing.md#setting-up-a-machine)).
- **The Azure verbs are an extension.** Install it after a change to it:
  `dotnet publish src/Puck.Cli.Azure -c Release -o extensions/Puck.Cli.Azure`.
- **Windowed Worlds share the machine by their own measured need.** The admission
  profile (kind, backend, warm or cold mesh store) and the shared GPU lease are
  in, and two warm windowed Worlds beside each other are awaiting the lead's
  windowed check ([the admission check](#cli-and-lease-machinery)). Until it
  passes, grant no lane a window unless seeing is its work, and run the rest in
  the bulk window.
- **Local Bicep is older than CI's.** A Bicep build that passes locally can
  differ from CI's; CI's result decides.

## Next

Ranked whole by the owner's rule for this effort. First come the structural
bounds that keep the frame bar and the memory bar from being met. Interleaved
with them, and never starved, comes the development and testing the MMO work
needs, which is also how the performance work is measured and proved in the
topology that matters. Then come the places and features, each chosen as much
for what it stresses as for what it adds. Where a system's shape is the limit,
its item names the replacement (AGENTS.md, "Change is the default"). Work
whose correctness rests on an invariant is designed and reviewed before code
([orchestration](../../.claude/skills/orchestration/SKILL.md)).

Two milestones the owner set run through the list, and an item that serves
one says so:

- **M1: the debug world is hosted on Azure and the RTX 2060 plays in it as a
  consumer.** It is met when a release installed through the launcher joins
  the hosted authority, shows the whole debug world there and meets the
  2060's own bars.
- **M2: four-player split screen on the RTX 4070, all four seats joined to
  one remote host.** It is met when one client process carries four seats,
  each admitted to the same remote authority under its own identity, and the
  four views together hold the 4070's frame bar.

**The current focus** (the owner's ruling, which overrides the order below until the owner changes it): the engine's
flaws and performance, with the avatar's module work and the state system's solvers, which they are tied to. The visual
pass waits; no pairing session runs on the RTX 4070 for now.

**The owner's order for the next session.** The owner set it in the session that closed the foundation campaign.
The owner sequenced it on the next session's start: item 4 runs on the RTX 4070 first, item 2 on the RTX 2060 beside it, then
item 3 with the board games' performance and memory solved; item 1 starts only after that, and item 5 waits.

1. [high] [The gallery's visual pass](visual-pass.md): rapid visual feedback in quick bursts on the RTX 4070, with
   an authoring wall handed to a lane. In order: the tree's pathing and feel, then foliage, planters and decorations,
   then the netting, a climbing wall and the windows. The stations are left alone.
2. [high] The rendering walls the pass already knows ([the visual pass](visual-pass.md#walls-already-known)), on
   the RTX 2060 machine:
   - glass washing out, and the stair-stepped reflection streaks across glass, floors and piers;
   - coloured light through glass;
   - emitters too weak at night;
   - the haze, the black smudge and the pier blotches.
3. [high] [Card tables in the board game room](#card-tables-in-the-board-game-room): physical cards on the holodeck,
   and the twelve stations' set's dearest lines (that packet's items).
4. [medium] The verification still owed from that session:
   - the affine bounds lane's laws and its review-only skip review (`SdfMeshPathBake.Classify`, `FixedAffineForms`);
   - a long sampled `puck test` run, to see whether the multi-GB growth the RTX 2060 measured survives the
     search-restart fix (chess-tests 10.4 GB and freecell-tests 6.1 GB before it; the live worlds hold flat);
   - the SDF field views, automatic relief (`worlds/debug/shade-relief-checks.puck`) and the cleanup lane's deliberate
     look changes (valley relief masks, grouped trees, the gallery canopy's limbs), each seen live;
   - a Vulkan boot of the batch.
5. [medium] Unlanded branches to decide:
   - `lane/moth-suit`, `lane/moth-pilot` and `lane/swallow-7`: stopped by the owner; still in creation frame v1, so
     each needs `puck migrate frame` before it can land;
   - `lane/companion-v1`, `lane/g5` and `lane/toon-3`: older;
   - the RTX 2060's `test/2060-*` capture branches, which are not meant to merge.

**The bounds on the bars.** The route's frame-thread trace
([verification debts](#verification-debts), item 2) orders the remaining CPU work.

1. [high] [The CPU frame](#the-cpu-frame): the authority's step leaves the
   frame thread. A design memo first, since it touches determinism.
4. [high] [The CPU frame](#the-cpu-frame): presentation queries stop
   interpreting the field on the CPU. A design memo first.
5. [high] [The CPU frame](#the-cpu-frame): background garbage leaves the
   shared heap, and a `gc-verbose` trace decides the collector's settings.
6. [high] [Memory](#memory-on-the-deck-tier): the RTX 2060 holds about twice
   its host bar, and the RTX 4070 is past its own. The large tenants move to
   owned storage under the one account, and a program's field splits from
   its appearance.

**Interleaved: what the MMO work needs in order to be built, tested and
measured.**

7. [high, M1] [Delivery](#delivery-launcher-and-ci):
   [the release](#the-release), then the RTX 2060's hosted leg, the first
   reading of either bar against a hosted authority.
8. [high, M1] [A hosted world on a client](#a-hosted-world-on-a-client): a
   world delivered from another authority shows no text, no machines and no
   session screens, and a remote seat's input does not move its body. Until
   both are closed the 2060 would join a debug world whose paintings, press,
   cabinets and chess screens are blank.
9. [high, M1] [The player build's cache sets](#the-player-builds-cache-sets):
   the whole cache and the stored-only draw are built, and a complete set of
   both backends and both targets is produced; its push and the RTX 2060's own
   boots are owed.
10. [high, M2] [A multi-seat client](#a-multi-seat-client): the design memo
    to the owner's direction, before any code.
11. [high] [The debug world at MMO scale](#the-debug-world-at-mmo-scale): the
    verb that connects a crowd of bot peers, which measures replication and
    egress. Beside it, [replication](replication.md#the-build-order)'s step
    1, the generated records, which is also
    [code size](code-size.md#the-build-order)'s step 3.
12. [high] [CLI and lease machinery](#cli-and-lease-machinery): windowed
    admission and the GPU lease, which cost lanes hours and left their work
    unverified; then one built CLI
    ([the authoring loop](iteration/authoring-loop.md#build-order)'s step 9),
    which ends the stale global tool.

**Then, each chosen for what it stresses.**

13. [high] [The debug world at MMO scale](#the-debug-world-at-mmo-scale): the
    town, a moon on another authority, and live authoring on the hosted
    world.
14. [high] [The visual bar](#the-visual-bar)'s engine gaps, each ahead of any
    look lane that would sculpt around it: the water's gaps 5, 6 and 9
    ([water](#water)), the terrain pass's steps
    ([the valley's terrain](#the-valleys-terrain)), the contour rule and the
    moving cutter ([bake detail](#bake-detail)). They compete for the same
    rendering lanes and run in the order written here (the lead's decision).
15. [high] [Temporal](#temporal-shimmer-and-cadence-flicker): a still view
    shimmers on an 8-frame cycle. The fix is the reconstruction's
    ([rendering P15](rendering.md#p15--temporal-reconstruction)): a jitter
    period that follows the render scale and history clipped by variance.
16. [high] [Bake proportional to change](#bake-proportional-to-change): the
    bake samples a dense lattice in about twenty round trips a group. Its
    replacement is sampling in one round trip a stage from one root-search
    source, with coarse-to-fine pruning; the CPU-stage cuts follow it.
17. [high, before the hosted world admits players] [Security review](#security-review):
    the write door's remaining leaks, then
    [disclosure](disclosure.md#the-build-order)'s next steps and what
    [rule faults](rule-faults.md) lists as not built.
18. [high] [Edit to running](#edit-to-running-hot-reload-and-boot):
    [the authoring loop](iteration/authoring-loop.md#build-order)'s step 5.
19. [high] [Residency and streaming](#residency-and-streaming):
    [the streaming plan](streaming-and-memory.md#the-build-order)'s next step,
    and the mesh region's growth without a second buffer on Vulkan.
20. [high] [Lighting and GI](#lighting-and-gi): emitters
    integrated over their solid angle, then what the GPU trace still owes
    under a moving sun.
21. [high] [Refactoring campaign](#refactoring-campaign) and
    [code size](code-size.md#the-build-order): the generator families, as
    parallel lanes beside everything above.
22. [high] [The benchmark](#the-benchmark): a route against a remote
    authority and a four-seat route, without which neither milestone has a
    verdict; then stage 4's remainder.
23. [high] [Transfers, federation and server](#transfers-federation-and-server),
    [dense landscapes](#dense-landscapes), [transmission](transmission.md)
    and [test runner and replay](#test-runner-and-replay) (the body's write
    door from step D5), each at its plan's next step.
24. [medium] [Collision versus drawn mesh](#collision-versus-drawn-mesh),
    [certified field contact](#certified-field-contact),
    [language and authoring](#language-and-authoring) and
    [author leaks to the standard](#author-leaks-to-the-standard).
25. Then, by ordinary priority:
    [the port](#port-the-experimental-worlds-missing-features),
    [rigid bodies](#rigid-bodies-and-physics),
    [MCP](#mcp-and-the-operator-attachment),
    [sweep](#sweep-and-visual-checks), [card tables](#card-tables-in-the-board-game-room),
    [debug tools](#debug-tools) and [depth of field](#depth-of-field).

## Beside the queue

Unranked work that runs next to the queue. Read-only and headless work runs
beside the GPU-bound lanes. The windowed checks owed are
[the hand-off's list](#verification-debts).

**Reviews owed**, findings-only, each by another family than its author, on
landed work in the review-only classes of
[hazards](../development/hazards.md#silent-invariants):

- The demand tiers' cache identity and publication
  ([memo](bake-demand-tiers.md)): an invariant kept by convention.
- The exposure readback's slot lifetime (`RenderGraphSlotResults` to
  `SdfViewExposures.Publish`): GPU fences and resource lifetimes.
- The tour's withhold: a frame held for lighting is withheld and the lighting
  drains on the frame's thread (`SdfWorldPasses.WithheldOf`,
  `SdfGpuWork.Drive`), a wait across threads.
- The hub plan's [durable images](hub-and-saves.md#durable-images) section, a
  design review before its step H7a.
- The temporal reconstruction, a cross-family renderer review
  ([sweep](#sweep-and-visual-checks)).
- What a node commits when it hands a frame over. A deferred submission that
  never reaches the queue is rolled back at the hand-over's settle
  (`ShaderPipelineRenderNode.SettleHandOver`); whether every commit a package
  makes on submission rides that checkpoint (the far cascade's camera, the
  preview, armed captures, the residency's upload ring) has not been read by
  another family. The two backends' fenced submit flows are also one flow
  written twice beside `GpuSubmissionBatch`.
- The ray-query acceleration structures' lifetimes
  (`SdfMeshProbeGpuWork`'s ray path): GPU resource lifetimes under a rebuild
  and a device loss.
- Area fix passes owed: the dense-landscapes packet's code, and the
  reserved-component packing and pattern filtering in it.

**Measurement requests** for one quiet window, with no other lane building or
running a World. A tip-only reading runs
`puck lease quiet --wait 600 -- puck bench frames …`
([reference](../reference/cli.md#puck-bench-frames)); a before-and-after pair
is filed with `puck measure`.

- The frozen glass-shadow falls and meadow-rates requests wait on the
  streaming plan's step 4, which rebuilds the `world.wait residency` that
  refuses them; freeze the affected World builds again after it. A longer
  harness wait does not establish residency.
- The Steam Deck's frame-bar reading, which the [rendering plan](rendering.md)
  still owes and which waits for a Linux player build.
- The cold bake against the one-minute figure,
  `bench startup worlds/debug --bake --backend <backend>` through
  `puck measure`, and the cold-bake pause comparison, at least three
  alternating runs with collections read from the trace. The cold-bake
  measurement harness itself fails first
  ([CLI](#cli-and-lease-machinery)).
- The field-query counts ([frame-time findings](#other-frame-time-findings)),
  and the gen2 count and pause per 45 s settled, standing and walking.
- The shade matrix's remaining device rows (author shaders step 2) and the
  cascades' exit-layer frame time ([lighting](#lighting-and-gi)).
- The views pass and the relight's local part against an EV 7 exposure floor
  ([lighting](#lighting-and-gi)).
- The slow-present reading (`world.target 10`, then 5, then 20, from a cold
  store, both backends), as
  [step 3's check](streaming-and-memory.md#step-3-one-reservation) states
  what each should show.

**The creation frame migration retires** once no branch holds a
`puck.creation.v1` creation (the unlanded branches below and every lane begun
before the engine frame landed run `puck migrate frame worlds` after merging):
delete `CreationFrameMigration`, its registration in `PuckMigrations`,
`CreationDocument.RetiredSchema` and the refusal `CreationCanonicalizer.Validate`
gives it, and [puck-dsl](../../.claude/skills/puck-dsl/SKILL.md#the-creation-frame-migration)'s
section.

**Unlanded branches on origin**, each kept on purpose:

| Branch | Holds | Waits for |
|---|---|---|
| `lane/g5` | G5, the occlusion-aware rate floor; every review finding answered | a merge of the integration tip, then its windowed recipe |
| `lane/toon-3` | the third cel model (a form normal per pixel, the shade side restored from the continuous diffuse) | prior art for the cel treatment's shade side ([the visual bar](#the-visual-bar)); its `world.toon off` fix is on the integration branch |
| `lane/moth-suit` | the suited Moth's rebuild and the shared head | the owner's pair session |
| `lane/moth-pilot` | the off-suit pilot; `worlds/standard/turns.puck` | the owner's pair session |
| `lane/swallow-7` | the swallow rebuilt to a cited reference document | the owner's pair session |
| `lane/companion-v1` | prior art for the custody protocol's steps 9 and 10 ([transfers](#transfers-federation-and-server)) | step 9 porting it |
| `test/2060-local` | the RTX 2060's local run of the prerelease player build: its report, logs, `run.json` files and a `gc-verbose` trace | the readings on the head that supersede it |

## Owner decisions

Every call that waits on the owner: what the engine should do, and the
owner-only actions. How a world looks is its authors' (AGENTS.md, "Authors
rule"), so a look value is not a call: [the rendering research page](rendering-research.md#looks-are-authored)
names where each is authored. The owner corrects the debug world's looks as
its art lead, in the sittings below, and no step waits for a sitting. An
engineering call is the lead's and sits in its packet as a "Decide" line.

Owner-only actions:

- **Pushing `main`** is the owner's, with the standing exception that the
  lead pushes the integration branch after a green bulk window and a green
  validation run (AGENTS.md). The
  [security review](#security-review)'s remainder blocks admitting players to
  the hosted world, not a development deploy.
- **Reporting the .NET 11 JIT GC-hole** to dotnet/runtime, with the BCL-only
  reproduction ([delivery](#delivery-launcher-and-ci)).
- **An Azure OpenAI chat and embedding deployment**, which real-model runs of
  the agent harness and embeddings need
  ([debug world content](#debug-world-content)).
- **Restoring test requirements** and the suite's keep-list: which of the
  deleted guards over non-code files return, if any
  ([tests](#tests-suspended)).
- **Calling for qualification**, which returns the
  [quarantined gates](#quarantined-gates).
- **Hardware for the rendering measurements**: a Steam Deck and an HDR
  display, once the engine meets both bars on the RTX 4070. No fundamental
  work waits for them
  ([rendering research](rendering-research.md#the-bars-and-the-budget)).
- **Playing with real devices.** Every agent's World boots with
  `--devices none`, so two wired capabilities have only been read, not felt:
  the press's keyboard lamps and the bard's pad pulse on the beat. Both show
  in a World the owner starts with `--devices all`.

Sittings, each the owner's eye on a running World:

- The Moth and the swallow, in a pair session; its agenda is
  [the visual bar](#the-visual-bar)'s pair-session item. Within it: gloves or
  bare hands on the off-suit pilot (sheet 04 draws gloves).
- The outdoor lighting direction: sky colour and fill, sun colour and height,
  shadow softness and haze ([lighting](#lighting-and-gi)).
- Feel: the Moth's walk, run, turn and lean values, the dash, first person in
  the lift and stairwell ([motion](#dual-stick-play-and-the-moths-motion)).
- Looks: the faerie; the board room and the card tables, the card faces
  included; the lift panel and reach boxes; the gallery inspection lever's
  values; the glass exhibit on both backends; whether `motion-pulse` reads
  right now that its petals and core blend in their own groups; the bloom's
  scatter of 0.04 and radius of 0.08; how strongly distance fades toward blue
  ([terrain pass](terrain-pass.md#risks-and-owner-calls)).

Open calls, each with its sides:

- **The mirror construct.** G16 as recorded: each limb a template over `side`,
  with nothing new in the language. Or the
  [modeling authoring plan](modeling-authoring.md)'s `mirror` block, lowered
  through `CreationMirror`, on the evidence that three lanes hand-mirrored three
  creatures; it would supersede G16. It rides on the owner's review of that
  plan, which comes before its slices are dispatched.
- **Which of the Moth's halves is right** where they do not mirror: the right
  back pod's 40 parts (ids 1200 to 1240) are rotated differently from the left
  pod's (1100 to 1140), and `sideLock`'s position and
  `kneeGuard`'s profile differ. Either construct above then mirrors the chosen
  half.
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
- **Transmission's looks and the Steam Deck's budgets**, each with the
  design's choice first ([the plan's calls](transmission.md#the-owners-calls)).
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

### The CPU frame

Owner: the lead; a strongest-judgement lane (orchestration's roster) designs
items 1 and 4, and each design's one review, where one pays, runs beside the
build; specialists build · high · Next: the frame-thread
trace on the integration head ([verification debts](#verification-debts),
item 2), which orders items 1 to 3. The two design lanes start beside it.

Both machines are CPU-bound. `HostLoop.Run` steps the world
(`FixedStepPump.Advance`) and then produces the frame on the same thread, so a
frame costs the tick plus the produce, a slow frame owes more steps, and the
next frame is slower again. Five replacements change that shape. The cuts in
[frame-time findings](#other-frame-time-findings) that tune what these replace
wait behind them.

The clean window on both machines read the GPU as the binding limit and the
frame thread as scaling with the worlds and views a client holds. The CPU
frame and the GPU frame are now one design,
[the whole frame as one architecture](frame-production.md#the-whole-frame-as-one-architecture),
whose [remainder](frame-production.md#what-is-left-of-the-architecture) orders
what is left: the main view in motion, cadence by motion and pooled storage
for secondary views, the motion kernel, the view atlas, the pipeline with its
camera latch, and Vulkan's capture copy and record fork.

1. **The authority's step leaves the frame thread.** The in-process authority
   steps on a thread of its own and the frame presents the latest completed
   tick, as a client of a remote authority already does. A frame then costs
   the longer of the tick and the produce, not their sum.
   [The design](tick-thread.md) states the invariant (a tick executes from
   input the loop closed before handing it over, and the loop reads the
   authority only between a collect and the next hand-off, so no thread
   timing can change simulation state, AGENTS.md rule 4), what enforces it,
   every frame-thread reader and where it moves, and the input-to-display
   budget ([the pipelining decision](../decisions/rendering.md#the-pipeline-foundation)).
   The memo is reviewed and its findings answered. The frame cannot run
   beside the tick until it reads no live authority state, so
   [its steps](tick-thread.md#the-steps) come in three stages, and the second
   stage's steps (the outbox, a delivered document bound to its sink's values,
   adjacency in prepare, the link, presentation out of the composition root)
   can run in separate lanes. All three stages are built: every authority
   tick executes on the host's step thread, the frame reads the authority
   only through what a collect delivered or published, and a host that paces
   to the wall clock waits for no tick: every other world's tick goes to the
   step thread as one wave, run in parallel on the job pool
   ([waves](tick-thread.md#waves)), and a burst's later steps begin after
   produce ([H6](tick-thread.md#the-reviews-findings), amended). Left: the
   lead's readings of frame time and input-to-display time on the route
   ([what the lead measures](tick-thread.md#what-the-lead-measures)), and
   `host.frames` reporting the step thread's allocations beside the tick
   lane. Check: `host.frames` shows the step outside the frame's interval on
   the route, and `world.counters world.tick` shows `pump-waits` near zero
   per `host-steps`.
4. **Presentation queries stop interpreting the field on the CPU.** The
   creation effectors' surface probes (`WorldCreationInstances.ApplyEffectors`)
   and the chase camera's clearance march (`WorldCameraClearance.March`) walk
   `SdfFieldEvaluator`, and the clearance keeps a whole CPU evaluator alive
   for it. [The design](field-queries.md) weighs a GPU batch answered a frame
   late against the CPU and chooses the CPU. Its first part is built: the
   presentation field is a regional evaluator, which walks the chains that can
   change the field in the cube its sample lies in and answers what the plain
   evaluator answers, to the bit. Its second part is built for the gradient: a wide reader in double precision and
   vector width, lowered from shared definitions, answers a normal's six taps as one walk and never decides a hit;
   lattice fills and the noises in vector width remain. These are presentation queries;
   the simulation's fixed-point contact is not moved. Check: the design's
   [build order](field-queries.md#build-order), step by step, with
   `world.counters world.field-queries`, `sdf.point` and `sdf.regions` and the
   frame thread's share in the trace, and the feet captures of the
   verification debts unchanged. At scale: a town's feet are hundreds of
   probes a frame over a field as large as the zone, so a query's cost has to
   follow the neighbourhood, not the world.
5. **Background garbage leaves the shared heap.** Built for steady play and the
   bake's scratch: steady frames, worn-look swaps and first-program restarts
   allocate nothing on the frame thread once warm; contour lattices, refined
   cell maps, dual-contour block lists, cluster partitioning, chunk binning,
   contour projection and mesh-store encoding take the native allocator
   (`OwnedBuffer`, `OwnedLongMap`, `RentedMemoryStream`); and `Puck.World` runs
   workstation background GC with `ConserveMemory` unset rather than forcing
   blocking LOH compactions. Remaining: [the cold-bake churn list](#engine-job-system)
   and the `gc-verbose` trace check on the lead's machine during a cold bake,
   read by generation and by allocating thread.
6. **A tick costs what changed.** Built: a Level firing that changed nothing
   is not fired again until a row it reads or writes or a host fact it
   observes moves
   ([keep a Level firing](../reference/state/analysis.md#keep-a-level-firing-that-changed-nothing)),
   a row that is changed and changed back within a tick keeps its readers'
   verdicts (`StateArena.RowContent`), and a literal seat's channel, pointer
   and board facts and the resting census are versioned by the value they
   answer. `host.frames` prints the tick's named parts, and
   `world.budget.rules --spent` each rule's `settled=` and `armed=`.

   Built for a crowd: a body whose producer is at rest sleeps
   (`WorldPopulation`'s `ProducerRests`), so a citizen standing where its
   errand sent it costs a tick nothing; the kit plan is a fork of its own
   (`KitPhase.Plan`) with a serial settlement, and a sleeper nothing wakes is
   passed by; an accepted step closes its restore point before its settlement
   writes; a program standing asks the grant table by version
   (`WorldGrants.InputFactsVersion`); the step's end drains a body's register
   writes only when one was marked. Left for a crowd, largest first as the
   lead machine's samples attribute the city's tick (never timings):
   - **Every world's tick still walks its bodies several times.** The rule
     host's fact derivation compares every awake body about twice a tick and
     reads every value fact again each time; the debug world's companion asks
     `nearest` over a row that tags every slot, a walk of every body per
     derivation (`WorldRuleHost.ResolveNearestBody`, which wants a spatial
     query), and the walk repeats on every fact derivation, thirteen a tick
     in the debug world, since a derivation that finds the bodies stale reads
     every watched value again (`WorldRuleHost.DeriveValues`): a value that
     reads bodies only by position needs reading again only when a
     candidate's pose or liveness moved, which the walk of the candidates
     beneath it already learns. The region pass tests every changed body against every place,
     and a region that moves tests every slot (`WorldEventFeed.CollectRegions`).
     A world a painting observes delivers every body to that session each
     tick (`WorldSessionSink.DeliverSnapshot`). Check: `world.tick.fact-slots`,
     `world.tick.nearest-cells` and `world.events.region-body-tests` a tick
     fall toward the bodies that moved.
   - **The input standings are still walked.** `RefreshPermissions` and
     `TrySynchronize` visit every producer-driven body's owner about three
     times a tick, each a handful of reads now. One gate over every source a
     standing reads would skip the walk while nothing moved: the grant table's
     version is built; the population's facts (a slot's body, source, kit
     signature, channel table, generation and human occupancy) need one
     version moved at their setters, the selector rows the arena's row
     versions, and the owner's own epoch and producer an invalidation where
     the runtime changes them (`RecordProgramStanding` and every
     `standing.Valid = false`). Nothing verifies a skipped standing yet, and
     a missed door would replay identically, so the gate lands with a mode
     that walks in full beside it and refuses a disagreement. In the headless
     debug world the walks cost no sample (`puck host samples --focus
     WorldInputRuntime.RefreshPermissions` and `TrySynchronize`: 0 of
     `WorldTick.StepCore`'s 255 over 12 s), about 80 refreshes and 40
     synchronizations a tick, all but 6 standing; the city is where it pays.
     Check: `world.tick.input-refreshes-standing` and
     `input-synchronizations-standing` a tick fall to zero in a still town.
   - **A producer's changed image still passes the whole admission.** About
     70 to 330 a tick in the city: the producer's batch is built, folded and
     checked against itself and its axis samples enter a history nothing
     reads. The history is state, so the answer is a history kept only where
     a pattern, a crossing or a rule can read it.
   - **The step still saves its input images.** Every producer-driven step
     stages and takes its one-tick images under the restore point, which
     copies the input images aside (`physics.bodies.step-saved-bytes`, about
     a megabyte a tick in the city). A refused step clears those images
     anyway, so taking them before the restore point opens saves nothing
     else; the durable input's own writes of the submitted image need the
     same order first.
   - **A leader's stream still composes per tick, and every follower still
     takes a record.** The sessions of one authority disclosed alike share
     one image (`WorldImageClasses`): one leader's stream composes and its
     mirror applies each snapshot, and each follower's stream delivers
     nothing while its observer presents the leader's mirror
     (`WorldSessionMirror.Presented`). Left on the host thread: the hub still
     records the tick's snapshot for every session sink, followers included
     (`WorldOutputHub.RecordSnapshot`, a loan each), since a session sink is
     not inline and is judged only when the collect replays it; a sink judged
     to follow at the fan-out would take no record. Left in presentation: the
     binder builds one scene per session even where sessions present one
     mirror. Check: `world.boot.session-entries-delivered` and
     `session-cells-delivered` a tick fall to one stream per authority and
     class, `session-snapshots-followed` counts the rest, and `outbox-records`
     a tick for the followers once they take none.

   Left, in the order the debug world spends them:
   - **An arm that would change nothing.** A Level rule that poses a body every
     tick (`poseCell` holding a cursor or a lift car in place) queues an arm on
     every firing, so it never settles, and each firing makes the host derive
     every population slot's facts again. The arm's delivery has to be able to
     answer that it found the body already as it would leave it, with the body
     state it compared (pose, velocity, rest) named as host facts in the firing
     schedule; the pose version covers the first of those only. Check:
     `world.budget.rules --spent` shows `armed=` fall to the firings that moved
     a body, and `world.tick.fact-derives` a tick falls with it.
   - **Fact derivation on the slot notes.** `WorldRuleHost.DeriveFacts`
     compares every population slot each time host state may have moved; it
     becomes the slots written ([the body state door](body-state-door.md), its
     followers step).
   - **A scoped replay's fold.** An active scope folds every one of its bodies
     on every tick and encodes six sections with no compare
     (`WorldPopulation.AppendContinuationHash`); the body state door's entry
     and reader step makes a parked slot encode nothing.
   - **The step's restore snapshot.** Built for the sections behind holders:
     a step opens a restore point on the body's binding
     (`SlotBinding.BeginRestore`), each holder keeps its value when the step
     first writes it, and the step's unconditional writers compare first
     (`physics.bodies.step-saves` and `step-saved-bytes` count what is still
     copied). Left: `WorldBody.CaptureMotion` still copies the pose, motion,
     clocks, program, tape and registers eagerly, until
     [the body state door](body-state-door.md) moves them behind holders; and
     the staged producer image is written and cleared once a step, so the
     input images are saved on every producer-driven step.
   - **A sweep's unmoved bindings.** A row sweep whose bindings read a
     placement's pose is swept whole whenever any placement's inhabitant moves
     (`RuleDueList` keeps per-binding dues for body sweeps only), so each
     binding still pays its version check.
   - **Host-owned field rows.** A rule that folds a field lattice's rows
     (`WorldHostOwnedCellOperand`) is volatile, so it fires every tick whether
     or not the lattice moved; a lattice row needs a version the host can
     answer.

   At scale: a zone's rule cost follows what its players touched this tick,
   not how many rules and tables it holds.
7. **A world is produced by its own job, and only for a frame that shows
   it.** A client holds a residency for every world a painting, a screen or
   its sky shows, and the frame thread captured, packed and uploaded each of
   them in turn on every frame, shown or not, because a residency whose
   lighting settles owes a minimum and a day that turns never stops settling
   it. [The plan](frame-production.md) states the rule, the invariant the
   forks rest on and the options weighed, a pipeline across frames among them.
   Built: a paced frame serves at most one residency minimum, readers request
   captures at their scheduled cadence, and the captured residencies pack and
   record their uploads as forks of the job pool with a residency a partition.
   Routed compositions pack transforms and draw journals on the pool between
   serial preparation and filming. Mesh compaction marks only rows that
   reference moved meshes, using the same index for every residency.
   One fork records a frame ([as built](frame-production.md#one-fork-records-a-frame)).
   So does a pump that visits only the residencies whose work moved. Left: the
   pipeline across frames, if the host world's chain still bounds a frame. Check:
   `world.counters sdf.captures` across a benchmark chapter,
   `run` a frame against `held`, with `packed-on-worker` and
   `uploaded-on-worker`, beside `host.frames`' capture and pack parts. At
   scale: a hub of a dozen worlds costs the frame the worlds on screen.

### The player build's cache sets

Owner: delivery with rendering · high, M1 · Next: the cache sets for the next
release ([the release](#the-release), step 1), then the RTX 2060's boots of
that release, which are the first reading of this on the consumer.
[The plan](runtime-and-delivery.md#the-player-build-and-its-channel) owns the
steps; this packet holds what is unread and what the plan does not own.

A player can bake what its cache lacks (AGENTS.md, the bars; the owner's ruling corrected an earlier overstatement); a cache set is its warm start. The RTX 2060's local run
of a prerelease player build baked throughout, because the producer had
stored one tier of each mesh. The replacement is built: the producer fills
every tier (`SdfMeshCachePolicy.Ladder`), a player's build starts from its
stored tiers and bakes only what they lack, on its play bar
(`SdfMeshCachePolicy.Stored`, a warm start by the owner's ruling), and `puck
world player` refuses a folder only when a check boot did not settle: a tier a
check missed is baked by that boot and listed under the record's
`cacheMisses`.

- [high] Both backends' fills and all four target checks
  (`rtx2060@1920x1080`, `rtx4070@2560x1440`) have run complete on the RTX
  4070, settling at every authored place with no tier missed but live ones.
  Owed: that set written to the deployment's storage (`puck world caches
  produce <folder> --host azure`, the lead's, once the producing account can
  write there), then the 2060 itself, at rest and over the route, reading
  `world.counters sdf.mesh-cache` at the end. Check:
  `rungs-missed` less `rungs-missed-live` is zero and every group baked is
  geometry a rule made. A check that does not settle names what holds each
  bake in `player.json`'s `unsettled` (`SdfMeshPathBake.DescribeUnsettled`),
  and one that misses names each tier in its `missed` list.
- [medium] One cache set for both backends would halve the fill and the
  shipped bytes: the mesh bake identity hashes each backend's kernel bytecode
  (`SdfMeshBakeIdentity`), so the same HLSL compiled to DXIL and to SPIR-V
  names two sets of the same meshes. Naming a set by the kernels' source and
  compiler would let one fill serve both, if the two backends' bakes agree
  within the still tolerance; measure that on one world before changing the
  identity. Owner: rendering, with delivery.
- [medium] The fill cannot yet run on a CPU-only runner: WARP runs the same
  DXIL, so its identity matches, but the fill boots a window and bakes at a
  software rasterizer's pace. It needs a device-holding boot without a window
  and a bake fast enough that a whole ladder fits a CI job.
- [medium · unconfirmed] One Direct3D 12 fill and one 2060 check of the
  run before the complete one lost the device with
  `DXGI_ERROR_INVALID_CALL` (no breadcrumb; first seen at
  `SdfMeshOcclusion.EnsureBuffers`' `CreatePlacedResource`), each while
  another lane's World held nearly all of the GPU's memory. Two boots under
  `--debug-layers basic` through the same places reported no error, so the
  call is unnamed. A loss's teardown no longer throws from
  `DirectXGpuMappedBuffer.Dispose`. Check: a Direct3D 12 player build beside a
  World holding most of the GPU's memory, under `--debug-layers basic`.
- [medium] Not yet run under the stored policy: the benchmark route, and the
  launcher's install and update of a build that carries a whole set.
- [medium] A tick-locked fill never settles in a running world: its frame
  stays withheld for its meshes after every ladder is whole
  (`SdfWorldResidency.MeshesPending`), so the fill runs at the frame budget's
  pace, several times slower than a paused, tick-locked bake. Let the fill
  end when its ladders are whole. Under the ladder policy `world.wait ready`
  also times out.
- [high] The rim slope by the glacier draws as large flat facets up close on
  every build, not only the RTX 2060's player build: a developer build under
  the demand policy (Vulkan at 1920 by 1080, `debug.go glacier`, bakes
  settled, `rungs-missed` 0, `tiers-owed` 0) shows them as plainly. It is no
  cache gap. The slope is the north-west sector, one static union group whose
  final lattice is capped (`SdfMeshPathBake.UnionFinal`): `puck mesh audit
  --prototype valley-north-west --eye -341.99,362.9,377.34` on that boot's
  store read its mesh at a 3.68 m cell, 183,208 triangles over the whole
  sector, so no tier the demand asks brings it finer near the eye. The terrain
  tiles lift it ([the terrain pass](terrain-pass.md#what-the-bake-needs),
  step 2, on the streaming plan's step 10). Still to read: whether the
  glacier's own ice edges are the same limit (its creation is one group whose
  relief bakes over its whole box), with the same audit on `--prototype
  glacier`. The 2060's three `rung-missed` lines were a water height field's
  reference at boot (only a height field reads a sampled field in the debug
  world, and only a sampled reader's misses turn live), drawn a stored tier
  for the seconds until its first resample made it live.
- [medium] A residency no authored spawn point shows gets no ladder, so a
  player who opens one counts `rungs-missed`. Give such a place a spawn
  point, or give the fill a door that draws every residency a world can open.
- [medium] A whole set is several times a demand set's bytes, most of them
  tiers of far geometry no player reaches. Bounding a ladder's finest tier
  needs the nearest a body can stand to a mesh, which nothing computes; the
  whole ladder ships until that bound exists
  ([the decision](../decisions/runtime-and-delivery.md#the-player-channel)).
  At scale it decides the answer: a hub of a dozen worlds cannot ship every
  world's whole set in one download, so a set is fetched by content pin when
  a door to its world opens, the shared product naming of
  [the cold bake's step 4](iteration.md#the-cold-bakes-steps).

### A hosted world on a client

Owner: federation and presentation · high, M1 · Next: machines (step 6) and
windows (step 7) of [the design](remote-content.md)'s
[build order](remote-content.md#the-build-order), which the picture needs.
Steps 1 to 5 are built: the debug world's transfer commits, its document and
pinned voice sets arrive by pin, visitors embody the world's seat kit, a
non-listening client pauses its idle boot world, per-run session-qualified
client authorities rejoin cleanly, and departed travellers release after
`bodies.reconnectGraceSeconds`. Machine content is the part of step 3 still
open.

- [high, M1] **A player's seat in the hosted world, seen on the deployment.** A
  closed rewind group admits a signed-in player's party as a guest
  ([decision](../decisions/worlds-and-federation.md#a-closed-rewind-group-admits-players-as-guests),
  [design note](closed-group-players.md)), and a law boots a silo, its issuer and
  a client in one process to show the join, a capture with the player present,
  the restore and the client's rejoin
  (`WorldReleaseCutoverLawTests.AClosedGroupAdmitsAPlayerAsAGuestAndARestoreEndsIt`).
  What only the deployment can show is still owed. Check: the RTX 2060's player
  install joins the hosted authority (play.puck.byteterrace.com, port 7825)
  and its seat's body arrives in the hosted world. The deploy that carries this
  change resets the hosted store, since the checkpoint layout and the
  federation wire key both moved.
- [medium] What the guest design leaves unbuilt, each named in
  [the design note](closed-group-players.md#where-the-guarantee-stops):
  - A client whose issuer replaces its root mid-run is told its session ended
    and must be started again (`IssuedKeySigningOracle`). Carrying the running
    client over to a session under the new root needs the boot authority to
    take a new namespace in place. Check: a client survives a root replacement
    without a restart.
  - What a hosted world's rules write on a guest's identity copy ends with the
    guest's body. Player progress that outlives a visit needs a record the
    group owns and restores with itself.
  - The law walks a guest from `alpha` to `beta` and ends it there when its
    grace runs out, but takes its capture before the walk. A restore taken
    after a guest walked on rests on each row ending what it holds by the
    traveler's origin, which no law runs. Check: the probe hops the guest
    before its capture and both restored rows hold no guest and no forwarding
    route.
  - A world in another process that retires a traveler's body tells the worlds
    upstream of it only when one of them next asks it about the traveler
    (`WorldFederationRefusal.TravelerUnknown`,
    `WorldInstanceHost.RetireUnheldRoutes`), because they dialled it and it
    holds no connection to them. Until then each keeps a route and a
    credential, and each hop learns one request after the hop below it. Closed
    groups run in one process, so this is an open-world gap. Check: a
    forwarding world's route to a traveler retired two hops away is gone
    without a client asking for the traveler twice.
  - A presence or retire word for a route whose next hop is not bound yet (a
    recovered route whose destination row is not admitted) is dropped
    (`WorldDeferredForwardedAuthority.SetPresence`). Check: the word a route
    was owed while unbound reaches the next hop when it binds.
  - An open world's client whose traveler was retired while it was away is
    answered `RouteUnknown` when it observes the traveler, and only a closed
    group answers `WorldFederationRefusal.SessionEnded`, which is what brings a
    seat home (`WorldInstanceHost.ReturnSeatHome`). Check: decide whether a
    traveler an open world holds no credential for ends the client's route the
    same way, and show the seat comes home.
  - A seat whose traveler ended while its departure is still in doubt comes
    home once in the order a run can force: the observation's refusal first,
    then the departure's resolution (the guest law's step 5). The other order,
    in which a route's refusal is queued after the seat came home and joined
    again, is closed by reading and by no run:
    `WorldInstanceHost.ReturnEndedSeats` acts on a refusal only while the route
    that heard it is the one the seat follows. Check: a law holds a route's
    refusal until the seat follows a new traveler, and the seat stays there.
  - A crash recovery redoes arrivals from the crossing log and no retirement
    the tick made between them. Two arrivals in one journal tail, with the first
    traveler retired in between, redo as two bodies, and a second arrival that
    took the first one's slot does not redo at all. A guest's rejoin after its
    grace ran out is one way to write that tail; an ordinary leave and rejoin
    is another. Check: read `WorldInstanceHost.RecoverCrossings` against a tail
    that holds an arrival, a tick-driven retirement and a second arrival, and
    record the retirement in the log if the redo cannot infer it.
- [medium] A manifest's member is fetched whole and the whole manifest is sent
  each time ([decision 4](remote-content.md#decision-4-the-document-travels-as-a-manifest)).
  A recipient with another version of the package fetches each differing
  member in one answer, bounded by the fetch's size cap, and if the authority
  changes a member between a manifest and the fetch for it the fetch is
  refused and the stream starts again. Split a large member by row and keep,
  for each recipient, what its last manifest named.
- [medium] A remote seat's push is shorter than the same push in one process.
  On a headless pair on one machine, on a staged world that steps once for
  each delivery, ten pushes of ten ticks moved the remote body 15.83 units
  where the same script on the authority's own seat moved its body 17.67:
  about nine ticks' worth for each ten. On a staged world that steps eight
  times for each delivery, four pushes of eighty ticks moved it 6.83 against
  6.50. The cause is not shown. The likely one is that a seat's input waits
  for the next delivery before it is sent (`WorldClient.SubmitAuthorityIntents`
  submits once for each observed tick), so each stick movement lands up to one
  delivery interval late. A seat of an authority in another process now sends
  at once when its devices moved since its last batch
  (`WorldSeatInput.HoldsUnpublished`, in `WorldClient.SubmitAuthorityIntents`).
  The push lengths have not been read again: take the same two scripts, with a
  counter of the ticks between a stick movement and the tick that applies it.

- [high] A world delivered from another authority shows no text, no machines
  and no session screens on the client that presents it
  ([worlds](../architecture/worlds.md#observation-and-display)). On the RTX
  2060 against the hosted authority this would blank every gallery painting,
  the press, the emulator cabinets and the chess screens. The design settles
  one answer for all three: the authority sends content pins, a machine's
  image and inputs, and a window's relayed delivery, and the client computes
  the picture. Check: the capture set (the press, an emulator cabinet, a chess
  screen and a gallery painting) on the client matches the same set taken in
  process, which is the lead's windowed leg after the design's step 7.
- [medium] A benchmark route's `pose` step is a teleport a visitor's Drive
  grant allows on its own body (`WorldCommand.SnapPose` passes the same Drive
  check as input). The debug route against a remote authority relies on it.
  Decide whether a world's visitor row should be able to withhold it: a rule
  of play is the author's, and today the grant vocabulary cannot say "drive,
  but never pose".

### A multi-seat client

Owner: the `client` campaign builds; another family reviews the memo · high, M2 ·
Next: step 2 of [the design](multi-seat-client.md)'s
[steps](multi-seat-client.md#the-steps), the member's proof, then one stream
for each world (step 3). Step 1 is built: four seats cross as one party, are
admitted, and each moves its own body. The memo owes its cross-family review,
which runs beside the build because
[its second decision](multi-seat-client.md#decision-2-a-member-proves-its-own-identity)
is a trust boundary.

The owner's direction: "come up with an intelligent way to handle the four
player local split screen connected to remote scenario. In some cases players
could be restricted by authors so that they're all within some acceptable
limited range. Other authors might want to allow all four players to be in
vastly different areas of the MMO (which might move to a different server)."

Today local seats exist only in the authority's own process
(`WorldBodiesLimits.LocalSeatCount`, `bodies.localSeats`), and a remote client
is one peer with one body: "a federation reservation has no field that could
ask for a local seat, so it is always a peer admission"
([worlds](../architecture/worlds.md#joining-authority-and-admission)).

The direction the memo designs to:

1. **One client, many seats, one replica per world.** The client holds one
   replica of each world any of its seats is in. Seats in one world share
   that replica's mirror, its residency and its mesh store. Residency already
   unites seats' demand
   ([the decision](../decisions/residency.md#only-presentation-follows-the-observer)).
2. **One connection per authority, not per seat.** Seats in one world are
   multiplexed over one peer connection. Each keeps its own identity and
   attestation and spends one of the host's `networkPlayers`. The authority
   discloses the union of those seats' interest once, so a party standing
   together costs about one player's egress.
3. **A seat in another world uses the portal mechanism.** The client already
   renders another world through its own residency. A seat that crosses to a
   world on another server opens that world's replica and connection, and the
   other seats are untouched. Four seats in four worlds are four replicas and
   four connections; four seats together are one of each. Cost follows how
   far apart the party is.
4. **Authors decide the range; the engine supplies the mechanisms.** A party
   leash (the tether the body step already has, or a range constraint);
   whether a portal or party door carries the whole local party or one seat;
   whether seats that stand close merge into one shared view. The policy is
   `.puck`, the standard package picks the defaults, and no mode is built
   into the engine.
5. **Rendering scales with separation.** One merged view when the party is
   close, four panes when it is apart, each pane on the quality table's
   nested rows. The fixed CPU cost per view is
   [the frame fork](#the-cpu-frame)'s to remove.

What the memo delivers: the systems it reuses, each cited (seats, peers,
routed sessions, residency, the tether, party doors, panes); a design for
each gap below; how each answer behaves in a town and when one seat moves to
another server; and the delegate skill's requirements of a design (its
invariant, what enforces it, a check per step).

- [high] Seats multiplexed on one connection, with the union of their
  interest disclosed once. It meets
  [replication](replication.md#decision-6-interest-and-priority-under-a-byte-budget)'s
  interest design and must not let one seat read what only another may see.
- [high] Several seat identities from one client process, each attested. This
  is a trust boundary, so its review is another family's.
- [high] One image per screen index cannot show different destinations to
  split-screen viewers
  ([worlds](../architecture/worlds.md#observation-and-display)): a
  destination scoped to a user or group needs per-viewport bindings or
  distinct passes.
- [high] No route reads the frame bar with four views. The bar is the RTX
  4070's own, 60 FPS at 2560 by 1440 with all four panes drawn and each pane
  on the quality table's nested rows: AGENTS.md names one bar a device, and
  split screen is a mode of that device, not another device (the lead's
  decision). [The benchmark](#the-benchmark) needs a four-seat route against a
  remote authority.
- [medium] Pose clips are off for a multi-seat client: predicting a seat's own
  body needs the last answered input sequence per owner on the wire, which
  [replication](replication.md#decision-7-the-seats-own-body)'s continuation
  carries.
- [Panes](#panes-split-screens-the-player-drives) holds the local split
  views' own open items.

### The debug world at MMO scale

Owner: the lead, a lane per item; each place under the valley art direction
([composition](debug-world-composition.md)) · high · Next: the crowd of bot
peers, since its counts set
[the replication bar](replication.md#owner-questions).

The debug world must stress the idea it proves: many players, many
inhabitants and many worlds on more than one authority. Each item is a place
or a tool in the debug world, built on the engine's systems so it loads them
as real use does (AGENTS.md).

- [high] **Crowds of players.** Nothing connects many peers to one authority.
  Build a `puck` verb that connects N headless bot peers to an authority, the
  hosted one included, each with scripted movement, reusing the federation
  link and the companion the canary starts (`AuthorityCompanion`). It reports
  bytes and bodies per recipient (`world.counters`' `world.tick.interest-bytes`
  over `world.tick.interest-bodies`) and the authority's tick. Check: the
  hosted debug world holds its tick with the crowd connected, and the counts
  fill [replication](replication.md#measurements-to-take)'s table.
- [high] **A town**, now [the city](city.md): a world of its own behind a
  gallery painting, with about 2,000 scheduled citizens, about 100 vehicles,
  a market and about 500 lights, owned by the RTX 2060 machine's session. It
  drives the serial kit-body advance ([job system](#engine-job-system)), the
  frame's field queries and draw records ([the CPU frame](#the-cpu-frame)),
  interest, and a crowd of distinct looks in residency. Its stages,
  acceptance and expected engine gaps live in its plan.
- [high] **A moon on another authority.** Every federation run so far is a
  loopback pair on one machine. Host a moon's world elsewhere (a second silo,
  or a player's host) and reach it through a portal across the two
  authorities ([valley and moons](valley-and-moons.md),
  [portals in play](portals-in-play.md#4-a-door-onto-another-world-opened-in-play)).
  Check: a body walks through and back with its custody and state intact, and
  the far world draws through the door before the crossing.
- [high] **Live authoring on the hosted world.** A granted author may
  live-edit a published world
  ([the ruling](iteration/authoring-loop.md#what-the-owner-settled)). A saved
  edit already reaches a local World through the source watch
  (`WorldSourceWatch`) and the silo has a reload door, but no path carries an
  author's edit to the hosted authority and on to every connected client.
  Check: a colour saved on the author's machine shows on the RTX 2060's
  client of the hosted world, as rows, with no redeploy.

### Dense landscapes

Owner: the lead, with performance, rendering and world-authoring owners per
step · high · Next: [the plan's next action](dense-landscapes.md#next-action),
the repeated CPU dependency work its normal-paced trace names, then readback
and physical memory attribution, then GPU instance buckets and the
terrain-following forest belt's qualification at the bars. The plan owns the
assessment, the workload and the order; the visibility, bake, memory, terrain
and job-system plans own the mechanisms.

- [medium] The bounded clearing relief adds real mesh and query work: scale it
  only with measured detail and visibility handling. Pattern filtering uses a
  conservative footprint approximation. Owner: material and bake.
- [medium] The forest's native clearing captures show sharply black crown
  undersides, which surface texture does not close: a lighting finding, apart
  from the intended soft coloured shadows. Repeated design-session reloads
  exceed the Deck-tier private-memory budget; a fresh-run attribution is owed.
- [medium] `WorldSessionSceneEmitter.TrySurface` rebuilds its static field
  after avatar-only visual program changes, and the root's general definition
  and neighbour revisions are broader than query geometry. Count emission
  requests, canonical geometry changes and evaluator constructions apart, then
  retain against the exact emitted inputs, keeping the root and routed scopes'
  different placement, screen and adjacency policies. Its frequency in the
  forest workload is unmeasured. Owner: presentation queries.
- Thousands of independently authored grass poses want generic pose-program
  work; caching repeated slots alone does not remove them.

### Engine job system

Owner: a strongest-judgement lane (orchestration's roster) designs, a
specialist builds, and the design's one review, where one pays, runs beside the
build · high · Next: [the CPU frame](#the-cpu-frame) orders this
plan's structural steps, where the tick runs
([open question 7](engine-job-system.md#open-questions)) and the pool's
design (J1) with the frame fork. The rest follows
[the memo's build order](engine-job-system.md#6-build-order), which states it
once: [the control plane's](engine-job-system.md#the-control-planes-phase-and-bounded-waits)
device and present waits (C0.6), then the attach and live-request steps. The
garbage-collection cuts below and the replay burst's tick budget run beside it
as [ordinary work](engine-job-system.md#what-the-job-system-leaves-to-ordinary-work).

- [medium] On Vulkan, during a lighting convergence under lockstep, the
  control gap reads p99 119 ms and max 247 ms over 300 iterations, made of
  simulation (`simulate` p99 93 ms, max 116 ms) and produce work (max 70 ms),
  not waits; Direct3D 12 read `simulate` at 0 over the same kind of window.
  No held tick catches up in a burst: under lockstep the loop takes at most one
  step an iteration (`FixedStepPump.TryStep`) and spends a held interval
  without stepping (`FixedStepPump.Hold`), and a paced burst sheds what is due
  once its steps spend one step's period (`FixedStepPump.Advance`). So each
  93 to 116 ms `simulate` is one step, and the Vulkan run stepped where
  Direct3D 12 held: its frames answered rendered between converging frames
  (inference, from the code; the reading has no per-iteration render
  completion). Tick joins and drains now return to the control phase when
  their wait slice expires. Use `host.frames` with the tick lane and a
  `dotnet-trace` of a stepping iteration to identify the reported Vulkan
  simulation work.
- [medium] A rated item's phase is held by its own cadence, so a long frame
  that spans an interval for one item and not another (a hitch, a missed
  frame on a fixed signal) can land two items that took a tier half a period
  apart on one frame, and nothing moves them back: coalescing is absorbing.
  A phase kept on the shared presentation clock (an item's position within
  the period carried across its updates, or a lattice of period boundaries)
  restores the spread but lets an interval pass the floor by up to a frame
  where the greedy rule never does, so it changes what `PresentationRate.Holds`
  promises; decide that before building it. `PresentationRateLawTests`
  pins the cadence and the irregular frames.
- [high] Gen-1 collections dominate the slow frames: at `debug.go desktop` on
  Direct3D 12, 600 iterations held 64 over 16.7 ms, the worst carrying 20 to
  28 ms pauses (47 collections pausing 674 ms), one iteration allocating
  68763816 bytes. The machine was loaded, so the times are indicative; the
  pauses and allocation are not load-bound. A read of the frame thread's
  per-frame presentation paths found only a few kilobytes a frame, and
  `frames.allocatedBytesPerIteration` counts every thread, so the frame thread
  is unlikely to own most of it; while a bake runs its workers allocate far
  more (the bake packets below). Attribute the allocation by thread with
  `dotnet-trace --profile gc-verbose` on a windowed World in motion, beside
  `host.frames`' `frameThreadAllocatedBytes`, and cut it at its sources (the
  churn item below).
- [high] Concurrency is hand-rolled across the engine (`lock`, `Task.Run`,
  `new Thread`, `ThreadPool`, `Parallel.For`), densest in the bake and
  irradiance code; the memo's C0 and J1 move it. Beside them: make thread
  ownership of the state arena, the frame thread and each GPU queue a checked
  type, prefer publish-once handoff to shared state under locks, and research
  a systematic schedule explorer for .NET (Microsoft Coyote) beside the
  `--workers` harness, since these defects rarely show in one run.
  A `Parallel.For` run from a background worker waits for helper tasks the
  runtime's pool has not started, so a pool saturated by other work holds the
  stage behind it; `PoolFork`, whose caller drains the partitions itself, is the
  fork for that work. The irradiance volume's probe placement and relight batches
  (`SdfMeshIrradiance.Placement`, `SdfMeshIrradiance.BatchTraced`) still fork
  through `Parallel.For` with a degree they pass down as `ParallelOptions`; they
  move once `PoolFork`'s helper count carries that degree through those methods.
- [medium · unconfirmed] A tick-cadence screen source asked for at the tick's
  own rate (a 30 Hz floor under a 30 Hz tick) has a new image only on a
  step's frame, so its floor releases it there and no lead can move it
  (`RenderGraphScheduler`'s `SourceDue`): it would upload beside every tick.
  Read it with the scheduler's phase law at 30 Hz, then decide whether such a
  source uploads on the frame after the step.
- [low] A rated item's phase is chosen against its own latest update
  (`PresentationPhases`), so items that take a tier on different frames are
  not balanced against each other, and nothing weighs a view's cost against a
  screen's. The frame plan J1 gives the `Frame` class is where a placement by
  cost belongs.
- [low] `WorldViewPaneMappingLawTests.APortalFaceNoConsumerSeesSchedulesNothingUnlessItsWorldArrives`
  fails its arriving case on the integration tip: a session whose world's
  meshes still arrive behind the camera is not scheduled. Owner: rendering.
- [medium · unconfirmed] `WorldDocument.AttachSink` delivers an attach primer
  that reaches `WorldDisclosureImages.Current` without taking
  `WorldServer.AuthorityGate`, while in-tick delivery and ordered-domain
  writes run under it. A frame-thread attach (loopback transport, a session
  screen) could read the arena while a federation or socket thread writes it.
  Route the attach through the authority operation as a peer's attach does,
  with a lock-order audit of its callers; it goes with C0.
- [medium] A synchronous door whose wait really expires leaves its tick
  pending. A synchronous wait is no longer clipped to the pump's frame
  allowance (`WaitDeadline.Synchronous`), but nothing says what happens when
  the caller's own deadline passes with the tick still open: freeze the row,
  or abandon the tick. Design that with C0's incomplete-tick rules, and audit
  the waits on the pump whose deadline a caller supplies. Beside it, a test
  batch replays a whole leg as one pump operation and holds a frame for it
  (`WorldTestBatch.CompleteLeg`).
- [high] Remaining managed allocation churn, read on the windowed Release
  debug World with `dotnet-trace --profile gc-verbose`; zero steady gen0 is
  not reached. In measured order:
  - Steady frame: a probe cache's retention and growth still replace its
    table (what the cache keeps is the streaming plan's lighting step's). The
    replacement is published at once and the volume's upkeep moves the old
    table's entries a bounded run of slots a hold, off the frame, from a table
    it allocated ahead (`SdfMeshIrradiance.ProbeCache`); a table that comes
    back from the reader epochs is kept as the spare, but a replacement of
    another size still allocates native arrays.
    On the bake writer thread `CacheRetention.EnforceSetsCore` enumerates the
    store on every write. Small: `BindingBarSeatComposer.PlacedSlots`
    enumerating `CompiledBindingBarLayout.Banks.Values` once a slot and
    `WorldMachineHost.State`'s strings.
  - Cold bake: the stages' exact outputs where not backed by native `Products`
    (`SdfContour.SplitAtCreases`, `SdfMeshMaterialCut.Build`'s copies out of its
    lists, `SdfDualContouring.ExtractRefined`'s surface arrays), the material
    cut's site weld (`SdfMeshWeld`, a `Dictionary<Vector3, int>` per group), the
    piece, dictionary and plane bookkeeping inside `Merge`, and any stage table
    still leased via `RentedScope.Rent` rather than `Buffer`/`RentList`. Contour
    extraction (`Extract`, `ExtractRefined`, `fineCells` and `blocks`),
    `ContourProjection`, collapse (`m_rejected`, `m_lines` and `Partition`'s
    cluster order), planar merge, chunk binning (`SdfMeshChunks.Bake`), the
    weld's and crease split's lists, and `SdfMeshStoreCodec`'s payload stream
    and plane buffers now take the native allocator (`OwnedBuffer`,
    `OwnedLongMap`, `RentedMemoryStream`), so in a World they never reach the
    managed heap. Read the `done` line's `allocated:` on the next cold bake to
    confirm what moved.

  Continue with owned storage, through `IAllocator` and `MimallocAllocator`
  where it goes native; a shared cross-thread pool is the memo's. The
  streaming plan's managed-churn step reads this list.
- Open from the allocation cuts:
  - [medium] `ConserveMemory=5` has been removed from `Puck.World.csproj` so
    freed workspaces no longer force blocking full/LOH compactions (`host.memory
    collect` compacts the LOH explicitly on demand); confirm cold-bake pause
    durations on a quiet machine with collections read from a `gc-verbose`
    trace.
  - [low] The reused frame builder (`SdfCompositionFrameSource`) keeps the
    last emission's objects alive into gen2.
  - [low] A cached rigid template (`WorldRigidAssets`) matches only on the
    total material count, so one avatar joining or leaving invalidates every
    template; and `TemplateScratch` there is a second cache of retained
    emissions beside `WorldPlacementStamper`'s.
  - [low] `WorldSeatBindings` checks overlay gates in three places, with two
    change detectors for one fact.
  - [low] `WorldSessionSceneEmitter` and `WorldAdjacencySceneEmitter` still
    allocate the avatar material arrays.
- [high] Kit bodies' advance stays serial, and it is most of the creature
  garden's tick (`worlds/debug/garden-crowd.puck`, the parallel tick's forcing
  workload), so the per-partition kit transaction, not the rigid step (T2),
  carries the parallel tick's main gain. A kit body's advance is one arena
  transaction on the one journal: `BeginKitStep` opens a scope, validation
  writes and rewinds the arena, foreign effects mutate another body at once
  and selector commits synchronize every owner (`WorldInputRuntime.Effects.cs`).
  It is a State and Server design with its own cross-family review, taken
  after T1 to T3 measure what remains serial. At scale it is the limit:
  [a town](#the-debug-world-at-mmo-scale)'s inhabitants are kit
  bodies. The bodies
  whose step writes no state (a town's citizens and vehicles) already advance
  in kit partitions
  ([the kit advance split](engine-job-system.md#the-steps-phases)) over one
  frozen pose image; this transaction is what the state-writing kits wait on.
- [high] Rule admission is priced in time (`WorldRuleTimePricing`) with the RTX 4070's and the RTX 2060's measured
  figures in `worlds/standard/quality.puck`; the Steam Deck borrows the RTX 2060's until it is measured
  (`puck bench rules --device steamdeck --output <file>` in a quiet window). Re-measure both after an evaluator change
  that moves a firing's or a judgement's cost. What the figures leave unpriced:
  the rule part's fixed per-tick host work (`WorldRuleHost.EvaluateWorldRules`' fact derivation, arena publication
  and delivery), which the bench's empty scenario measures and the sheet charges nowhere; host effects that charge a
  door without counting it (`WorldIdentityFactEffect`'s write, `WorldPlacementEffectCost.DocumentCost`, a document write and revalidation), priced as element
  units; the host passes, priced at the check figure; and the search lane, still a unit allowance
  (`SearchCapacity.MaxWorkUnitsPerStep`).
- [medium] The rule phase's remaining volatile and visit costs are the memo's
  ([rule evaluation stays serial](engine-job-system.md#rule-evaluation-stays-serial)).
- [medium] Rule programs and gates evaluate as closure trees
  (`ProgramClosures`); what that change left: common-subexpression elimination
  of pure reads within one rule, which needs a structural identity for an
  operand (two spellings of one read compile to two `IRuleOperand`s); one
  version snapshot per sweep rather than per binding (`RuleEvaluator.VersionsMatch`),
  valid until a binding's firing commits; order-free folds (`all`, `any`,
  `count`) over a row's cells in vector lanes, `sum` staying scalar for its
  overflow fault; and gates a dataflow proof shows binding-invariant decided
  once per sweep. A tree deeper than
  `ProgramClosures.MaxDepth` (only an expression nested to its token ceiling
  inside calls nested to theirs) answers `Domain` where the interpreter it
  replaced answered a value; the cause fix is a lowering that evaluates such a
  subtree without recursing, if an author ever needs one.
- [medium] Snapshot emission's entity rows, which T1 partitioned, are a small
  share of its cost, so most lies in the serial tail or the subscribers'
  `DeliverSnapshot`: profile it before T3 or R1 assumes otherwise. The
  headless debug world also builds snapshots for its night and garden session
  instances every tick.
- [medium] Held work the scheduling stage leaves: a held body's motion that no
  pack has posed yet (a slide first driven while held) is outside its bound,
  and a held body shows its held pose for the one frame the rate views lag a
  camera cut, since the cameras resolve after the pack
  (`PresentationRate.Holds`, `MotionReach`).
- A remote `WorldSessionMirror`'s per-property pose reads
  (`WorldSessionSceneEmitter`) against its socket thread's in-place delivery
  can compose a frame from two ticks. Use the coherent-copy path the adjacency
  pin already uses (`WorldSessionMirror.CaptureBodyImage`). Owner: federation.
- `LatestSlotPublication.TryAcquireLatest` (the shared GPU texture ring a
  camera or probe kernel publishes into) retries in a loop, where
  `PublishBuffer<T>` enters a slot with one atomic increment and has nothing to
  retry. Move the ring's acquire onto that index mechanism, keeping its fixed
  slot count; a GPU-lifetime change that needs a camera or probe-kernel run.
  Owner: platform.
- [medium] The publication-reader audit also found compare/exchange retry
  loops in `SingleSlotPublication.TryAcquireLatest` and `Release`
  (`src/Puck.Platform/SingleSlotPublication.cs`), and the scene-claim reader
  `SdfMeshIrradianceScene.Acquire` (`src/Puck.SdfVm/SdfMeshIrradianceScene.cs`).
  Make acquisition bounded without waiting on another participant; keep GPU
  lifetime checks with the single-slot change. `CodeDerivedTable.CurrentGeneration`
  (`src/Puck.Abstractions/CodeDerivedTable.cs`) also retries while installing a
  changed code generation; its steady read returns directly. Owner: job system
  with platform and rendering.

#### Memory ownership

Owner: the job system's designer, with the streaming plan's owner · medium ·
Next: [the CPU frame](#the-cpu-frame)'s item 5 and
[memory](#memory-on-the-deck-tier)'s owned storage; then the bake stages
whose arrays no owner claims.

[The memo's section 4](engine-job-system.md#4-memory-ownership) designs memory
ownership with scheduling, and the account is described in the
[dotnet-performance reference](../../.claude/skills/dotnet-performance/references/data-and-memory.md#owned-storage-and-byte-admission).
Device memory, pools and owner rows are the
[streaming plan](streaming-and-memory.md#the-build-order)'s; the custom no-GC
runtime is [later work](memory-pooling.md). Open beside them:

- [medium] Managed working memory per admitted bake group is not all in a
  group's peak, so the account cannot pace the collections it causes. The
  field check's projection, the crossing roots, the contour's rented scratch
  and the refinement's per-cell masks are charged to the group's owner, and the
  contour's and the later stages' lists are native under it; the per-place
  tables the planar merge, the collapse and chunks lease as arrays are charged
  but managed, and the stages' exact outputs are managed arrays no owner
  claims.
- [low] The library releases evicted claims, which frees native payloads,
  under its own gate (`SdfMeshLibrary`'s `Retain`), the gate the frame thread
  takes in `Restart` through `TryTake`.
- [low] `HostMemory.AvailablePhysicalBytes` on Linux reads `/proc/meminfo`
  with LINQ and `string.Split`, up to four times a second while baking.
- The job system's image check is a tolerant still comparison
  ([the memo](engine-job-system.md#6-build-order)). Build a verb, or an option
  on the capture path, that compares two stills against a noise floor measured
  from repeat captures and reports the regions beyond it, reusing the
  tick-exact motion comparison's tolerance
  ([procedure](../../.claude/skills/puck-world/references/schedules-and-tests.md#tick-exact-debug-capture)).

#### Other frame-time findings

Owner: rendering and presentation specialists, the lead taking the readings ·
high · Next: the readings on the integration head
([verification debts](#verification-debts), item 2), which re-read every
figure here: the items below predate the CPU, GPU and memory lanes that
followed the last readings. An item that tunes what
[the CPU frame](#the-cpu-frame) replaces waits behind that replacement.

The frame bar is read with `bench frames`, `host.frames` (produce split into
`produce-work` and `produce-fence`), `world.residency`'s `gpu-work` line,
`world.counters sdf.mesh-gi` and sampled thread time. `bench frames` pauses
authority at each stop, so it reads the frame side alone; a played frame also
carries the tick.

What a delivered document still costs the frame (the lift chapter, windowed
D3D12, `world.counters` read before and after `world.benchmark run debug "the
lift"`). A redisclosed replica reloads its rows in place
(`world.boot.arena-builds` +0, `arena-row-reloads` +4716), reconciles its
static copies by row identity (`sdf.creations.static.copies-rebuilt` +77 over
27 reconciles), carries placement frames by row identity
(`world.boot.placement-frames.composed` +124, `.carried` +797k) and replays the
manifest parts it met (`world.boot.manifest.parts-walked` +275, `.replayed`
+660k). What remains is in proportion to the document, not the change:

- [high] A response change still rebuilds whole products on background
  threads, and their garbage stops the frame thread: every gen1 collection
  suspends it, and the stalls at the garden painting and the lift were frames
  holding several gen1 pauses beside the frame's own work. Per rebuild, read by
  allocation tick (`puck host allocations --focus`): the presentation field's
  evaluator (`WorldQueryField.PartOf`, about 68 MiB a palette edit, its compiled
  stream and segment tables; its program and the composition's are native under
  claims, [residency and streaming](#residency-and-streaming)). Build it from the
  one it replaces by the rows that changed, or keep its storage owned and reused.
  Check: allocation by site over the lift chapter, and no frame with more than
  one collection.
- [high] Each delivery that replaces a placements section still builds a new
  `WorldPlacementStamp` compilation context; frames now resolve on demand and
  a surface descriptor is carried from any context whose rows and creations it
  read stand (`world.boot.surface.descriptors-carried`), but the context's row
  index and caches are rebuilt per section, and `WorldFaceCatalog.DeriveFrame`
  (from `WorldNestedScreens.Reconcile`, every nested screen each delivery) asks
  for a fresh one. Derive a section's index and context from the section it
  replaced by its changed rows. Check: `world.boot.surface.descriptors` per
  delivery near zero, and the placement sites gone from the frame thread's
  allocation.
- [high] The frame thread still allocates 150 to 600 KB a frame on average in
  steady chapters (median 30 to 140 KB). The largest remaining sites, by
  allocation tick: the irradiance volume replaced whole on resize
  (`SdfMeshIrradiance.TryReplaceVolume`, `MemoryAccount.Owner.AllocateArray`),
  render-graph reconfiguration on a secondary view's resize
  (`ShaderPipelineRenderNode.InstallPending`: its resources, the pass recorders
  `SdfWorldPassRecorder` and their group sets `DirectXGpuBindings.PlaceGroupSet`,
  about half of the frame thread's allocation in a 40 s window of the route),
  `SdfMeshOcclusion`'s sighting arrays, the document rebind
  (`WorldDocumentWalker.Cursor.RewriteItems`' object arrays) and
  `FixedQ4816.FromDegreesExact`'s `BigInteger` work. Each is a per-change
  rebuild of something derivable from what changed: an install that keeps what
  the resize did not change is the graph's fix.
- [medium] A mesh region whose growth is refused holds its limit to what it
  holds (`SdfMeshRegionStore.HoldsRefusedGrowth`, `sdf.rows.check.region.refusal-holds`)
  until the region's size, a release, the pool's room or a trim moves, or a
  fixed number of plans pass: the grant reserves growth in the
  `MemoryAccount` that the device admission (`GpuDeviceMemoryWork.TryAdmit`)
  then refuses, and memory another owner gives back reaches the region by no
  event. Make the two ledgers agree, so the reservation that admits a growth
  is the one the device admission honours, and drop the plan-count fallback.

What an arrival and a hand-over still cost the frame:

- [high] The arrival row implementation owes windowed verification and the
  lifetime fix pass: the tour and meadow cross-check on both backends, a
  presented burst retaining its group across a hand-over, delayed picks through
  a hand-over and the gallery portal, and two Worlds' canonical lockstep stills.
  [The exact R1b request](arrival-proportional.md#windowed-r1b-verification-request)
  names the commands, forcing counts and what decides each. R1a and R1h retain
  their outstanding windowed requests there too. Count-changing arrivals keep
  unrelated owner runs; only a start over rebuilds them. Indexed clip derivation
  now covers every owner kind; [the R1c request](arrival-proportional.md#windowed-r1c-verification-request)
  holds and withdraws the host-mesh witness and the rigid stand-in at the linked
  gallery paintings on both backends. Its straddle, picks and appearance remain
  unconfirmed until those counters and captures hold. Clustered trace scenes (S2)
  remain next; R2 stays with the visibility plan's V1b.
- [medium] Portal straddle bounds omit authored mesh triangles outside the
  creation's field bounds. `WorldCreationInstances.ReachOf` and `PartSpheres`
  read the field shapes, while `WorldRigidAssets.Metadata` derives its reach
  from the creation document; neither includes `WorldPrototype.Mesh`. A mesh
  extending past its field can therefore reach the glass before the detector
  publishes a clip. Include mesh bounds in those shared reach/sphere paths and
  verify host and rigid bodies whose triangles reach beyond their fields. The
  row-writer straddle witness keeps its triangles inside the keel's bounding
  sphere, so its owner-kind check does not settle this separate detector gap.
- [medium] Arrival at a new place can pay a settling cost of several seconds,
  produce and simulate both inflated as if the frame thread were starved,
  which steady readings do not show. A stop's window can also still hold part
  of the arrival (store loads, tier hand-overs, the trace scene rebuilt over
  them), which `world.wait bakes` and `world.wait residency` do not wait for.
  Attribute it with a `dotnet-trace` of the frame thread on arrival.
- [medium] A bake batch in play is cut to the live frame allowance at the
  bake's mean-following rate (`SdfMeshBakeGpuWork`), but a lattice is never
  split, so a first lattice of up to `SdfMeshPathBake.LatticeTaps` evaluations
  taken with nothing queued still runs past a small allowance (`over-allowance`);
  while other jobs are queued it waits for them. Whether allowance-sized
  batches keep enough groups in flight for a cold arrival in play is not
  measured: an earlier cut at a rate that rose to the costliest batch cut the
  groups in flight to a third. Measure a cold arrival in play against the bar.
- [medium] The volume's fill beside many point lights: a fresh probe's relight
  traces every hit texel toward every shadowing point light in range
  (`sdfProbeShade`), so the window beside the teal room's lamps takes minutes
  of the background share and its indirect light is stale that long. A
  per-light visibility shared across a probe's texels, or culling lights by
  each hit's distance before the trace, cuts it at the cause.
- [medium] Vulkan's frame interval under load: its p99 sits above the bar at
  every stop in windows whose busiest frame worked under 16.7 ms, with frames
  that worked a few milliseconds and then waited in the pacer
  (`PresentPacingPolicy`); a quiet window holds the bar. Whether a loaded
  machine should cost Vulkan's pacer more than Direct3D 12's is not found.

The frame thread's CPU work, largest first:

- [high] During a cold bake the frame thread waits on the bake's gate while
  workers hold it: in a cold route's first chapter `ObserveResidency` waited
  about 1.7 ms a frame and `TryTake` 0.65 ms (a sampled trace,
  `Lock.TryEnterSlow` under them). The demand measure and the priority share now
  run on the measure's lane and `Pending` takes no gate; what is left needs the
  gate's holds attributed by site on a cold bake (`gate=[...]` in the done line)
  and the workers' longest sections shortened, or the frame's entries made to
  publish rather than wait as `Pending` does.

- [high] The tick runs on the frame thread (`HostLoop.Run` through
  `FixedStepPump.Step`), so a frame that steps carries a whole tick. The move
  off the frame thread is the presentation view's last cut
  ([runtime plan](runtime-and-delivery.md#the-presentation-view)). On a settled
  tick, rule quiescence, candidate-only fact derivation, memoized scoped-replay
  section/tail digests, reusable outbox loans and direct step-section motion
  capture make rules, fact derivation, input admission, delivery and scoped
  replay follow what changed. The collision-event pass
  (`WorldEventFeed.Collect`) still searches from every event body each tick,
  awake and stationary alike: which bodies search decides which candidates
  the authored budgets admit, so a pass that skips stationary bodies needs a
  moved-this-tick set that the population's checkpoint carries, as it carries
  its event bodies. A cache of what the feed last saw, which no checkpoint
  holds, made a restored run admit other pairs than the live run. The
  body support queries over relieved ground (`FixedStepUp.TrySnap` and
  `BodySupportMemo.Query` into `FixedFieldColliderContact.Solve`, whose
  `SdfBoundsCache` keys exact boxes) remain the main per-moving-body cost.
- [medium] A composition of an audience's disclosed definition still
  serializes about 12 MB in the debug world (`world.counters
  world.disclosure`: 11 compositions and 140 MB of definition bytes over a
  boot and one seam chapter): every row's skeleton digest
  (`WorldDisclosureImages.DigestOf`) and the state section, on each
  composition (the split between the two is inferred, not measured). A
  session sink's audience recomposes twice a tick through the boot's first
  ticks, as the rows its placements read move its frame. Digest a skeleton
  once per declaration and disclosure revision rather than once per
  composition.
- [high] CPU field queries: the creation effectors' surface probes
  (`WorldCreationInstances.ApplyEffectors`) and the chase camera's clearance
  march (`WorldCameraClearance.March`), together about a third of the meadow's
  frame before the presentation field became regional
  ([the design](field-queries.md)). Answers live on their owners through one
  door (`WorldFieldAnswer`).
  Remaining, on a rendered World: count `world.counters world.field-queries`,
  `sdf.point` and `sdf.regions` under `world.lockstep` at the meadow and the
  forest road, and confirm the clearance family reuses at rest; read the chase
  target at full precision to find whether its 0.1 mm a frame drift is the
  boom follower's tail (`WorldSeatViewState.Follow`) or a body that does not
  settle, and fix a settling defect at its cause. The clearance march is
  several times dearer on the rim walk's slow frames. Re-check that no probe
  runs while its effector's gate is shut and its weight at rest
  (`WorldCreationInstances.Effectors.cs`).
- [medium] Two thirds of a surface probe's cost is the hit's gradient, six
  exact walks (`SdfFieldEvaluator.TryFieldGradient`), shared with physics; a
  resting stance's test now takes none (`WorldEffectorSolver.StanceDrifted`),
  so the gradient falls only on targets a foot draws. A
  four-tap tetrahedral difference, the GPU interpreter's form, cuts every
  gradient consumer by a third; it moves contact normals, so it is a measured
  change of the deterministic query, and it reads zero at a corner of three
  planes, where the six taps read the corner's diagonal. For presentation the
  six taps become one vector walk instead
  ([the wide reader](field-queries.md#the-wide-reader)).
- [medium] Posing follows the rates, and occlusion is not consulted: a
  creation holds only while no camera's frustum and no cascade keeps its
  sphere (`WorldCreationInstances.Shown`), so at flight B the motion gallery's
  exhibits pose every frame behind the stairwell. `lane/g5`'s occlusion-aware
  rate floor is the fix.
- [low] A routed or session view is rated by the frame-height region it
  covers, not by its share of the display, and a session screen that stands
  alone is not rated at all, by the lane's report. With four seats' panes
  (M2) the share is what a rate should follow.
- [low] `sdf.creations.registrations.rate-held` counts on every rendered frame,
  so it scales with frames; count it once per tick.
- [high] The meadow (`debug.go meadow`) is a forcing workload past both bars.
  What remains of [visibility](visibility.md)'s V2a: under lockstep the 30 Hz
  tier holds nothing; a registration is a whole tile at its nearest point's
  tier, and a tile too coarse is the author's lever (`windMeadowTile`); the
  measured speed bound is the fastest pair of packs yet seen, so
  motion faster than any seen shows one step past the two-pixel rule. Draw
  count is V1's. The meadow is also R1's forcing workload: measure produce's
  draw-recording share before and after.
- The visibility measurements still owed, and the unexplained readings beside
  them, are [the visibility plan](visibility.md#what-the-measurements-showed)'s.
- [medium] `PackagesBeginFrame` carries milliseconds of host work a frame
  (`RenderGraphRuntime`): the residency's capture
  (`SdfWorldResidency.Capture`), the pack and `StageChangedDraws`. Attribute
  it at the slow stops, then make each part proportional to what changed.
- [medium] A program change emits the whole program on the frame thread:
  `SdfCompositionFrameSource.CaptureFrame` runs `EmitProgram` there and hands
  only the build to the pool (`StartBuild`). The RTX 2060's warm reading put
  about a third of `produce-work` in capture; how much of that is emission is
  not measured. Emit from the delivered definition on
  the pool, as `StartBuild` already snapshots its inputs, then emit per
  changed row.
- [low] A residency builds its `SdfWorldTables` on the frame thread
  (`SdfWorldResidency.EnsureTables`). Unmeasured; read
  it on an arrival before moving it.
- [low] View placement (`WorldViewGraphHost.CompleteFootprints`) and screen
  binding (`SdfWorldResidency.Prepare`: `WorldScreenDecals.Resolve`,
  `WorldScreenBinder.TryRippleOf`) run each frame for every screen.
- [low] Walks over every row or copy each frame that the arrival memo's row
  table does not absorb: the bake's copy layout (`SdfMeshPathBake`) and two
  walks over the frame's instances in `SdfMeshDresser` outside its topology
  build (its copy comparison and its input commit); `Dress`'s
  `MeshAssetSlots` scan, which grows with the world; and the clip
  composition, which walks every copy (`ComposeSlotClips`). Unmeasured.
- [medium · unconfirmed] The boot scene's revision may never move for a body
  whose live scale moved. The stamp census answers a move once
  (`WorldBodyStampCensus.TryTakeMove`), and `WorldSceneEmitter` asks it twice
  a frame: in `PrepareFrame`, which reconciles the stamps, and then in
  `WriteRevision`, which would move the revision its consumers key on. If the
  first call always takes the move, the second never sees one. Read both on
  a body whose scale eases (Wonderland's doorway), and have one caller take
  the move and the other read its result.
- [medium] The portal crossing scan visits every population slot for every
  portal face each tick, with an occupancy dictionary write per pair
  (`WorldInstanceHost.Adjacency.cs`). A body-major loop with a bounds test
  before the occupancy write cuts it; the memo's T3 partitions it.

The frame's GPU side:

- [medium] `views` leads the root view at every stop. Open on it: its time now
  that a programless frame records the plain kernels; the plain kernel still
  spills to local memory on Vulkan and the gather's weights on Direct3D 12;
  `world.indirect off` still removes a third of views on Vulkan as the
  gather's work; the views filter's window is 11 entries wide, so a half-warp
  reading its K and tint pairs puts two rows on the same banks (read GPU
  Trace's bank conflicts, then try a row stride that clears it).
- [high] A shadow entry's whole redraw still draws every caster in its light box:
  on the seams route the far entry's measured whole is about 30M triangles over
  its entry and exit phases (`world.residency`'s `shadow.far ... tri`), the
  distant map's about 30M, the near's about 1.3M. The scheduler spreads them
  under `SdfWorldShadows.UploadVertices` and the penumbra tolerance makes them
  rare, but the far texel (13 cm) takes no level coarser than two contour cells
  of a 64 mm tier, and most of the far's casters are small meshes with no coarser
  level (`SdfMeshCollapse.Levels` stops where a level saves too little). Leads:
  draw the entry and exit layers in one raster pass so each caster's vertices run
  once; a level chain for small meshes; and draws with members (the falls'
  slots) still have no host box, draw level zero and owe every entry its whole
  layer when they move (`SdfWorldShadows.MovedEverywhere`)
  ([gpu cost](../../.claude/skills/rendering/references/gpu-cost.md#pucks-open-cases)).
- [medium] A shadow rectangle clears its texels and draws every caster in its
  column again, static ones included: the far entry's rectangles average about
  1.5M triangles on the seams route for moving casters a few metres across,
  about one a frame. A static layer the rectangle copies back before drawing the
  moving casters would cost a pair of layers per entry; weigh it against
  narrower columns (the caster's own depth span) first.
- [medium] Under a turning light every entry of every anchor ends its hold at
  nearly the same upload (the penumbra tolerance is the same angle for every
  entry), so their redraws queue behind the two spare pairs together. Stagger
  the anchors' tolerances, or let an entry lag its turn by a share of a period,
  if the queue shows in `ended-turn` against `held`.
- [low] A shadow entry's glass extinction selection marks every draw it keeps,
  opaque ones included (`sdf-mesh-occlusion.comp.hlsl`, `marking && emit`), so
  the selection marks' `shadow-<entry> glass` rows read like a second opaque
  draw of the layer although only phase 4's glass draws execute. Mark only the
  glass emission there.
- [low] A frustum that meets a glass box a wall hides still runs the glass
  trio (`SdfWorldPasses.GlassSeen`); the glass pass's occlusion lies on the
  GPU, past the host test.
- [medium] The resolve still runs at output size whatever the render scale.
  It now reads its render samples once into a tile its group shares, with one
  fog integral a sample, and shares the views pass's cheap test for an
  unmoved draw. Left from the hunt that found those: its 16-tap history
  filter against 9 bilinear taps (a look check decides), and the phase writes
  for pixels whose history moved. `sdf-composite` keeps local arrays at high
  register allocation, and the bloom passes, `Graph/place`, `sdf-mesh-bake`
  and the sky passes smaller ones. Take a GPU capture of the resolve on the
  RTX 2060's hosted leg before the next change to it.
- [medium] The RTX 2060 ran past its local video-memory budget on Direct3D
  12, so the memory manager moved storage every frame touches into system
  memory and passes that read it ran at bus speed. Puck sets no residency
  priority (`GpuBackingSupport.MemoryPriority` is read and never used). Give
  per-frame render-graph storage a high priority
  (`ID3D12Device1::SetResidencyPriority`, `VK_EXT_memory_priority`) and bring
  the fixed class under the device's spend limit. The glass sums no longer
  clear whole and nested rows no longer flip their graphs at a band's edge,
  which removes two of the symptoms and not the cause.
- [medium] The views pass's coarse shading rate saves nothing at rate 1:
  `sdf-pixel-entry.hlsli` picks the pixels a group shades by lane
  (`(subpixel & rate) == 0u`), which half-fills both warps at rate 1 and
  halves the saving at rate 3. Compact the shaded pixels inside the group
  with a wave prefix count before `sdfPixelAt`, after reading the tile-kind
  counters to see how many tiles qualify.
- [medium] On Direct3D 12 only, a session's mesh pass records every frame:
  its signature moves each frame there and stands on Vulkan. Find the input
  that differs (`world.residency`'s motion line names what met the scope).
- [low] The receiver pyramid is built twice a recording (`SdfMeshOcclusion`).
- [low] Portal sight has no counter, so `world.counters` cannot show how
  often a completed verdict hides a portal while the camera moves
  (`SdfPortalSight`). Smaller GPU leads: the views filter decodes each tap's
  normal again; and every pixel pass pays a value-returning atomic a wave for
  its work count.
- [medium] A small view is still vertex-bound by draw count. A view takes a
  group's floor where its own pixels allow (`SdfMeshBand`) and the collapse's
  coarsest levels below it (`SdfMeshCollapse.CellShares`), yet a session view
  about twenty pixels high in the east wing still draws a few hundred draws
  at about a thousand triangles each: pieces of chunked static meshes, whose
  seams stay fixed through every level (`SdfMeshChunks`), and small creations
  whose floor is already their coarsest mesh. A level that may move a chunk's
  seam where both neighbours take it, or a cull by projected size larger than
  a pixel, is the next step.
- [medium] Confirm whether the bench's default `world.indirect medium` is the
  bar's highest quality; if not, every frame reading sits below the bar's
  setting.

Stalls and hitches to attribute:

- [medium] A sustained overload at a scoped replay's cycle boundary (seen at the
  retired chess demo's, `[replay.scope: chess-demo RECORDED …]`): iterations run
  with no pacer wait, simulate and produce rising without a tick. Trace it
  across the next scope exhibit's restore.
- [medium] The endless fall's first visit produces in pieces (the window
  feeds' first binding, `WriteOwedMeshes`, `PackDynamicTransforms`, the camera
  sample's trace), and frames block in `Present` with the GPU busy, since each
  painting draws the world. Measure GPU time per view and render each
  painting view at the resolution its projected glass demands.
- [medium] A window's glass resize allocates managed memory, so a long
  approach to a painting resizes many times and a gen2 collection pauses the
  frame. Make the resize allocation-free or step the extent with hysteresis.
- [low] Young collections: fewer young objects referenced from old containers
  (the server's `StateCell`, `WorldStateRow`, `UpsertStateRow` and their
  strings, the state journal) is what shortens a gen0 pause; server GC paused
  longer and was not kept.
- [low] A body resting at the overlook pays two ground snaps a tick:
  `WorldBody.IntegratePlanarAndVerticalVelocity` searches for support whenever
  grounded, and `ResolveProgramContacts`'s own sweep at rest does not report
  it grounded. Find whether the support normal's tilt leaves a residue the
  contact write-back keeps.
- [low] Every rigid advance zero-fills the step's capture snapshot
  (`WorldBody.CaptureMotion` into `CaptureIntegrationResidue`).
- [low] A reading taken while the compositor is not composing looks like a
  slow frame, and nothing flags it; a present-side signal (the frame-latency
  wait reaching its bound) would. The Linux windows hold no display request.
- [low] The hall lift ride's `host.frames` is unread: `gallery.level 0`
  stands her before the door. Pose her inside the car first.
- [low] Pacing on a high-refresh, variable-rate display under Windows'
  Dynamic Refresh Rate: confirm the bar and VRR pacing hold in front of and
  behind another window, and that `world.target display` reaches the top rate.
- [low] Dynamic resolution adapts on GPU timing only when a display period is
  known (`WorldDynamicResolution`'s update, `displayHertz > 0`), so a view with
  GPU timestamps but no display Hertz (an offscreen render, a frame streamed to
  a thin client; unverified that those pass zero) holds its grid. Give the
  controller a target period from the view's own cadence (its refresh divisor or
  the session's frame rate).

### Bake proportional to change

Owner: specialist (rendering) · high · Next: a quiet cold bake per backend on
the integration head, which the cache sets need anyway
([verification debts](#verification-debts)); then
[the cold bake's steps](iteration.md#the-cold-bakes-steps), whose step 3
opens with sampling in one round trip a stage, the change to the bake's shape
that goes ahead of further cuts to its CPU stages. This packet holds the
defects beside those steps.

A cold bake is a long start that is tolerated while it stays reasonable, and
the figure of about a minute per backend exists to stop it drifting (AGENTS.md).
What limits one is measured
([where a cold bake's wall time goes](field-programs/research-bake-time.md)):
the kernel is a few percent of the wall time, and the rest is the CPU stages,
the store and the scheduling between dispatches.
[The bake procedure](../../.claude/skills/rendering/references/mesh-bake.md#reproducing-a-cold-bake)
says how one is reproduced and profiled.

Remaining detailed findings and smaller cuts in this area:

- [medium] The mesh store's codec is a generation behind shipped practice
  ([the audit](state-of-the-art/audit.md#11-the-mesh-store-codec)).
  `SdfMeshStoreCodec` quantises positions to an error budget, which is right,
  but stores normals as 16-bit octahedral words, indices as raw byte-plane
  deltas (about 6 bytes a triangle, per level) and compresses with zlib at its
  fastest level. meshoptimizer reaches about 1 to 1.2 bytes a triangle for
  indices and 2 to 4 times on vertices, and zstd level -1 decodes at about 1550
  MB/s against zlib's 390 (a summary, not run here). The fixes, in order of
  cost: fewer normal bits, or normals derived from the field where the bake
  can; topology-aware index coding, written independently and not ported from
  any library; and zstd, which .NET 11 carries inbox in `System.IO.Compression`,
  so it needs no vendor binary
  ([replication, how the reports were weighed](replication.md#how-the-reports-were-weighed)). Fold it with the refactoring packet's zlib one-shot item, which
  already replaces the stream adapters on this path. Check: stored bytes per
  triangle and decode time on the debug world's stored meshes, with the
  decoded meshes inside the codec's error budget (identical wherever a change
  is lossless, such as index coding and the compressor).
- [high] The frame thread's `SdfWorldResidency.Capture` and the per-view
  recording while hundreds of views stand during a bake.
- [high] `Refine`'s `Thickens` and slot numbering (`SdfSampledLattice`); the
  crossing edges are now made distinct by a sort of rented storage, not a hash
  set. The crossed-cell masks already flow from `CrossingEdges` to
  `ExtractRefined`; add no second topology scan there.
- [high] Admission: a third to a half of the bake's takes found no lattice to
  dispatch while hundreds of groups waited on the pool's backlog or on the
  memory account. The lead each admission observes is the sample probe's, a
  matter of microseconds, so the backlog's round clamps to its minimum and
  admissions are refused once the queue holds one round of workers (argued
  from `SdfMeshBakeBacklog` and the probe's scheduling, not run). The probe
  has since moved off the normal queue; read the done line's `idle` and
  `per-take` on a quiet cold bake, and what is left is the memory account's.
- [high] A cold bake's private memory climbs far past the Deck tier's 10 GB in
  its first minute, and its allocation is a frame cost too (hundreds of
  collections while it bakes). Rented and owner-charged scratch has cut a cold
  bake's allocation by more than a third; what is left is
  [the churn list](#engine-job-system)'s cold-bake entry. A bake draws on the
  machine's headroom, not the play bar (AGENTS.md), and a player build never
  bakes, so this is an authoring cost and a frame cost while baking.
- [medium] Every view renders every frame while a bake's draws are pending
  (`SdfWorldResidency.IsUnchanged` answers false on
  `SdfMeshPathBake.DrawsPending`, which now leaves out products landing ahead
  of the draws), which the frame-paced bake needed and the background GPU work
  does not. Let a still view stand while the bake runs, uploading without
  rendering (`SdfWorldTables.BindsBackgroundWork`), and measure the frame while
  baking.
- [medium] A placement whose creation is not a rigid asset (a timeline,
  drivers, effectors, field-changing lanes, cameras or faces) still opens a
  group per placement (`WorldPlacementStamper`'s `EmitPlacement`), where a
  rigid creation's static copies share one bake
  (`WorldRigidAssets.Static.cs`). Count the groups a cold
  `[sdf.mesh-bake] start` plans per unique geometry and name which placements
  still bake per copy before spending on it.
- [medium] Static bake grouping depends on spelling, against
  ergonomic-is-optimal. Design these with the item above, so grouping and
  detail derive from what the document means:
  - a static group's detail follows the whole group's size, so authors split
    one object into prototypes to keep detail (`devices.puck`, `desktop.puck`,
    `gallery/gallery.puck`);
  - a warped shape bakes alone and forces the next shape alone, so shape order
    changes grouping (`WorldPlacementStamper`);
  - every text run bakes as its own group;
  - one non-union blend makes the whole creation one scope, refusing panels,
    trims and cells on every shape;
  - folds are cheaper than copies but cannot swing, slide, carry panels or
    always collide.
- [medium · unconfirmed] `SdfWorldResidency.ReconcileGlyphAtlas` swaps the
  bound atlas texture apart from the program that names its new identity
  (`SdfProgram.GlyphAtlas`), so a bake taken between the two could store old
  pixels under the new key. Confirm whether the order inside
  `SdfWorldResidency.Prepare` rules it out; if not, bind both in one step.
  `WorldTextCatalog.Reconcile` also copies the whole packed image into
  `SdfGlyphAtlas`.
- [medium, iteration] Unconfirmed: a kernel reload may move the bake identity,
  so the next restart rebakes. Check with `puck mesh identity --against` across
  a reload's build.
- [low] Two leads from the bake's lanes, neither reproduced: a change in a
  group's material order discards an identical bake in flight
  (`SdfMeshPathBake`'s `Keeps` and `Place`), and the landing stage may judge
  its error in clamped units, several times more lenient than the field's.
- [medium] The bake closure reaches code that decides no content, so editing it
  moves the store identity: `CameraSnapshot` and `SweptBox`,
  `CodeDerivedTable`, and a group's `Outcome` text literals, which only the
  done line reads. A field the bake's code only writes (a counter set in the
  constructor) still moves the constructor's IL. Make them stop types or
  values the report words (`SdfMeshBakeReport`), with a scratch-edit check
  that each no longer moves the identity; the `m_restarts`, `m_loads*` and
  `m_planMilliseconds` counters belong in `SdfMeshBakeReport.Accounts` too.
  The bake names `SdfFrame`, so the layout of `SdfFrameSettings` is in its
  closure: a presentation-only setting added there (the reflections' row) moved
  the identity (`Puck.SdfVm.SdfFrameSettings [layout]` on the miss line) and
  rebaked every mesh. Fold only the members the bake reads, or keep the
  settings it never reads in a type the bake does not name.
- [low] The audit counts a chunked mesh's seam edges as open edges: weld the
  joined query view's coincident seam vertices, or skip edges two chunks
  share.
- [low] Each residency's bake guarantees its own progress, so several cold
  residencies under a too-small budget each admit one group past it
  (`SdfMeshPathBake`'s `TryTake`, the "admitted alone" branch); the
  process-wide rule is the job system's J1.
- [low · unconfirmed] `SdfWorldTables.SameProgramGeometry` compares the stream
  outside the shading words, so a material flipping between glass and opaque
  reads as the same geometry though it moves the draw between passes. Confirm
  with a glass flip under a live World.
- [low · unconfirmed] A group's material place list
  (`SdfMeshGeometryBuilder.Materials`) holds only the base material each shape
  names, not the ids a positional recolor reaches (`CellJitter`,
  `RepeatPolar`, `WallpaperFold` strides), so `SdfMeshLibrary.TryRenumber` maps
  only the listed ids. Check whether a recolored group taken from the library
  draws another palette's rows.

### Bake detail

Owner: specialist (rendering, sdf-authoring) · high, it blocks authoring ·
Next: fill the engine gaps first
([rendering research](rendering-research.md#engine-gaps-filled-first)):

1. **The contour rule for cells the lattice cannot resolve (gap 7):** a
   feature thinner than a bake cell is lost or faceted. The failing cells are
   already flagged and measured, so the fix is the contour's rule, not a
   trigger. [The rendering plan](rendering.md#the-contour-rule-for-cells-the-lattice-cannot-resolve)
   holds what is built, the two steps left (a crossing whose gradient blends
   two faces gives no plane; a sub-cell face closes to one crease) and the
   whole-world stored-mesh audit that checks it.
2. **Non-uniform scale bounds (gap 11,** [rendering](rendering.md#bake-quality)).
   Then the three kinds of triangle the lattice's facing does not
   judge, which the tour's remaining reds and the Moth's shin groups share
   (below).

- [high] **A hard-union crease between two curved shapes of one group contours
  as a row of teeth, one a cell**, and this is what draws the Moth's pauldron
  lips as a ragged, dashed seam. Her right pauldron's stored mesh (one group,
  the three tiers in a plain union) has its worst audit clusters on the
  cap/mid and mid/low creases (faces turned up to 173 degrees from the field,
  13 folds, 13 flipped, 108 slivers), and the stretch of the cap's lip where
  the lab's close capture draws its ink line in light dashes is the stretch
  those clusters cover, with the line clean beside it. The teeth are at level
  zero and grow with the collapse levels a close view draws (face normal p99
  18.6 degrees at level 0, 41 at level 1, 53 at level 2). The cause is the
  crease placement in `SdfDualContouring.Place`: a cell that sees both faces
  puts its vertex on the crease only where every crossing's tangent plane
  passes within `FeatureResidual` (a hundredth of a cell) of the point they
  meet at, and a curved face's own planes miss it by the face's sag across
  the cell (0.02 to 0.05 of a cell on the tiers, at 2 to 3.4 mm cells), so
  the test passes in one cell and fails in the next; where it passes, the
  meeting point can lie past `FeatureReach` (half a cell) and clamps; and a
  concave crease is never handed to the cell that holds it (`ConvexCrease`).
  A vertex left off the crease is then moved onto one face by the field
  check, so the crease alternates between vertices on it and beside it.
  Reproduce with two superellipsoids in one creation, `[0.238, 1.505, 0]`
  turned 12 degrees about z, scale `[0.104, 0.064, 0.108]`, exponent 2.05,
  and `[0.258, 1.452, 0]` turned 18 degrees, scale `[0.108, 0.054, 0.112]`,
  exponent 2.15: `puck mesh preview --shading flat` along the crease shows the
  teeth (CPU audit: 2 folds, 4 flipped, 117 slivers). Three placement changes
  each failed over the Moth's 59 groups, CPU audit, against the base's 874
  folds, 1057 flipped, 6042 slivers and 8164 faces over threshold: handing a
  concave crease off as a convex one is (920, 1091, 5918, 8379); a residual of
  a twentieth of a cell for every cell (999, 1113, 6719, 8183); the same only
  for cells that see a crease (896, 1065, 5833, 7877). None clears the
  reproduction's teeth, so the next rule is not a threshold: a crease vertex
  placed from each face's planes as a curved patch (the point on both faces'
  fitted surfaces, not their tangent planes' meeting point), or the union's
  operands drawn as meshes of their own where they cross transversally, so the
  depth test makes the crease exact. Check: the reproduction's flat preview and
  its folds and flips, then `puck mesh audit --group pauldronCap-right` on a
  device store (the CPU's crease normals differ from the device's, above).
- [medium] `SdfMeshLattice.Dims` reports two samples along a million-metre
  axis requested at 0.1 mm. The cell count saturates to `int.MaxValue` and
  adding the final endpoint wraps. Check dimensions and their product before
  forming array indices, and let the bake coarsen or partition a box that
  exceeds the sample budget.
- [medium] `SdfMeshGeometryBuilder.RelativePose` gives another slot at
  +3,000,000 m and +4,000,000 m the same key and bakes both at −2,097,152 m.
  Its rounded component shares an out-of-range sentinel with the stored
  coordinate. Carry the supported large offsets through the rounded pose,
  the key and the uploaded rows, with absence represented independently.
- [high] `puck mesh audit --cpu` still differs from the device wherever a
  lattice's gradient taps lie closer than the fixed-point evaluator resolves
  (`SdfMeshCpuField.ResolutionSpacing`, 8 × 2⁻¹⁶ m). That is every group at a
  tier finer than about 8 mm cells, which covers 178 of the Moth's 180 groups,
  each printing a `cpu taps:` line. Over those 180 groups the CPU and Direct3D 12 audits still
  disagree by 743 folds and 468 flipped triangles in sum. A judgement made with
  `--cpu` on such a group is confirmed against a store audit. Closing the gap
  needs a CPU answer of the field finer than 2⁻¹⁶ m. A narrower floor reads
  the evaluator's rounding (4 steps disagreed more than 8); the flare's loose
  bound, below, multiplies that rounding. `shape-groove-union` differs by its
  field alone (its taps match the kernel's): 32 folds and 20 flipped on the
  CPU against 47 and 14 on the device, so the two interpreters' groove-union
  arithmetic is the next pair to compare.
- [medium] `puck mesh audit` over a cold store audits only the groups stored
  at the tier it plans: over the whole debug world it read 238 of 6544
  groups and reported 6306 "with no stored mesh", although the residency
  baked 7525 meshes. A whole-world store audit needs the tier each group was
  stored at (the store records it), not tier 0 for every group.

- [medium] A small relieved union retains contour defects in both its static
  and root-moving forms: the relief1 CPU audit finds 6 folds, 2 flipped
  triangles and 16 slivers, with no open edges or uncovered crossings, in
  19,424 triangles. Reproduce with two Sphere shapes at `[-0.22, 0, 0]` and
  `[0.22, 0, 0]`, scales `[0.42, 0.32, 0.38]` and `[0.4, 0.36, 0.32]`, the
  second joining by SmoothUnion of radius 0.12, and creation noise frequency
  2, amplitude 0.12, octaves 3, seed 11. The static and moving audits agree
  in counted work and error; carrying the relief did not introduce these
  defects. Inspect the contour's narrow triangles before changing its detail.
- [high] The walkthrough tour is still red on its mesh audits:
  `puck mesh audit --cpu --prototype <id>` (`SweepMeshAudit`) finds flipped
  triangles along several of the blend exhibits' rims. Earlier counts
  came from CPU taps wider than the kernel's; on the exhibits' tiers the CPU
  now places the kernel's taps, which turned `shape-chamfer-union` from 6 folds
  and 2 flipped to 0 and 0, as on the device, so the six are read again first.
  Every quad
  of those contours faces out as its lattice edge says
  ([the contour's facing](../../.claude/skills/rendering/references/mesh-bake.md#contouring)),
  so what remains is geometry the lattice's facts do not judge, in three
  kinds, each a step of its own:
  - A vertex its crossings' planes put millimetres off the surface where the
    field check refuses to move it (`SdfMeshPathBake.ProjectCrease`: a kinked
    gradient, or one turned from its triangles): the fins where
    `shape-groove-union`'s groove ends against the ball. Along that exhibit's
    rims a cell's crossings within a gradient tap of the crease read a blend
    of the two faces, and the cell's point is drawn off its own surface;
    whether the fins are the same planes is not traced. A crossing whose
    gradient is a blend should give the cell no plane, and a vertex the check
    cannot move should return to its crossings' mean. Check: the exhibit's
    `off surface` and `turned` counts.
  - A sliver between two rows of vertices a few hundredths of a cell apart
    along a crease, and a web across the junction of two creases (a carve's
    rim meeting a box edge): triangles a degree or two past edge-on whose
    facing is their vertices' rounding. A row the lattice puts that near a
    crease should take the crease's own vertices (one row, no strip). Check:
    `flipped` on `shape-blend-subtraction` and `shape-smooth-subtraction`.
  - A face narrower than the cell between two creases, below.
  The thresholds (`folds > 0` amber, `flipped > 0` red) are right and are not
  loosened. A per-axis narrowing was worse over the whole world, and moving
  the lattice off a face only moves which exhibit is red.
- [high] A blade that tapers to a rim thinner than the 2 mm floor (two creases
  in one cell, which one vertex a patch cannot hold) contours as strings of
  flipped triangles under a square millimetre along its edges. The Moth's shin
  blades (her ivory arch bands and side panels as dilated shells) carried seven
  tenths of her flipped triangles until they became paints; the measurements
  below were read in them. `nozzleGlow-*` still shows it on
  her, and the Humble Brick's face is the worst of a wider sample; none of
  the two is examined. The contour needs a rule for a face it cannot
  resolve (close it to one crease, as `SdfSampledLattice.CloseSheets` closes a
  sheet, or refine it), and the non-manifold edges on the shins' soles sit on
  the same edges. The one detail rule exposes the defect and does not cause
  it. Read in the left blade group's contour: 940 of its 1,003 narrow faces
  lie in measured cells of stride one (2.1 mm), as triangles 0.3 to 0.4 mm
  high beside crease vertices on the shell's cut edge, where the flared field
  reads a fifth of the distance (slope 0.2), so the rule acts in the measured
  contour, not in the ring or the refinement. The CPU audit cannot judge that
  rule here: at slope 0.2 the CPU twin's values step by 2⁻¹⁶ of field, 76 µm
  of distance, and its gradients by 1/32 a component, about eight degrees of
  normal, so the planes one crease vertex of the left blade solves put the
  bottom face at offsets 0.3 mm apart, and the triangles between that vertex
  and its neighbours (0.3 mm high) turn over. The audit also counts each
  material-cut piece of a turned triangle: with the cut off, the group reads
  417 flipped, not 902. Read a remaining example in a device store audit (the
  CPU-taps item above) before changing the contour.
- [high] `shape-blend-xor`'s flipped triangles lie along the pinch curves
  where the sphere crosses the box's faces, where the XOR's two solids touch
  along a line, nearly all with a ring cell's merged vertex (a 15 mm cell's 24
  to 35 fine vertices) as a corner. Two causes are fixed: a transition edge
  whose interpolated end gives a sign the field does not share fed its merged
  piece a plane up to a fine cell off the face (`CrossingRoot.Bracketed`), and
  a piece holding both faces of a wedge whose edge lies past its block merged
  into one vertex the settle returned inside the solid
  (`SdfDualContouring.SplitAtCreases`); 94 flipped and 85 folds remain, from
  112 and 81. What remains, read in the exhibit's contour: merged pieces whose
  crease crosses their block but whose planes do not meet within
  `MergedResidual` (the curved pinch across a 15 mm cell reads 1.1 to 1.7 times
  it), whose vertex takes the pieces' mean inside the wedge and moves onto one
  face in the field check; and coarse cells whose interpolated topology joins
  the two wedges, where opposite-facing quads share merged vertices. Splitting
  those pieces as well, by face or by sheet, turned more triangles than it
  fixed (123 and 132 flipped). Declaring the seam as detail, to refine the
  pinch at 2 mm, moved the defects into measured cells and left 101 flips and
  314 folds, so the next rule is the contour's at a pinch: a crease vertex for
  a piece whose crease crosses its block though its planes miss the residual,
  and a merged piece kept to one wedge.
- [high] [Moving blends](moving-blends.md) steps 4 and 5 still need the lead's
  presented striped-neck check and the quiet-window cost of a skinned
  close-up and a crowd on both backends.
- [medium] The curvature gate refines sharp creases as turns (toes and soles
  about twice over): the samples cannot tell a crease from a fillet narrower
  than a cell. A measured cell whose fine samples are two affine faces takes
  its split as its contour stride
  ([the memo's step 4](bake-demand-tiers.md#steps-and-checks)).
- [medium] Glyphs have no CPU reference: `SdfFieldEvaluator` has no
  interpreter for the `Glyph` shape, so `puck mesh audit --cpu` and
  `puck mesh preview` bake a plaque's text empty and no audit covers text. Add
  the interpreter as `sdfGlyph` reads it, then audit a plaque.
- [medium · unconfirmed whether new] The Humble Brick's face at close range
  shows thin red lines across the screen bezel and a ragged d-pad outline,
  alike on both backends. Look again, then audit the device's groups.
- [medium] Blend groups on the static union's lattice more than doubled the
  Moth's pooled bake. Measure her frame cost on the bar devices; if it misses
  the bar, coarsen at the cause (the union's base spacing, or the level
  budget), never by returning blend groups to the 15 mm floor.
- [medium] A carve that moves against the surface it cuts keeps its rest cut
  in both fallbacks (`CreationMotionPlan.Borrows`) with no diagnostic. PUCK122
  could name a cross-owner carve in a partitioned group as it names a creased
  blend.
- [medium] A flare's field bound is loose: `SdfProgramBuilder.AxialProfile`
  builds in `1/maxS` and `SdfProgram.FlareOperatorNorm` bounds the shear with
  the chain's whole reach, so a flared primitive's slope reads about 0.22,
  which multiplies the CPU twin's rounding and makes the bake refine more than
  it needs. The bound must stay sound; the per-shape clamps of
  [the field-programs plan](field-programs.md#build-order)'s step 5 are its
  home.
- [medium] Contour folds a four-probe scan finds: a thin cone at its apex, a
  thin `ChamferedRectangle` prism, and a flared cylinder's top rim with open
  edges.
- [low] A tier between a group's narrowed final cell and its planned one is a
  second key for one mesh (`SdfMeshBakeGroup.CoarsestTier` reads the planned
  box). Measure how many such entries a tour writes before tightening.
- [high] A tapered tip thinner than about 1.5 bake cells does not bake, so a
  small creation cannot have a needle point (`WorldShapeDetail.FinestDetail`);
  a finer floor for small creations needs its cost measured.
- [low] No console command names a bake's pending groups or maps a slot to its
  creation, so a bake that does not settle is found by reading stderr.

### Residency and streaming

Owner: rendering lane (rendering, verification) · high · Next:
[the streaming and memory plan](streaming-and-memory.md#the-build-order)'s
step 5, the floor and eviction, an engine gap that goes first
([rendering research](rendering-research.md#engine-gaps-filled-first)); then
what is left of [step 7, the backing](streaming-and-memory.md#step-7-the-backing):
the mesh region and the probe scene grow in chunks of one reserved buffer
on both backends (`IGpuMappedBuffer`: Direct3D 12's reserved resource,
Vulkan's sparse buffer), so page-only reservation credit and physical
compaction remain, and Vulkan's sparse destination owes its first windowed
boot and the hardware qualification the plan lists. Steps 0 to 3 are built and owe their
windowed readings, and the indexed-read prototype owes one more window on the
build its [design for review](streaming-and-memory.md#sparse-backing-design-for-review)
was frozen at. The plan owns the decisions, the build order and each step's
check; this packet holds the defects beside it.

- [high] **The GI owners break the RTX 2060's device bar.** On the player build (Vulkan, 1920×1080; its commit is in this item's
  commit message), device memory peaked at 5.41 GB against the 4.6 GB cap, with 79 over-limit
  grants (3.47 GB) and 24,150 refusals. The owners over the limit: the probe-trace hit cache
  (812 MB), mesh irradiance (783 MB), probe feedback (498 MB) and `historyWindow` (207 MB). The
  second loop of the debug route fell from 56–59 to 33–39 iterations a second once device memory
  passed its budget, and never recovered. Size these owners from the device's quality table and
  stream what is far or unseen, rather than holding them whole. Check: the same route on the 2060
  holds device memory under its cap, and the second loop matches the first.
- [high] **Host memory: the large object heap is mostly gaps, held open by a few long-lived arrays.**
  On the 2060's player build the managed heap held 4.4 GB, 2.8 GB of it on the LOH, while a heap
  dump found about 0.2 GB of live objects of a megabyte or more: large rentals of differing sizes
  come and go between a few long-lived arrays, and their gaps are never reused. The rule is in
  [data and memory](../../.claude/skills/dotnet-performance/references/data-and-memory.md): scratch
  and tables of reference-free elements are native (`OwnedBuffer<T>`, which no longer has a managed
  mode), never rented arrays. Moved so far: every owned buffer, list and map; the simplifier's
  tables (`SdfMeshCollapse`, `SdfMeshPlanarMerge`, `SdfMeshChunks`); the far product, which a boot
  derived whole in managed arrays and now reads from the mesh store
  ([decision](../decisions/rendering.md#a-far-viewer-draws-a-worlds-far-product)); the lighting
  batch's answer words and saved hits and the probe service's part answers; a goal field's
  frozen junctions, shared across requests of one network (`NavigationRuntime.FrozenJunctions`);
  the trace scene's hierarchy, its top level and every build workspace
  (`SdfMeshIrradianceScene.Hierarchy`, the change trees); the bake's frustum watches and chosen
  readings (`SdfMeshPathBake.FrustumWatches`); the lattice's weld, crease split and refinement
  masks (`SdfSampledLattice`), the triangle grid, the trace judge's joined mesh, the store codec's
  planes, the volume's refill words, `DisjointSet` and `SpanDistinct`; and the canonical document
  serializer (`CanonicalJsonDocument`, through `OwnedBufferWriter<T>`); a composed program's
  words, appearance section and instructions, under claims (`SdfProgram.Storage.cs`,
  `SdfCompositionFrameSource.ProcessStorage`); and the probe cache's tables and entry arenas
  (`PublishArena` with an allocator, `ProbeData` naming its blocks by registry index).
  `RentedArrays` keeps only the shared pool's buckets, to `RentedArrays.MaxPooledBytes` (64 KiB,
  below the large-object threshold), so no pooled array lives on the LOH. What still
  allocates large managed arrays:
  - The presentation field's evaluator (`SdfFieldEvaluator`, built per rebuild by
    `WorldQueryField.PartOf`) compiles its stream (`CompiledInstruction[]`, about 28 MB, which
    holds references for its polygon, path and relief side data), its rotation bounds (11 MB) and
    its segment, reach and cull tables on the managed heap, about 68 MiB a palette edit. Move the
    side data to tables indexed by instruction so the compiled stream is a value of no
    references, keep the evaluator's tables in owned storage, and give the published field
    (`WorldClient.StaticField`) reader holds so a replaced field is freed only once its readers
    have left (`ReaderEpochs`). The program constructor's analysis tables (`AnalyzeBounds`' bound
    records, root frames, relief masks) still allocate about 6 MiB a build.
  - A far product derived on a miss, and every mesh the bake lands, is built as managed records
    by the planar merge, the collapse's levels and the chunk join (`SdfMeshPlanarMerge.Merge`,
    `SdfMeshCollapse.Levels`, `SdfMeshChunks.Bake`, and for the product `SdfMeshCluster.Build`)
    before the library copies it natively (`SdfMesh.NativeCopy`). Write those stages' output into
    an `SdfMeshStorage` so the library publishes the mesh they built.
  Check: the 2060's route ends under its host bar with the LOH flat across loops, and
  `puck host heap` reads live large objects near the heap's large-object bytes.
- [medium] **Read the native allocator's slack on the RTX 2060's route.** The 2060 read 1.83 GB
  committed against 810 MB named, with 8.6 GB reserved, when freed ranges were decommitted only by
  a later free and every size class committed its whole page. `MimallocAllocator`'s owner thread
  now decommits expired ranges every `MimallocAllocator.PurgePeriod`, pages past a slice
  commit as their blocks are used, and every job-pool and bake worker going idle returns its own
  heap's emptied pages to the arenas (`MemoryAccount.ReturnThreadMemory`), which no other thread's
  collection reaches. Check: committed native memory tracks the named owners within
  a stated slack on the same route (`host.memory`'s native row and its residual). If the slack
  that remains is live blocks pinning mostly empty pages, give the large long-lived stores (mesh
  payloads, the irradiance volume) a heap of their own, apart from the bake's short-lived
  workspace.
- [high] Measure the session-residency fix on the RTX 4070. A cold debug-world
  boot built 55 residencies, one for each `self`, `wonderland` and nested
  session screen of the boot world, and the device pool held 15.5 GB, mostly
  the sessions' full-resolution cascades. Two causes are fixed: sessions whose
  scene proofs carry one identity now share one scene
  (`WorldFramePresenter.AttachSharedWindow`), and a session's own view takes
  its `render.nested` quality (`WorldSessionSceneEmitter.ViewName`). The
  boot sessions cannot share the boot world's own residency: the shedding
  table deals its faces from `sheddingCards`, which withholds from them.
  `WorldViewGraphHost.ReserveArrivals` keeps one window rendering for each
  arriving residency, which is right once windows share. Still to read: the
  residency count, the device pool's held and peak bytes, and the cascade
  families at the hero spawn and in the painting wing.
- [high] On Direct3D 12 the debug world's mesh region refused meshes instead of
  coarsening, so the valley's lake, the glacier's ice and the falls did not draw
  there. The causes are fixed at their source but not yet seen in a windowed run:
  the bake's budget now never passes the limit the region's grant reserves
  (`SdfResidencySelector.Budget`, `SdfResidencyGrant.LimitBytes`), a refused mesh
  presses the detail bias on its own (`SdfMeshPathBake.Retier`), and any
  residency's pressure raises the one bias, not only the largest one's. Those
  fixes do not hold under a small device budget: the RTX 2060's Direct3D 12
  runs at its 4.5 GiB device cap, before its quality table applied, still
  read thousands of `region-refused` and `growth-refusals` cold with
  `detail-bias` 12, and 739 refused at the stage warm with the bias at 1. The
  check is a settled Direct3D 12 debug world reading `region-refused=0` with a
  raised `detail-bias` in `world.residency`, on the RTX 4070 and on the RTX
  2060 with its table applied, and the lake drawn from the `glacier` place.
- [medium · unconfirmed] Under the `rtx2060` device profile a source build's
  bakes never settled: every bake landed, but `world.wait bakes` answered
  "still moving to the detail their demand asks" for the whole wait, where
  the `rtx4070` profile settles at once. A player's build now settles there,
  since it draws stored tiers alone
  ([the player build's cache sets](#the-player-builds-cache-sets)). Whether a
  build that may bake still chases a moving tier bias under that profile
  (`SdfMeshTier.Biased`) is unread; an author on a small card would meet it.
  Two holds of that shape are fixed at their cause: a tier asked of a group
  that could plan none (a dynamic slot no active instance rides) restarted the
  settle count at every decision, and a coarser tier placed in mesh-region
  words the device refused to back waited ahead of the draws for good. The
  wait now names whatever holds (`SdfMeshPathBake.DescribeUnsettled`), so a
  source build under `rtx2060` that still does not settle says why.
- [medium] Before sparse external targets are used, retain the exact host-word
  coverage of disjoint writes across remapping. `GpuRegion.StageOwed`
  (`src/Puck.Abstractions/Gpu/Residency/GpuRegion.cs`) re-owes the known prefix;
  an external region can also write beyond that prefix. Its consumed disjoint
  words currently need its publication owner to re-owe them. Step 7 owns the
  coverage implementation and a nonzero-target, disjoint-write remapping law.
- [low] `GpuBufferPages.Lease.IsCurrent`
  (`src/Puck.Abstractions/Gpu/Residency/GpuBufferPages.cs:138`) scans a lease's
  pages after an unrelated global revision on every later check. Step 7 owns
  revision-aware retained-proof validation before sparse churn is enabled.

- [medium] Background GPU work is serviced inside the host's timer wait and
  Direct3D 12's swap chain wait (`HostWaits.PaceOn`), but not inside Vulkan's
  present wait (`VulkanRenderer.TryWaitForPresentQueue`, which has no handle)
  or a present that blocks in the driver, so a Vulkan host the swap chain
  paces at its display's rate steps it at its pumps alone: a job taken there
  reaches the queue with the frame's batch and is answered at the next pump.
  The control plane's C0.6 owns the Vulkan half.
- [medium] Two parts of the lighting's device storage are still outside its
  reservation (`SdfLightingHold`): the ray-query structures
  (`SdfMeshProbeGpuWork.Rays.cs`, `SdfMeshTraceBottoms`), whose sizes only the
  driver's prebuild answer gives, so they still arrive after the scene builds
  and lower the elastic budget then; and the trace words, which are estimated
  from each traced level's triangles (`SdfMeshIrradianceScene.EstimateGpuWords`)
  rather than measured, so the budget still moves by what the built scene
  holds past or short of the estimate. A second scene of one world reserves
  the trace words of the meshes it shares with the first again, though the
  probe scenes place them once. Ask the device's prebuild size for each traced
  geometry as its mesh is first named, and reserve the shared geometries once
  in the probe scenes (`SdfMeshProbeScenes`) rather than per residency.
- [medium] A volume's words still stand twice: the host's copy
  (`SdfMeshIrradiance`'s volume words), which the CPU reference and a
  reattach's snapshot read, and the probe service's feedback table, which the
  views bind. A relayout or a reattach also sends the whole
  volume through a host snapshot and the feedback region's staging
  (`SdfMeshIrradiance.Gpu.cs`'s `volumeSnapshot`), about three tables of host
  memory at once on the RTX 2060 at the High tier. Stage the snapshot from the
  volume words under a hold of `m_blocks` instead of a copy, and size the
  staging by chunks.
- [low] The temporal resolve's window (`historyWindow`,
  `SdfWorldPackage.HistoryWindowWords` words an output pixel, about 75 MB at
  1920 by 1080) follows the display and not the device's table, so the RTX
  2060 holds what the RTX 4070 holds a pixel. A shorter period on that card is
  a reconstruction choice for its table, which the frame budget owns.
- [low] A mesh region's staging is named for its own owner
  (`SdfResidencySelector.RegionStagingOwner`) and states no class, so a flush
  that stages more than the pool has room for is admitted past the limit and
  counted. Reserve the staging with the flush that sizes it, so the elastic
  budget leaves room for it on unified memory.
- [low] A mesh store read that finds no workspace within
  `SdfMeshStore.WorkspacePatience` is a miss. A native mesh restoring its
  parts (`SdfMesh`'s restore) then ends lost and bakes its groups again; it
  could wait as a deferred job does instead.
- [medium] A fixed reservation (a shader pipeline's replacement) is refused
  when its pool is full, and elastic storage does not yet give way for it: a
  resize or reload at a full pool keeps the installed graph
  (`SHADERPIPE_BUDGET`) until the bias has made room. The plan's step 5 is
  what gives way.
- [low] A test schedule admits no authored command (`WorldScheduleCommands`,
  `WorldSchedule`). Admit authored commands in schedules under the step's own
  principal.
- [medium] The `seams` route walks no free flight yet (its fastest leg is the
  run with the dash), and a benchmark run does not drive the mixed-sound
  recording `capture.start` offers.
- `world.instance.stop` on a routed world leaves that world's per-view
  residencies (`session$N$2`) in `world.residency`, and at the meadow stop the
  garden painting's windows stay scheduled as `waiting` for hundreds of ticks.
  Whether either is intended is not confirmed.
- `world.residency`'s per-group `resident` count and `all-resident` stamp are
  not reset by a device loss; its region line's `owed` is the truth.
- [unconfirmed] Vulkan loses the device now and then on the benchmark route
  (once near tick 9200 of a run on the RTX 2060), and recovers on the first
  attempt. `VK_EXT_device_fault` named instruction pointers, not a freed
  buffer, so it is no use-after-retire of a replaced buffer; the last
  checkpoint was the beacon eye's depth pyramid pass
  (`beacon-eye/sdf.world$pyramid`). Read the World's `stderr.log` at the
  next loss: if the fault names the same pass again, look in the ambient
  occlusion's depth pyramid (`passes/sdf-mesh-pyramid.comp.hlsl`) for an
  out-of-range read on that view's extent.
- [unconfirmed] The pane-mapping law the plan's step 4 deletes fails because
  its fake host's boot session is never reached from the walk's seeds. Check
  whether an authored root leaves a world's views unseeded in a real World
  too.
- A world field's height-field reference (`SdfHeightField.Publish`, from
  `WorldFieldEmitter`) keys a new mesh whenever a column turns wet or dry, so
  the debug world's water bakes or loads one static group again and again as
  it settles, each a store miss on its first run. Whether a reference should
  hold every column that can ever raise, with displacement closing the dry
  ones, is a design question for the field's owner.
- One group in the debug world has a mesh no draw names, not yet identified.
- [low] The mesh store keeps its most recently used sets whole and holds the
  older ones to a share of its volume (`SdfMeshStore.RetainedSets`,
  `SdfMeshStore.CapacityOf`), so on a roomy volume the sets of builds no
  checkout can produce again stand until the bytes ask for them. Retire a set
  by the age of its last use if a lead machine's store is seen to fill with
  them. A group that waits to bake takes a finer rung of its shape only when a
  group of its own bake lands it (`SdfMeshPathBake.TakeLandedRungs`); a rung
  another residency's bake landed is found at the group's plan alone.
- [medium] A headless debug world's heap walk (`puck host heap --pid <pid>
  --min-mib 2 --depth 2`, with the authority in the process) still names
  three large-object tenants the plan's
  [large host owners](streaming-and-memory.md#the-large-host-owners) table
  bounds by no step. The composed documents' bytes
  (`WorldComposedDocument`, about 36 MB in 5 arrays) and their layers
  (`ComposedLayer`, about 10 MB) stand for the whole run so that a reload
  composes only what changed; a player's process, which reloads nothing, could
  let them go once it has booted. One `FieldCellDelta[]` of about 4 MB is held
  by `WorldSnapshotStorage`. And for as long as the process runs no two gen2
  collections half a minute apart, the shared byte pool keeps the arrays a
  boot rented from it, 2, 4, 8, 16 and 64 MiB, in one thread's slots
  (`SharedArrayPoolThreadLocalArray`): the jump past 32 MiB is the shape of one
  `System.Text.Json` write of a string or raw value of about 13 million
  characters through the serializer's pooled writer, which no site has been
  matched to yet (`ContentDigest.HashText` was ruled out by bounding it). Find
  that write with a trace taken from process start, and write it through a
  stream.
- [medium] A reload or a boot serializes whole documents into growing byte
  buffers: `puck host allocations` over one `world.reload` of the headless
  debug world sampled about 520 MiB, 208 MiB of it large objects, led by
  `CanonicalJsonDocument.SerializeCompact` (128 MiB of `byte[]`: the
  writer's own buffer, the `MemoryStream` it is flushed to and the array that
  is copied out of it), `CreationDocumentJsonConverter.Write` (64 MiB) and
  `CreationDocumentJson.Read` (57 MiB). A serialization whose reader only
  hashes or compares the bytes needs no array of them. Owner: the document
  and state code, with the iteration plan, since this is the edit loop's
  garbage.
- [low] Step 2 names the trace scene's current hierarchy only: a scene a job
  still borrows after a rebuild sits in the managed row's residual until its
  last claim ends (`SdfMeshIrradiance`'s sampled owners).
- A hand-over's draw-list rebuild is
  [arrival work proportional to change](arrival-proportional.md)'s, filed
  under [frame-time findings](#other-frame-time-findings); the capture feed's
  idle cost is [media](#media-and-capture)'s.

Lifecycle lows, each argued from source and not run:

- [low] The scene upload's `Dispose` swallows faulted export work
  (`SdfMeshProbeScenes.Upload.Dispose`). Count faulted work on cancel.
- [low · plausible] A probe job cancelled by the admission timeout never reads
  as stale-scene evidence (`SdfMeshProbeGpuWork`'s `AdmissionWait`, with
  `m_traceOwed` left set), so with an unplaced mesh every query is cancelled
  in turn and the scene cannot rebuild while the bake is pending. Count the
  timeout as stale-scene evidence.

#### Memory on the Deck tier

Owner: the streaming plan's owner with the job system's designer · high ·
Next: the memory reading on the integration head
([verification debts](#verification-debts), item 2), then owned storage for
the largest tenants it names.

The memory bar and every owner under it are the plan's: the bar is read by
[its recipe](streaming-and-memory.md#how-the-bars-are-read), and
[what adds and what only names](streaming-and-memory.md#what-adds-and-what-only-names)
says how a reading is taken. The tour's memory peak at the garden crossing is
in [sweep](#sweep-and-visual-checks).

- [high] The RTX 2060 held about twice its 6 GiB host bar over the route, on
  a 16 GB machine, and the RTX 4070 held more than 20 GiB of private bytes,
  a large share of it the driver's commit, with resident pages past its own
  authored bar (`worlds/standard/quality.puck`'s device rows). Both readings
  predate the play bar no longer shrinking by bytes nobody claimed, the
  checkpoint keys no longer pinning whole programs, and the irradiance
  snapshots and frame recording renting instead of holding; the head is
  unread. Trimming tenants one at a time has not met the bar. The replacement
  is the memo's
  [one byte-accounting owner and native-storage list](engine-job-system.md#4-memory-ownership):
  the large derived products (programs' words, mesh workspace, lattices,
  probe tables) live in owned storage the account can see, bound and evict,
  and the managed heap holds only what the collector should walk. At scale a
  hub of a dozen worlds holds a dozen worlds' products, so anything a world
  holds must be evictable by the residency that asked for it.
- [medium] Under the RTX 2060's profile a player build's check declined well
  over a hundred stored mesh loads because the host account had no room to
  read them, and each kept the coarser tier it drew
  (`world.counters sdf.mesh-cache`'s `loads-declined`). The account's
  arithmetic still costs a player detail on screen; it is the same shortfall
  that refused store reads on the 2060's own run.
- [medium] The camera's clearance keeps a whole CPU field evaluator alive
  (`WorldCameraClearance`, `SdfFieldEvaluator`), tens of megabytes for the
  debug world. [The field queries design](field-queries.md) keeps it:
  it is the reference that makes every decision. What it holds is mostly its
  compiled instructions and certificates, so the cut is in their layout.
  Next: `puck host heap` on a windowed World, to name the arrays and sizes.
- [medium] The allocator's slack is never returned in play, and the bar is
  read on private bytes, which count driver commit the process does not
  touch. Read the bar on resident pages, as the bake's host bar already does,
  and trim the slack on the pressure signal.
- [medium] A managed heap of several gigabytes is still unnamed by any owner
  row. `puck host heap` names the large object heap's holder chains; walk it
  on the head and give each tenant an owner or a reason.

### Lighting and GI

Known failures the labs show on settled scenes (RTX 2060, D3D12), each judged in
its lab:

- **Lamp shadows** (`labs/light.puck`, `debug.go light-occluders`). The
  pendant is lit, and `world.occluders` keeps all five occluders for the view,
  but no shadow from the lamp reads on the floor. The room is lit evenly,
  probably because the lamp's bounce off the ceiling swamps its direct light.
  The wall-to-wall corners also show small bright smudges.
- **Screen spill** (`labs/light.puck`, `debug.go light-night`). The
  test-pattern screen and the cyan panel cast almost no coloured light on the
  walls and cabinet around them; only the bulb warms its ceiling.
- **Metal reflection banding** (`labs/shapes.puck`, `gallery.show
  shape-sphere`, camera at (0,1.5,2.6) looking at (0,1,0.3)). The copper
  sphere's underside still shows horizontal dark bands and stair-steps after the
  tangent-plane march. The next suspect is the step-budget fade (`late`), which
  jumps with the pyramid's power-of-two alignment. The structural fix is a
  cheaper march near surfaces.

Owner: next lighting batch (rendering, strongest-judgement review) · high · Next:
[what the GPU trace still owes](illumination.md#after-the-gpu-trace), the
plan's step 3: the moving-sun lockstep drain and the outdoor difference from
the CPU reference. Measure the live relight backlog under an accelerated day,
the valley at dawn and dusk, and the first frame and settled light after a
teleport. The gather hands missing cells to the coarser levels, and while a
view's new camera sample is pending its air takes no sky and its surfaces hold
the last sample's light.
[The plan](illumination.md#the-build-order) owns the steps, and the
[mesh-GI reference](../../.claude/skills/rendering/references/mesh-gi.md)
holds the fixed poses and the approaches already rejected.

The analytic occluders
([handbook](../rendering/sdf/handbook/lighting-and-shading.md#analytic-occlusion-proxy-spheres-capsules-and-boxes)):

- [medium] One solid stands for a whole creation at its rest box
  (`WorldCreationOccluders.LocalOf`), so a part that swings away leaves its
  solid behind and a creation whose box holds a rug or stools casts as the box.
  The structural answer is a solid per motion owner, riding its part's slot
  (the record's `OwnSlot` already names the body's slots), fitted from the
  part's shapes.
- [low] A session scene (`WorldSessionSceneEmitter`) carries only the authored
  occluder rows: its placements' and bodies' occluders need the session
  mirror's anchor scope.

The air's in-scatter:

- [medium] The sky's in-scatter is lit by one scalar a view, the camera
  sample's open sky (`airLight`), so a valley seen through a hall's opening
  hazes at the hall's share and a hall seen from the open hazes as open air.
  The structural answer is a share a render sample: views splits each sample's
  air at the camera sample's reach into a near part lit by `airLight` and a far
  part lit by the open sky the probe gather already resolved into the pixel's
  slot (the six-face mean of `sdfViewsSkyShareAt`), and folds that share into
  the sky-reading kinds' weights (the haze always, the fog unless its colour is
  authored) before they pack (`sdfPackSampleAir`, `sdfSampleTransport`). The
  transport stays four linear words, so the resolve filters it as it does now;
  a resolve-copied sample carries its share in the sample word's unused second
  word; and the composite and the screen-space reflection pass
  (`sdf-world-views-reflections.comp.hlsl`, which reads the history's transport
  words) stop multiplying by `airLight`. It costs one more closed-form air
  segment and one slot read a sample. It waits for the screen-space reflection
  lane to land, since that pass changes with it; the forcing case is the
  valley seen through an opening of the gallery from the nave at noon.

Light through coloured glass:

- [high] The irradiance volume does not bounce light that coloured glass
  coloured. The key light's cascades carry it: a glass that opts in with
  `glass.castsColor` adds that share of its absorption to each channel of the
  cascade's optical buffer (`SdfGlass.ShadowColorExtinction`, the buffer's
  colour plane in `frame/sdf-shadow-optical.hlsli`), the surface pass resolves
  the transmitted colour beside the primary role's visibility into the
  visibility record's tint plane (`sdfMeshShadow`, `sdfVisibilityTintWord`), and
  the light phase's door multiplies the directional's colour by it
  (`sdfLightTransmission`), so the stained glass (`stainedGlassPalette`) casts
  its colours on the nave floor. The probe trace still traces no glass, so the
  coloured patch bounces as white light and the volume lights the room as
  though the window were clear. The remaining step carries the same RGB through
  the probe trace's visibility bits (`SdfMeshIrradiance`'s capture,
  `shade/sdf-probe-trace.hlsli`), so the volume's indirect light takes the
  patch's colour. A narrower gap sits beside it: only the primary role keeps a
  colour, and the second role's visibility through coloured glass is its
  brightest channel.

The volume's cost and convergence:

- [low] The `scene-placement` cancel has no device-free law over the probe
  service itself. The volume's answer to it is witnessed device-free
  (`ASceneTheProbeServiceCouldNotBindIsBuiltAgainThoughItsDrawsStandUnchanged`),
  but the head's cancel in `SdfMeshProbeGpuWork.TryTake`, and the
  `scene-upload-stalled` stop beside it (`UploadStalled`), are reached only by a
  windowed run. A law over a fake device whose region holds a scene's meshes
  unplaced, and one whose residency uploads never carry the probe scene's
  chunks, would witness both.
- [medium] Faster probe convergence costs host time while the volume works.
  With several probe jobs in flight, one commit a batch and placement trials
  sharing rounds (`SdfMeshProbeGpuWork.Run`, `SdfMeshIrradiance.PlaceBatch`),
  the worker now reaches the authored probe budget instead of waiting on round
  trips, and its threads (`SdfMeshIrradiance`'s `BackgroundWorkers`) and the
  frame thread's job recording compete with the simulation and the frame while
  it does. On one loaded machine, the valley chapter of the `debug` benchmark
  route ran with a cold window at a simulate median of 8.5 ms and a produce
  median of 17.8 ms with indirect light on, against 5.4 ms and 13.9 ms with it
  off, and the same chapter warm showed no difference. Next: in a quiet window,
  run `puck benchmark --route debug --backend directx vulkan` on the build
  before the probe-jobs change and on the head, then the head again with
  `world.indirect off`, and read the simulate and produce medians per chapter
  beside the `[sdf.mesh-gi] done` seconds; if the cost holds, find where the
  host time goes (a .NET trace of the worker and the frame thread's `Record`
  and `TryTake`, which walks the scene's draws each take through
  `SdfMeshIrradianceScene.HasGpuPlacements`) before bounding the worker.
- [high] The irradiance scene traces each static group's floor
  (`SdfMeshDraw.Trace`, the mesh-GI reference's scene bullets), keeps the
  batch in flight across a rebuild, keeps local cubes a change misses, names a
  change as a box hierarchy and paces every rebuild by trace progress, which
  the [settle-time record](illumination/research-settle-time.md) ranked as
  fixes 2, 4 to 6 and 8. Still open: (a) a group whose floor the trace judge
  declines (`SdfMeshTraceJudge`), and a group that arrived out of view and so
  keeps no floor (`SdfMeshPathBake.Tiers`), traces what it draws and moves
  with the view and the bias; the plan's
  [stable trace mesh](illumination.md#after-the-gpu-trace) gives such a group
  a trace tier of its own sized by the probe spacing, a third product the bake
  keeps as it keeps floors, once `world.residency`'s `trace-drawn` and
  `trace-declined` counts say how many groups need one; (b) a window move still drops the batch in
  flight (`Stands`, and `KeepsGpuPublication` cancels its commit), though the
  cache keeps cells by world position; (c) the readings the record asks for on
  both backends (no `[sdf.mesh-gi] scene` line after the arrivals while the
  bias moves, `sdf.mesh-gi.local-kept` and the relight units after a forced
  rebuild, the selection's `change-nodes` and `tests` in `most-job`) are the
  lead's batched windowed legs. The tour's drains per still on the
  `[sdf.mesh-gi] done` lines measure the result.
- [medium] A held frame's hold stops at the instance. A view withheld for its
  lighting records no pass (`IRenderGraphPackageFactory.WithheldOf`), but an
  instance that reads it is only marked stale and still records its passes,
  and a residency no scheduled render reads is not driven (`SdfGpuWork.Drive`
  runs from a view's staging). Propagate the hold to the consumers the
  schedule shows, and drive every residency that owes lighting.
- A lead for the plan's outdoor attribution:
  `SdfMeshIrradiance.DescribeRelightReference`'s next-bounce discrepancy shows
  at `world.probe -3 1 -5 0 1 0` after the fixed outdoor visit with the day
  held; separate retraced hit differences, shadow rays and the CPU and GPU
  feedback gathers before naming a cause.
- [medium] A camera sample is traced and relit on the frame thread, under the
  volume's gate, whenever the lighting version advances
  (`SdfMeshIrradiance.CameraRadiance`), outside the relight budget: always
  with no device trace, and on a device until its first meter answers. Move
  them into the worker's batches (`camera-relights` counts them).
- [medium · duplicate] Each lighting capture renders a 64×64 sky map on the
  frame thread with `SdfSkyEnvironment.Render`, the CPU reference of a GPU
  kernel. Read the GPU kernel's map, leaving one implementation.
- [medium] GPU probe work duplicates memory and copies: the feedback region
  keeps a CPU copy as large as the volume (`trace-feedback-shadow-bytes`)
  beside the volume's own words (`SdfMeshProbeGpuWork.TryTake`);
  `RecordCommit` records one buffer copy per probe where one scatter dispatch
  would do; `SdfMeshProbeGpuWork.Record` reads back
  `SdfMeshProbeRelight.ResultWords` while `SdfMeshIrradiance.EndRelightGpu`
  decodes only the `SdfMeshProbeRelight.OutputWords` prefix. Pack the host
  output separately from the feedback, keeping the readback token's fence
  ownership through commit. Where hardware
  ray queries answer the trace, the device holds the acceleration structures
  and the software walk's copy of the scene both (`world.residency`'s
  `trace-structures` line), about a gigabyte together by the lane's reading:
  keep one, and judge the two paths' hits against each other with a device
  law before the software copy goes.
- [medium] The probe scenes' region (`SdfMeshProbeScenes`) gives back every
  chunk no live allocation touches only where the region is mapped
  (Direct3D 12); `SdfMeshIrradianceScene.GpuArena` never lowers its word count,
  so Vulkan's contiguous region keeps its high-water mark. Reclaim it without
  moving a published root or storage an in-flight submission reads. The arena
  and `SdfMeshRegionArena` both own keyed placement over shared free ranges:
  unify them, keeping their payloads and publication lifetimes.
- [medium] A world's session copy shares few trace geometries with the world:
  at the end of the debug route on the RTX 2060 the world and
  `routed$session$18$0$shared` held about 4.0M prefix words each and 1,954
  geometries in `SdfMeshProbeScenes`, of which 328 (30 MB) both named; the trace
  bottoms share the same 328 (`trace-structure-bottoms-shared`). Find why the
  session's scene names other meshes than the world's (its floors and tiers
  against the world's, `SdfMeshLibrary.TiersOf`) and make one world's scenes
  name one set, which also shares the bottoms.
- [low] `SdfMeshProbeScenes.RecordOwed` and `SdfMeshRegionStore.RecordOwed`
  each keep an upload slot ring: a free-slot stack, an unsubmitted count, a
  hold per recorded slot released on completion and `SubmittedOwed`. Make it one
  type both stores record through.
- [medium] Full relight, selection, metering and hit-cache paths need CPU and
  GPU parity coverage; the trace law covers miss-only directional visibility
  and the gather law receiver lookup.
- [low] A teleport brings cells relit long ago back into the window, and the
  next cycle prints `behind` with their age, which reads as overload.
- [low] What the background budget does not charge or share, by the lane that
  built its deadlines: a job run on a held frame is uncharged, two services'
  reservations are not weighed against each other, and the probe coordinator
  cuts its batch to the whole allowance (`SdfGpuWorkBudget`).
- [medium · unmeasured] The debug world's night floor (EV 2, keyed on `day`)
  lengthens every point and spot light's range by about five stops, day and
  night, since ranges follow the darkest exposure any key reaches
  (`WorldRenderExposure.Resolve`). Size ranges by the live floor if the cost
  shows.

What the light gets wrong:

- [high] The trace scene goes stale as views retier. A group whose floor the
  trace judge has not admitted traces the tier it draws (`SdfMeshDraw.Trace`),
  so the scene names a mesh the region forgets when the view retiers the
  group, and no query of that scene can be bound
  (`SdfWorldTables.TryProbeScene`). The volume now builds the scene its draws
  name once the probe service finds the installed one unplaced
  (`SdfMeshIrradiance.NoteScenePlacement`, counted as
  `sdf.mesh-gi.scene-unplaced`), where before it stopped for good, which is
  what drew the gallery's exhibits wrongly. Each occurrence still costs the
  service's admission wait and a scene build with no probe work between: five
  in the two minutes after two `gallery.go` teleports. Two causes remain.
  The judge is slow: `world.residency`'s `trace-judging` read 488 groups
  three minutes after a warm boot and fell by about one every ten seconds,
  two threads in `SdfMeshTraceJudge.Within`, so hundreds of groups trace what
  they draw for minutes; its verdict is a function of two stored meshes and
  belongs in the mesh store beside them. And a declined or unjudged group
  needs the plan's [stable trace mesh](illumination.md#after-the-gpu-trace),
  which the next item's (a) already asks for.
- [medium] Raising the indirect tier from off draws every shaded side black
  until the volume lights again: `world.indirect off`, then
  `world.indirect high`, then a walk past the hall's east wall shows the wall
  and the bushes' shaded sides at zero indirect light for seconds, against
  the rule that nothing a camera sees reads an unmeasured surface as black
  (`sdfMeshAnswers`). Find which of the restaged volume's states answers with
  an empty cube.
- [high] Emissive faces light the world only where a probe's fixed rays
  happen to meet them. The gallery hall is lit mostly by its 0.4 m ceiling
  strips (`hallStrips`), which subtend less than a probe texel, so
  neighbouring probes catch a strip or miss it and the floor shows rows of
  dark and bright blotches; point lights in the strips' places light the same
  floor smoothly. Integrate an emitter over its solid angle: static emissive
  faces as area sources in the relight's local part and, for their near
  field, in the views pass. A design lane with review; it owns the interiors'
  floor blotches and the stair treads' stains where `world.probe` names an
  emitter. An authored face can already light its near field as a screen
  does (a box's `lightsAs: Face`, `SdfProgramBuilder.EmitterFace`): the
  ceiling strips are candidates once their count fits the screen slots.
- [high] Emitter faces cover a static box's front face only. Still owed: a
  tube form for a sweep's core (the flaw's neon, `worlds/debug/gallery/flaw.puck`,
  which lights nothing), a face on a stamp that rides a slot (a pooled or
  attached creation declares none, `PoolShapeFrame.EmitterFace`), a glyph-decal
  screen's light (its slot holds no source, so the light walk skips it), the
  irradiance trace's emission reading paints at the hit, and a lane-driven
  emissive's reduction re-running as the world's lanes move (the emission
  signature folds the program and the decal revision only). Neither a screen
  nor an emitter face enters the relight (`SdfMeshIrradiance.Lighting.Capture`
  takes directionals and traced point, spot and line lights), so their light
  reaches the surfaces before them and bounces nowhere: the toybox's twelve
  pictures light their rugs and beanbags but none of the room beyond. Trace a
  bound screen's light in the relight's local part at its reduced mean, as a
  rectangle of its face's area, keyed so the local part follows the reduction.
- [high] The wrapped side's self-shadow term has failed three reviews, each
  in a new mesh-topology case (grazing self-shadowing from the receiver-plane
  clamp, multi-shell meshes oriented by one signed volume, T-junctions
  demoting a solid to a thin caster, skins whose deformation inverts winding).
  [Transmission](transmission.md) replaces it, and these close with it: the
  cascades' exit layer doubles each cascade pass's draws and adds a depth
  image per cascade; at a grazing light the filter's slope clearance
  (`SdfMeshShadowSlopeBias`) clears a parallel blocker within a few texels;
  a body clipped at a portal's glass or drawn under a mirror is a thin caster
  (`SdfMeshDraw.EnclosesSolid`), shadowed by its own lit side.
- [high] Night, from the owner's walkthrough at the lawn's trees:
  - [unverified] The jump to night. Daytime bounce stayed in the probes for
    minutes under `[sdf.mesh-gi] behind`; a jump now starts a lighting epoch
    whose relights read no probe of an earlier one, and the probes a view may
    read owe it `JumpRelights` relights on the owed allowance
    ([mesh GI](../../.claude/skills/rendering/references/mesh-gi.md)). Verify
    at the lawn's trees (no canopy glowing green from inside) and in the
    gallery's toybox with every light off, then turn the camera: a probe
    outside every view keeps its daylight until a view turns toward it, then
    relights first.
  - The settled night reads as a dim overcast day. The night look is an
    authored standard style (exposure curve, low-light desaturation and blue
    shift, the moon's colour and strength), never an engine default; the
    night exposure is the lead's call.
  - A brief bright glow around 20:00, at one moment and angle, has not been
    captured; the same burst shows near-whole-frame changes about every 2.4 s
    at small mean luma, probably stepped relighting or exposure.
- [medium] The outdoor lighting has no direction: a pale grey-blue sky, a
  white sun key, hard black shadows with no sky fill, no rim and no aerial
  haze, and at noon the meadow lies in the east wall's shadow. A
  lighting-direction pass with the owner; the
  [terrain pass](terrain-pass.md) covers materials, haze and far shadows.
- [medium] A concave carving does not read as a hollow
  (`shape-blend-subtraction`'s bowl): 2 m probes cannot resolve a 0.6 m cavity
  and screen-space AO darkens it only mildly. The fix is a cavity term (baked
  AO or bent normals). Soft wedges also remain behind furnishing edges where a
  point probe is truly blocked; a finite-extent probe is the design to try.
- [medium] The debug world's light switch is a geometry change:
  `gallery.lights.all` swaps the hall's dark prototypes for lit ones, so it
  retraces probes. The relight reads a lane-driven emissive as zero
  (`SdfMeshIrradiance.Shade`); read the lane's value there, then author the
  switch as a lane.
- [medium] A surface no published probe answers is lit by the view's camera
  sample (`sdfMeshAnswers`). Re-confirm the far-east level-2 view at
  (47.6, 9.1, 23.3) and the valley summit on both backends after a `debug.go`
  cut; its reflection still takes the open share and the sample's grey mean.
- [medium] After bake-scale, member normals stay unit length while root
  normals take the inverse scale, so a triangle spanning both interpolates a
  lighting that changes with body scale (`sdf-mesh.hlsli`): the likely cause
  of thin bright lines under a quarter-size Moth's back band plates. Normalize
  both after the scale. Repro: `body.pose 6.16 0.07 30.43 23 0 0` at scale
  0.25 with `view.override camera look 6.40 0.30 31.05 6.16 0.24 30.43`.
  Other candidates are shading lengths in world units that do not follow a
  body's scale.
- [medium] The stairwell's flight B enclosure reads black on its side walls in
  `indirect` while treads and landings are lit: `world.probe 12.3 3 37 1 0 0`
  answers from a valid probe whose cubes read far darker than across the
  divider. More bounces or a finer lattice there.
- [medium] The Vulkan stairwell lit and indirect pair has a sharp dark bow-tie
  patch on a middle tread, absent in its baseline; isolate geometry and the
  moving bake from probe interpolation. The Vulkan sweep also flags the
  cumulative moving-bake cap counter rising, cause unisolated.
- [medium] The coarse probe levels' far field, beside the plan's
  coarse-level visibility step: the level table is engine data
  (`SdfMeshIrradiance.LevelsOf`) a world cannot choose beside
  `render.indirect`'s tier, and coarse surface maps may want higher angular
  resolution if an atrium taller than its probe planes still seams. Re-check
  the far-wall stops (`finding-teal-roof`, `gallery-entrance`, `devices`,
  `desktop`, `rate-range`, `camera-course`, `stage`, `jump`, `flight`,
  `noclip`, the garden return portal).
- [high] Attribute actual visible shadow samples to their casters and refine
  probe demand inside occupied static geometry. The current probe selection
  rules out an off-camera interior cell when no bounce surface can read it.
  The [display demand decision](../decisions/rendering.md#presentation-demand-follows-the-paths-to-a-display)
  describes which readers must survive a camera turn.
- [high] Carry lighting inside a [moving room](../decisions/rendering.md#placing-a-rigid-space)
  when its sources, casters and receivers move together. A probe hit in
  `SdfMeshProbeDepth` records distance, material and normal. Reusing it
  across a scale change also requires identifying which geometry moved and
  which light paths crossed the window. The gallery floor changes brightness
  while the world-space grid and cascades catch up.
- [low · one reading] Auto-exposure's first indoor stop after the lawn settled
  late on Direct3D 12 and not on Vulkan. Repeat it before treating it as a
  defect of `SdfExposure.Meter`.
- [low] The camera sample's open-sky share (`airLight`) reads about 0.42 on
  the open lawn at noon where `SDF_MESH_IRRADIANCE_OPEN_GROUND_SHARE` means it
  to read one; check the probes-source path's per-axis sky shares.
- [low · unconfirmed] `render.indirect.bounces` is an on/off switch: bounce
  converges toward the multi-bounce limit, so interiors lit mostly by bounce
  may read brighter than intended and a switched-off lamp's bounce fades over
  the sweeps.
- Indoors a cel style tints bounced light as its shadow band, and
  `world.debug-view shadow` paints unqueried pixels white like lit ones.
- The day cycle's hold is `world.row.set state day advance …`, which no
  authored command may run. A rule effect that writes a row's advance rate
  would make it a `commands` row or a binding.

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
  (re-read them after the finest probes' blocker-evidence rule, which closed the
  teal room's wall foot and vertical corner); bright bands in the painting wing and
  camera-bay roof; curved bands on the level-3 stairwell wall; the garden
  portal's dark horizontal strip; the REVOLVED floor's diagonal patches and
  black rectangle; the wing's north-east corner remnants.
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

Owner: rendering (GPU leg, the lead scheduling the GPU) · medium · Next: one
draw identity, which visibility's V1 and V2 build on; then Vulkan's crossing
frame and the pixel-pass gap at locked clocks.

- [high] **A split of the open submission batch mid-frame can re-arm an
  outstanding fence.** A shadow entry built during a residency's upload created
  a timestamp heap through `DirectXDeviceContext.CommandQueueHandle`, whose read
  splits the open batch; the split's owner fence (`GpuSubmissionBatch.Split`,
  the last deferred fence) threw "A submission is already outstanding on this
  fence" in `GpuBatchedSubmissionFence.ArmBehind`, and the D3D12 World stopped
  (`gallery.go shape-superellipsoid-8` after a cold bake on 144b1dd5fc). The
  heap path now reads `SubmissionQueueHandle`, which submits nothing, but every
  other `CommandQueueHandle` reader that can run while a frame's batch is open
  (mapped buffers, exportable images) can still reach the same throw. Find why
  the owner was already armed or aliased, and make a mid-batch split safe or
  have the door refuse it while recording. GPU lifetimes are a review-only
  hazard class.
- [medium] **One Direct3D 12 device hang on the RTX 2060, undiagnosed.** A
  benchmark route (`world.benchmark run debug loops 2`, D3D12, 1920 by 1080,
  `world.device-profile rtx2060`) lost its device once with
  `DXGI_ERROR_DEVICE_HUNG` (0x887A0006) in loop 2's garden painting chapter;
  four later routes on the same machine have not repeated it (the commit that
  records this entry names the build). If it recurs,
  keep the World's stderr log and the last checkpoint the route wrote, and
  read the hang's last recorded passes (`gpu.capture`, or the device-removed
  breadcrumbs if enabled) before changing anything. Check: a route that
  passes the garden painting in both loops with no device loss.
- [high] **One screen row of the main view is unwritten at some window
  sizes.** At 1600 by 900 on Direct3D 12 (RTX 4070), a one-pixel row at about
  y 488 across the left 77% of the frame reads no hit in the visibility buffer
  (`world.view.pick primary 0.3 0.5433`: `kind=0 placement=none`, the row
  below: the floor), standing in every presented frame; 1280 by 900 and the
  frame bar's 2560 by 1421 show none. A dispatch or tile cover that rounds a
  size not divisible by its group, or the one placement pass's rect math,
  are the first suspects. Check: the row is absent at 1600 by 900 and at a
  few odd sizes on both backends.
- [low] **The windowed frame bar opens at 2560 by 1421** on a 1440-high
  display, because the window's decorations take the difference; a frame-bar
  reading names the size it ran at, and a borderless window would give the
  full 1440.

- [medium, before V1] Draw identity is tracked twice and the occlusion visible
  bit uses neither: a per-mesh identity counter in `SdfMesh` (read in
  `sdf-mesh-selection.hlsli`) beside the residency's per-index identity for
  motion history (`SdfWorldTables.MeshRegion.cs`), while
  `sdf-mesh-occlusion.comp.hlsl` checks none. A renumbering at the meadow (an
  inserted draw, or the landing subset) hands each blade a neighbour's level
  and visible bit: a cost spike and a pop. One per-record generation checked
  for both; V1 swaps it for instance identity.
- [medium] The bake's output differs by backend: from empty stores each
  backend repeats its own sample and triangle counts, and Vulkan's differ
  from Direct3D 12's by a small fraction. Find it with the two backends'
  `[sdf.mesh-bake] slow` and per-group counts; a bake whose geometry depends
  on the backend is a defect.
- [medium] A Vulkan cold bake once lost the device on the first frame a nested
  session view drew a glass draw (a page fault in `glass-shade`), and no
  longer reproduces after the glass skip and the full-allocation clear, so the
  cause is unnamed. A loss now lists the objects bound at the fault address
  (`VulkanDeviceAddressBindings`): fix the object the next report names, and
  close this after a further batch of cold bakes stays clean.
- [medium · unconfirmed] The World descriptor set is one per ring slot,
  rewritten in place when the binding revision moves
  (`SdfWorldTables.WorldSet`), on the argument that no revision changes
  mid-frame; `ScreenContent` bumps the revision in two places not shown to run
  only between frames. Prove it or move the bump to the frame boundary.
- [medium · unconfirmed] Vulkan's GI trace fell behind on a running debug
  World (`[sdf.mesh-gi] behind`, relit far under needed) and printed no `done`
  after minutes. Compare base and tip on Vulkan before calling it a
  regression.
- [medium] On Vulkan a crossing frame costs several times Direct3D 12's: tens
  of milliseconds of produce, the view nodes' first submissions after a
  reconfiguration blocking in `vkQueueSubmit`. Steady Vulkan frames also
  alternate long and short around the mean, the pacer waiting a full period
  after a short produce.
- [medium] Vulkan's pixel passes run about a quarter slower than Direct3D 12's
  on the RTX 2060 at live clocks and its compute passes more, with no clock
  state read; at locked clocks on the RTX 4070 no gap shows. Re-measure the
  2060 at locked clocks or by replay before treating the gap as real.
- Settled parity in the lift shaft: a cold Vulkan shaft is near-black with no
  meter until its static draws and the GI complete, and its meter then reads
  well below Direct3D 12's at the same EV100 while other geometry bakes.
  Repeat with all geometry settled, and verify the whole gallery on both.
- A cold-bake windowed Vulkan boot allocates heavily, with collections
  pausing the frame thread for seconds in all. Re-read it quiet; if it holds,
  find what a cold bake allocates.
- Vulkan's board-integrated boot: the patrol reports dozens of stalled and
  hitched points, worst near a second at (49,25), where the pre-board patrol
  had a handful. Cause unconfirmed.
- [medium] Harden the Direct3D 12 binding and bring-up paths around a device
  removal (none of these is yet shown to have fired): descriptor writes
  (`DirectXGpuBindings.WriteBuffer`, `WriteSampler`, `WriteStorageImage`,
  `ViewSlot`) and `AllocateSet` write into a pool's heap addresses without
  checking the heaps are still the device's, so a write between
  `DirectXDeviceContext.Recreate` and an owner's `OnDeviceLost` lands in
  released memory; `DirectXDeviceContext.EnsureCreated` brings a device up
  without a lock; pipeline, pool, set and command-buffer tokens are bare
  `GCHandle` values with no generation (`DirectXImageViews` shows the checked
  form).
- [low] The draw path's lows: the box cull exists in C# (`SdfMeshCull.Keeps`)
  and HLSL with nothing keeping them equal; Vulkan never checks
  `maxDrawIndirectCount` (`VulkanGpuRecorder`), so a world past 65,535 draws
  breaks on a spec-minimum driver; the single-slot Vulkan fallback grows CPU
  recording with candidates and hard-codes the mesh push stages in the generic
  backend; the wave-sum proof assumes 64 lanes; per-geometry facts are copied
  into every draw record and the level count is stored twice; a mesh with 256
  or more levels throws at staging instead of being refused where it is built;
  stale comments in `SdfMeshOcclusion.cs`, `SdfWorldPassRecorder.cs`, `SdfMesh.cs`,
  `sdf-mesh-shadow.vert.hlsl` and `IGpuRecorder.cs`; and, unconfirmed, a
  discarded recording that grew history leaves it uninitialized.
- [low] `ShaderPipelineRenderNode`'s frame recording is several machines with
  no one owner. A `FrameJob` owning the recording, the cadence checkpoint, the
  copy recording, the publication and the error generation fixes these
  together: `LastRecordError` is sticky across a device loss, so a waiting
  frame reads as refused and armed captures are refused; the published layout
  and binding are assigned while recording, so a paused step that fails leaves
  captures reading the ring image in the wrong layout; `AbandonRecording`
  disposes the old command pool before creating its replacement.
- [low] `VulkanImportedWritableImage.BeginWrite` submits the queue family
  acquire through the queue door every frame, splitting the frame batch.
  Defer the acquire into the batch. Vulkan also counts four more host-visible
  uploads on every pass than Direct3D 12 in `puck counters`; check that
  against this acquire first.
- [low] The drain split is attributed to different cells on each backend:
  Direct3D 12's `WaitIdle` splits through the queue-handle read with cause
  `QueueDoor`, Vulkan's with `GpuQueueCause.Drain`. Use one form.
- [low] The Vulkan pipeline-statistics readout reads the logical device before
  checking that naming is on (`VulkanGpuPipelineFactory`); move the guard
  first.
- [low · unconfirmed] `SdfMeshProbeGpuWork.Scene.cs` fills a merged upload gap
  with the new export's view of the words, so words only the old published
  scene owns would be zeroed if that upload were cancelled.
- Full GPU-based validation at the standard stops after the Direct3D 12
  caller-stated layouts and batched submission: the attempted run did not
  complete.

### Linux bring-up

Owner: rendering (on a RADV machine) · medium · Next: the owner's call on
filing the ACO defect upstream, with a capture as its repro.

- [medium] **RADV's ACO miscompiled the spilling gradient kernel.** With
  SPIR-V compiled at `-O3`, a share of the `sdf-mesh-bake-gradient` points
  lattices of every cold moth lab read back all zero on RADV (a Mesa 26.2
  development build, native Vulkan): their samples took `sdfIsaErrorHit` at
  `mapCore`'s ascending-segment check, because the lattice's one instance's
  range came back after it was walked, and `puck mesh audit` found the rest of
  that bake's meshes corrupt too. The build now compiles SPIR-V at `-O0`
  (`ShaderCompiler.StepsOf`), where the kernel needs less than the register
  file and spills nothing, and a cold moth lab reads no error samples. The
  defect itself stays in ACO for any kernel that spills.
  - The code is sound: a GPU readback shows each failing lattice's instance
    mask and summary words correct (one bit); every path of
    `sdfNextVisibleInstanceRange` assigns its outputs; the kernel's SPIR-V
    validates, its only subgroup ops and barriers are the work counters' tail
    in uniform flow (`puckAddGroupWork`), its three `OpUndef` are float
    loop-entry phis, its only groupshared words are the counters', and it
    reads the instance masks through the read-only view alone.
  - Only ACO's pre-RA scheduler is implicated: the error hits are unchanged
    under `RADV_DEBUG=nocache` with `ACO_DEBUG` unset, `novn`, `nosched-ilp`
    or `nosched-vopd`, and gone under `nosched` or `noopt`. Any store or read
    added near the error path hides it.
  - At `-O3` the kernel spilled: at the 256-VGPR ceiling its ACO IR held well
    over a thousand `vgpr_spill` scratch loads and stores and as many SGPR
    spills and reloads, the same with and without the scheduler, since ACO
    spills before it schedules (`RADV_DEBUG=shaders`). The likeliest mechanism
    is the scheduler reordering around that spill code.
  - Upstream filing is the owner's call. A RenderDoc capture as the repro is
    still owed: `gpu.capture` under `--capture-tool renderdoc` on Vulkan
    writes frames holding two queue submits and no dispatch, not the World's
    frame, so the capture path itself needs fixing first.
- [high] **A heavy rebake still costs the frame its bar.** While the gallery
  root rebakes most of its groups (after a window resize), the GPU is busy
  about 30 ms a frame and about two thirds of frames miss, though the bake
  workers stand back on the CPU (`HostThreadClass.Background`). The bake's GPU
  submissions take no share of the frame's GPU budget, and a .NET thread-pool
  thread at the default class takes a whole core beside them. The bake's GPU
  work needs a per-frame budget, and the work on the runtime's thread pool
  needs a home in a classed pool.
- [high] **The field pass's cost grows with the objects near its plane.**
  `world.slice.live camera mode both` in a settled gallery root loses the
  device on RADV: one field dispatch outlives the kernel's graphics-ring
  timeout, the ring is reset, and the World's recovery aborts. The relight
  readback's garbage `traversal faults` in the same log come from that reset,
  not from a layout mismatch. `sdf-world-field` walks every field entry
  (`SdfFieldEntries`) whose sphere could beat the pixel's best, one `mapCore`
  call each. Near the avatar about 130 entries overlap, so in distance mode a
  pixel walks hundreds of entries and the pass takes seconds a frame; the
  gradient's four taps multiply that past the timeout. Each tile walks its
  entries nearest first, which does not help where entries overlap. The fix is a walk whose cost follows the instances that can win
  at a point, not the objects whose spheres overlap it.
- [medium] **Tests that fail only on Linux.** `RunDirectorySweepLawTests`
  (path too long, symlinks), `TemporaryDirectory`'s symlink teardown,
  `WorldDocumentCarrierLawTests`' ordering, and a hang in `Puck.Shaders.Tests`.
- [low] **The MCP World build's refusal names no error.** A refused
  `puck_world_start` build said "no error line" and quoted the build's last
  lines, which showed only projects building.

### Author shaders

Owner: rendering · ordinary · Next: [the memo](author-shaders.md#the-remaining-steps)'s
step 2 legs on the RTX 2060 and the Deck, then step 5, the work bound
calibrated and the device-loss quarantine, then step 6, the engine's layers
migrated to standard programs.

- [medium · unconfirmed] One authored program edit compiles two sets:
  `shaders.compiler.runs.dxc` rose by 4 per edit on both backends where views
  and glass make 2, likely a requested set overtaken while the active and
  declared sets move on different frames.
- [low] A player without a shader compiler shades a program its documents do
  not declare through the interpreter: the prewarm (`world prepare`) compiles
  and reflects only the declared program sets, so a frame holding another
  program requests a set no shipping cache holds, and a player with no DXC
  cannot compile it.
- [low] `SdfWorldPipelines.Acquire` leases `ViewsPlain` and `GlassPlain` up
  front beside the interpreter pair, so every boot builds both pairs while a
  world uses one. Making the pair a demand (`SdfWorldPipelines.AcquiredOnDemand`)
  needs the frame that first lacks or gains a program to wait on its pipeline
  without a stall.
- [low] Extracting `bloomSelected` added 48 alloca stores to `place.comp`'s
  DXIL with identical arithmetic; a GPU timing of `place` shows whether the
  driver removes them.

### Ink

Owner: rendering, one lane a step · ordinary · Next:
[the plan](ink.md#build-order)'s step 1, the presented bursts that say whether
a searched line and the hatching hold in motion, then step 2, which deletes
the toon and curvature built-ins the standard package no longer reads; no
other lane renames that vocabulary meanwhile. The ink phase, the edge search
and the standard's ink are built ([what is built](ink.md#what-is-built)).

- [high] The edge search is over [the frame budget](frame-budget.md#the-budget)'s
  ink share: about 0.9 ms at 2560 by 1440 against 0.4, scaled from a lane's
  reading in a smaller window, taken while each tile entry read its draw's
  record for the object key. The key and the clip bit now ride the visibility
  record (`SdfVisibility`), so the search reads no draw record. The lead's
  quiet window reads `views-filter` and `views` at the bar's size with and
  without `SDF_VIEWS_OMIT_INK`; if the share is still over, the next cut is
  seeds written by the surface pass, which already holds each hit.
- [medium] `world.shaders.reload` and `world.reload` reach the boot world
  alone: a federated world a seat has crossed into (the city) keeps its
  kernels and its documents, so its look cannot be iterated without a
  restart. Found styling the city's ink.
- [low] The material cut now shares the contour's crease threshold. A chamfer
  whose faces meet between that threshold and the old one has not been looked
  at since; capture one material seam there.

### Temporal shimmer and cadence flicker

Owner: integration rendering follow-up · medium · Next: the still-view burst
on Vulkan and at 2560 by 1440 ([verification debts](#verification-debts),
item 1).

- [medium] A one-output-pixel bright vertical line inside a floor
  reflection, tied to the scene: the light lab mirror room's grazing view
  (`view.override camera look -46 0.75 -10.5 -36 0.75 -12.5 60`, EV 12.5),
  inside the window's reflection near its right edge. With reflections off
  it is gone; the march (8–15 reads, none exhausted), the records (share 1.0,
  luminance within 0.5 % of the cell two to the left), the views read and
  the floor's surface all measure uniform across it, and reading history
  level zero keeps it. Being narrower than a reflection cell, it points at
  the temporal upscale or the resolve clamping one output column. Next: the
  four-cell blend's tent and plane weights across the jitter phases, then
  the resolve's clamp at that column. Beside it at the same view, red and
  blue single-pixel dots along the output's bottom row (y about 1075 of
  1080), faint on the default build.
- [medium] The still shimmer on an 8-frame cycle did not reproduce on
  Direct3D 12. Over 25 presented frames of a still part of the hall at 1280
  by 900, no pixel's luma ranged past two levels of 255 at render scale 1,
  and at render scale 0.75 at most 21 pixels a frame changed, by under one
  level. A capture's changed-pixel counts include every moving body in
  frame (the Moth's idle, the companion's hover, the grass), which reads as
  a shimmer of half a percent of the frame: judge the still region alone. The
  stationary window now keeps one colour word a phase with exact coverage, and
  the feature memory, which cycled on the period, is gone
  ([reconstruction](frame-budget.md#reconstruction)); a still pixel under
  steady light shows the same bits every frame. What can still cycle is a pixel
  that keeps restarting its window (a receiver the validation flips between
  phases), which shows the clipped resolve; a burst of a still view on both
  backends at 2,560 by 1,440 says whether any remain. The press's shaken words
  smear because moving glyphs are averaged by the history
  ([the press](../game/press.md#what-it-does-not-do-yet)), which is its own
  item whatever the still view does.

- [medium] The off-mode sill burst once showed two paired flashes about 11
  presentations apart, and has not reproduced since the shaft lintels were
  moved off the slab top. No run has qualified a cadence refresh: the far
  entry's rate is authored (`farShadows`) and the world's shadows are cached
  (`SdfWorldShadows`), so a re-run reads the shadow entries' counts
  in `world.rates` beside the flashes. Region 0.36 0.78 0.32 0.1;
  `body.pose 16.15 13.57 37.28 191 0 0`;
  `view.override camera look 15.508 16.895 33.842 16.155 14.57 37.279 55`;
  lift held open at level 3. No far-shadow, GI or screen refresh is proved
  responsible. Re-measure it with the display on at a quiet cadence, refresh
  holds active, on both backends.

### Standing passes

Owner: integration rendering follow-up · medium · Next: the companion's rate.

A pass signs with the changes its own draws can show
([decision](../decisions/rendering.md#a-pass-stands-on-what-it-can-show)), so
what keeps a pass rendering on a still frame is now each of these, in the order
`world.residency`'s motion line and `world.counters render.record` show them on
the debug world:

- [medium] At the stage spawn the main view's shading and cascade scopes are
  met on most stagings by the companion (`body:42`, a hovering `companion`
  creation beside the player), which drifts while it hovers, so it counts as
  moving and poses at the stride tier (60 Hz at about 250 px/m). Whether a
  hover's drift should rate as a stride is a question for the body rate
  (`WorldCreationInstances`' `BodyHertz`): its root target moves by
  millimetres. The lawn grass (30 Hz) and the falls (60 Hz) are real motion.
- [low] A staging judges changes in batches of consecutive rows
  (`SdfWorldTables`' `FlushMotion`), whose bound refuses a batch for a scope in
  one test. The bound is derived from the rows' boxes; the owner's rate sphere
  (`WorldCreationInstances`) carried with its changed slot run through
  `SdfMovedTransforms` would refuse it without visiting the rows.
- [low] An opening's emission reaches every scope that shades, since no peak
  bounds the luminance it shows; a bound from the window's exposure share would
  let a view out of its reach stand.

### Depth of field

Owner: rendering, after a research round · ordinary, the owner's go-ahead ·
Next: the research round, once the frame bar is known, since it adds a
full-screen cost and decides how a post pass works.

- Puck has none. Weigh the separable complex-kernel circular bokeh
  ([Garcia, GDC 2018](https://media.gdcvault.com/gdc2018/presentations/Garcia_Kleber_CircularDepthOf.pdf))
  against gather with tile dilation, with near and far layers handled
  correctly (the simplified complex-kernel form blurs with one radius per
  pixel and lets sharp foreground bleed), and a Puck-native option: defocus
  traced from the field's exact depth where a view renders the field.
- It is a mechanism, not a look: focus distance and aperture are
  camera-program operations, off by default, opted into by the standard
  package or an author.
- Proving cases in the debug world: the avatar studio's photo area (a focus
  pull on the subject), Wonderland (shallow focus as the scale cue), and
  portals and screens (focus marking the frame or the world beyond); the
  walkthrough's studio inspection stop reads it.

### Certified field contact

Owner: geometry and bake lane (sdf-authoring, rendering, physics) · medium ·
Next: box and ellipsoid bodies, then clearance close to a slope. Relief
colliders and the field provider read one certified surface solve
(`FixedFieldColliderContact.Solve`); the terrain pass's step 5 is this packet.

- [medium] Box and ellipsoid bodies solve from their centre
  (`FixedFieldColliderContact.SolveVolume`): the support along the measured
  normal, not the volume's own nearest point. Cover the volume with core
  spheres as the certified sweep does (`FixedFieldContactSolver.WalkCores`).
- [medium] Clearance within about a third of a metre of a slope is unproved:
  the proof's box is axis-aligned, so on a slope its corners protrude past the
  reach sphere, and a capsule 0.3 to 0.5 m above a 13° to 20° slope is
  `Unproved`. The step-up's across move and the carry release refuse such a
  pose. Three axis slabs cover the sphere with less excess, and an oriented
  box in the surface's frame removes it; either costs more box walks per
  unproved query, which are few.
- [medium] A body at a hard subtraction's convex crease is unproved: all of
  the headless sweep's `physics.contact.field-unproved` comes from
  `range-walker-10` on the river channel's bank (`riverChannel`), where
  `max(box, −cut)` reads the box term the cut removed. A proof needs a bound
  that follows the crease: the box split where `max` changes operand, or the
  cut's analytic surface read across it.
- [medium] Relief bounds for non-exact primitives
  (`WorldColliderSet.CopyReach`, `SdfSolidGeometry.DilationGain`): a primitive
  whose own unit field reads under its distance (the cone family) grows only
  by the reach. Take each shape's gain from the evaluator's reach
  certificates.
- [medium] A carved creation's contact narrows to its analytic pieces only for
  hard unions and hard subtractions (`FixedFieldPartition`); any other blend
  leaves every query on the field solve. An operand blended over radius k
  reaches only where its own field reads under k, which the reach certificates
  (`SdfFieldEvaluator.Certificates.cs`) can bound.
- [medium] `world.collision.probe` (`FixedFieldContactSolver.Probe`) answers
  nothing at a third of the points of a 1 m grid around a lawn flat-crown
  tree, can read the floor 6 m below a crown 0.3 m away, and inside a solid
  reports an exit that runs through other solids. Contact does not read it;
  check its projection and bracketing against the Superellipsoid's
  lower-bound field.
- [medium] The Superellipsoid's field (`SdfFieldEvaluator`, `mapCore`) is a
  1-Lipschitz lower bound whose far value is its least radius over its
  greatest times the true distance, so a sphere cast accepts a hit several eye
  radii from a flat crown and the cull certificates (`SdfFieldEvaluator.TryLocalCertificate`) cover
  no Superellipsoid. A maximum with the bounding sphere's distance keeps the
  zero set and tightens the far field in both interpreters, which now share
  one formula (`SdfFieldFormulas`), so the change is made once.
- A ground snap's support distance against a field collider brackets the
  collider's push by halving the reach (`FixedSupportDistance.FieldProbes`).
  A directed certified descent would replace it; `CertifiedFieldSweep` lives
  in `Puck.SignedDistance`, so the field collider would carry it as an
  `ICertifiedSweepQuery` the World supplies.
- [low] Relieved instances are never culled from `WorldSolidField`'s program:
  `NoiseDisplace` has no reach certificate (`TryCertifyInstance`).
- [low] The Moth creeps 0.04 m in x over 3,000 ticks standing at the rim;
  cause unknown. The terrain pass's 58° face check is not yet run on the
  certified solve.
- Contact cost at the rim: further cuts are contact over the job system's
  parallel partitions; an octave cut is only the drawn relief's own cut, never
  a contact approximation.

### Collision versus drawn mesh

Owner: next geometry and bake lane · ordinary · Next: the groups sharp boxes
left worse, then the valley sectors' buried colliders.

- [medium] Moving solid fields have no spatial culling in
  `WorldColliderSet.MovingField`: each active row evaluates its creation's
  field bounds even far from the body. In the isolated carved-support field
  scenario, the same ten-tick body path with size zero and size one counts 40
  `physics.contact.field-bounds` queries in either case; the active distant
  solid adds 347 `sdf.bounds.evaluations` and 5,552 `sdf.bounds.instructions`
  (zero when absent). A plain outside-box rejection cannot replace the raw
  distances and intervals the union promises. Give the moving set a bounds
  hierarchy and a query contract that distinguishes a positive clearance
  certificate from an exact field value; prove skipped rows cannot change
  contact, raycasts, navigation, gradients or materials. Verify with the same
  pinned paths and counters, with many distant rows and a nearby carved row.
- [medium] Sub-cell features draw badly where boxes touch or a thin layer sits
  inside a union. `puck mesh audit --cpu` reads these worse since boxes became
  sharp: `goTable` (its flush face prisms' seams), `hall-floor-2` and `-3` (a
  sliver and a shading band where a strip meets the slab's ceiling finish),
  `wonderland-room` and `hall-floor-0` (flat tops read turned 180 degrees,
  unexplained), the lift doors, and `device-humble-gaming-deck-television`'s
  open edges. The interior field measures to the seam and the contour's
  normals (`TryNormal`) read it. Patches that rewrite gap samples opened more
  holes than they closed; the fix is a field that is a distance across a
  seam, or crossings and normals that never read an interior sample. Not yet
  run: `puck test worlds/debug --jobs 1 --reproduce` and a lit windowed look
  at the stairs.
- The 178 witnesses the colliders report counts as uncertified all lie on the
  valley sectors' terrain masses: the render cuts each mass's buried part at
  the floor plane (`terrainFloorCut`) while contact collides each mass whole.
  Either contact takes the same cut, or the report counts those witnesses as
  buried.
- A solid screen collides as its world-axis bounds
  (`WorldColliderSet.ScreenBox`); it needs a rotation from its `Right` and
  `Up` frame.
- [low] The presentation query field excludes the solid placement
  `desk-chair`, whose evaluator refuses a `RepeatPolar` fold, so the chase
  camera and limb probes see no chair. Give the fixed-point query twin the
  fold, or bound the folded shape.
- [low] Carving blends collide as their composed field
  (`WorldColliderSet.CollidesAsField`). Check the places that relied on the
  old whole-box contact (the camera course says it does). A cheaper exact join
  for smooth unions waits until the field's cost is the limit.
- [low] A headless World grants one peer slot, so contact cost under many
  bodies cannot be measured through `puck_world_start`; give the headless
  host a way to admit a crowd.
- The bake-side causes are the [rendering plan](rendering.md)'s: a long thin
  member of a static union baking at the union's capped lattice, the
  sharp-edge rounding of about a tenth of a cell, and the Moth's
  interpenetrating meshes.

### Rigid bodies and physics

Owner: physics lane · ordinary · Next: per-surface contacts over a field
collider, then the lifecycle lows as one pass.

- [low · unconfirmed] A field lattice's travel resistance may stand stale
  when lattices reinstall without the population rebuilding, a lead from the
  lane that made installs follow product inputs. Reinstall a lattice under a
  walking body and read its path.
- [medium] A rigid body near a field collider generates its contacts by sweep:
  `FixedStaticContactSolver.CollectContacts` declines when a field collider
  lies within the step's reach, and `WorldBody.ProbeRigidSurface` sweeps the
  predicted motion. The game tables carry relief, so a knocked Go stone costs
  dozens of queries a tick. Answer per surface over a field collider; done
  when the Go knock scene counts about one exact query per candidate pair.
- [medium] The SDF field counters still count through the shared atomic
  `WorkCounterSet` on per-query paths: `SdfFieldEvaluator.PointWork`
  (`PointEvaluations` and `PointInstructions` per point walk,
  `SdfFieldEvaluator.PointWalk.cs`), `SdfQueryWork.ProcessWork`
  (`GradientTaps` per tap, `SdfFieldEvaluator.cs`) and
  `SdfBoundsCache.ProcessWork` (`PrepassBounds`,
  `SdfFieldEvaluator.Bounds.cs`). Each is two or three `AddShared` CAS
  updates per evaluation, which `ShardedWorkCounterSet` replaces with a
  plain store per thread. Move them onto it:
  `SdfFieldEvaluator.CountArrayPayload` and `CreateReachScratch` take a
  `WorkCounterSet` and need a counting parameter both types satisfy, and
  `puck bench world` (`WorldBenchmarks`) lists the sets as sources.
- [medium] The rigid solver has no joint constraint. A case-insensitive search
  of `src/Puck.Physics` for "joint" finds none, and vehicles and ragdolls need
  one ([the audit](state-of-the-art/audit.md#13-physics-is-exact-but-single-threaded-and-has-no-joints);
  its claim is unverified beyond that search). Build the joint as another
  constraint row in the same fixed-point soft-step solve (its softness
  coefficients are `FixedSoftConstraint`'s), so it joins the colouring of
  [the lessons plan's lesson 7](physics-and-kernels-lessons.md#7-graph-colouring-for-a-parallel-rigid-solve)
  and never becomes a second solver. Check: a two-body hinge and a chain of
  eight hold their anchor error under a bound across ticks, the replay hash
  holds across two runs, and a chain at rest parks as one island.
- [low] A stack's base under more than about two bodies' load can settle below
  the rest band. Build three-high and four-high stack scenes, read the base's
  penetration and fix the solver's load sharing.
- [low] A non-rigid sleeper still wakes on every `ContactFieldVersion` move
  (`WorldBody.TryDeferSleepingAdvance`); only parked rigid islands take the
  local wake. No live world enables non-rigid sleep yet.
- Lifecycle lows, read from source and not run: a rigid kit with a motion
  cadence is prepared twice (`WorldPopulation.Rigid.cs`, `WorldBody.Step.cs`);
  a stationary carried body's live pair contacts keep free rigid bodies in its
  non-parking island (`WorldPopulation.Sleep.cs`, `CollectRigidIsland` traverses
  carried rigid sides too), so those resting bodies cannot park;
  one refused probe drops a body's surface warm start
  (`ReleaseUntouchedRigidContacts`); a lattice spill into an
  empty slot under an envelope minimum accepts more than it was offered and
  faults the tick (`WorldTick.Fields.cs`, `FieldLattice`).

### The valley's terrain

Owner: geometry and bake lane (sdf-authoring, rendering, physics) · ordinary ·
Next: the engine gaps this packet holds, filled first
([rendering research](rendering-research.md#engine-gaps-filled-first)): a
sector's bound, the relief's caps and a mask for relief inside a basin (the
[terrain pass](terrain-pass.md#order-of-work)'s steps 4 and 3), then its
terrain programs and far shadows (steps 6 and 7). They start together with
step 1's checks; step 3's kernel edit lands in the bake fundamental's batch,
and step 6 waits on the colour conversion and the RTX 4070's shading columns,
not on the other devices'. Step 2 and the sets (step 8) follow. Relief
contact is [certified field contact](#certified-field-contact).

- [medium] Noise bake detail forces whole-surface refinement: `OwnFinal`
  clamps its factor to at least 2, so a small creation declaring a coarse
  spacing still subdivides its lattice (`SdfMeshPathBake`).
- A scoped static creation's instance bound is a sphere about the creation's
  origin (`WorldPlacementStamper`'s scoped branch), 770 m for a sector, so the
  bake's coarse-axis cap, not the relief's declared spacing, sets its cell. A
  bound about the shapes lets the declared detail through; measure the
  triangles it costs first.
- Creation limits sized for props bound terrain: noise amplitude at most 4 m
  (`CreationNoiseDocument.MaxAmplitude`) and smooth blends at most 0.5 m
  (`ShapeDocument.MaxSmooth`).
- At `valley-slope` on Vulkan, with bakes pending, the frame once blew out to
  white around the Moth; re-check the pose under the image meter.

### The visual bar

Owner: look lanes (sdf-authoring, rendering) with a separate critic, the lead
scheduling · high · Next: the engine gaps behind this packet's misses, filled
first and ahead of any look lane that would sculpt around them
([rendering research](rendering-research.md#engine-gaps-filled-first)): the
valley's walls wait on [the terrain pass](terrain-pass.md#order-of-work)'s
steps 4, 3, 6 and 7 (gaps 1 to 4), the caldera water on
[water](water.md#order)'s gaps 5, 6 and 9 and on
[moving blends](moving-blends.md#engine-gaps-first)' gap 8, and the Moth and
the swallow on [bake detail](#bake-detail)'s gap 7. Then
the caldera water's first proof, then the per-milestone review across every
place. The bar and its judging are in
[the art README](../game/art/README.md#the-visual-bar); each place's look
intent is in its guide.

- [high] Materials switch hard across a smooth blend: a baked mesh carries one material a triangle
  (`SdfMeshMaterialCut` places the boundary where the blend's winner, `SdfFieldFormulas.NearerWins` and its siblings,
  flips), so a fillet between two colours is two colours with a line between. The fix is a mix the author opts into
  per blend: the blend factor as a catalogue formula beside `Winner` (Quilez's `smin` weight, `h²/2` for the quadratic
  and `h³/2` for the cubic, nearer side first), a second material and a unorm16 weight per mesh vertex beside
  `SdfMesh.Influences` (kept through the store, restore, collapse levels, chunks and planar merge, which must keep
  blend-zone vertices), and the shading door reading both materials and lerping their appearance rows by the
  barycentric weight before any authored phase runs. Without the opt-in the weight is zero and nothing changes.

- [high] FreeCell on the game station grew without bound: freecell-tests' World on the RTX 2060 reached 6.1 GB
  private after 5.5 minutes, still climbing about 100 MB every 4 s, and the memory guard killed it; klondike-tests
  peaked at 4.4 GB. Those runs booted the whole debug world for each scenario. The tests now boot stations of their
  own (`gameStationRoom`, worlds/debug/game-stations.puck), and no cause was named by reading: the search is
  preallocated and bounded per step (`ArenaSearch.StepJob`), the response sweep's memo is keyed by placement, and the
  patience rules write only while `patienceSync.left` counts down. Measure the station worlds' `host.memory collect`
  over a few thousand ticks; if it still climbs, a heap snapshot names what holds it.
- [med] A station's console opened during a cold bake still shows bare glass for a while: the stand-in
  (`SdfMeshPathBake.StandIns`) holds the interface picture, then releases before the terminal's painted product
  draws. Once the bake settles, the terminal reads correctly (teal field, lettering). Find which product the
  release accepts that carries no paints.
- [high] The chess opponent never moved in chess-tests on the RTX 2060 partner's machine (verdict 0, turn White at
  tick 601) while the World grew to 10.4 GB private over 28 minutes. The search itself is bounded: its arrays are
  allocated once per job and every step spends at most its allowance (`ArenaSearch.StepJob`, `TryCheckWork`). What
  can starve it is a restart every tick: a job restarts whenever one of its input rows, the arena's key ledger or its
  byte charge moves (`ArenaSearch.InputStamp`, `LedgerFold`), so a row that grows or a key minted each tick keeps it
  from ever landing. Read `state.search` status (`Work`, `Faults`, restarts) and `world.counters state` beside
  `host.memory` on that run: a ledger or byte charge that moves each tick is the cause of both symptoms. The game
  station no longer joins the table's judge (its rules are live-only, `search(ply) == 0`).
- [med] The endless fall's opening in level 1's floor is tabled (the owner,
  live): `fallOpen` (layout.puck) closes the hole and its rails while the wing's
  fall paintings below stand. Revisit the fall as a whole before turning it on.
- [high] The caldera water fails its reference
  ([caldera pack](../game/art/caldera-water-pack/README.md), intent in
  `worlds/debug/debug.md#water`). The glacier (`glacierMass`) is rebuilt as
  one convex tongue of arc-bent slabs under snow lenses with layered slots, a
  lobed scalloped toe and a melt channel, and awaits its look critic; the falls are a flat translucent
  slab with visible tile seams and an opaque white impact disc; the pool is
  flat cyan with a hard rectangular edge; the river runs in a concrete trough.
  Rebuild each to its panel, building the rendering features the panels need
  where they are missing ([water](#water)).
- [high] Cel is the debug world's treatment
  ([the ruling](../decisions/rendering.md#a-light-is-shadowed-wherever-it-lights-and-cel-shading-is-a-style-per-material)):
  every place opts in through its materials (`celMaterial`) and is judged
  under it. The valley's rock, the glacier's ice, the gallery hall, the
  exhibits' plinths, labels and section signs, and the Moth's painted slots are
  in. Owed: the valley walls' shade reading as mass, which the domes'
  smooth macro form limits more than the shading does; each place's guide
  naming its outside references for the treatment; and dawn and night legs.
- [held, the owner's ruling] The Moth and the swallow wait for a pair session
  with the owner, and no lane models either until then. Agent modeling did not
  converge: builders passed views the critic failed with pixel evidence, and
  many critic items were engine limits, which proceed on their own
  ([bake detail](#bake-detail), [modeling authoring](modeling-authoring.md)).
  The work so far is on `lane/moth-suit`, `lane/moth-pilot` and
  `lane/swallow-7`. The session's agenda:
  - The Moth is rebuilt to [her concept pack](../game/art/moth-concept-pack/README.md):
    she "isn't sacred and would be vastly improved", so her current sculpt,
    palette, rig and bake cost carry no weight. The suit, the off-suit pilot
    and the shared head.
  - Fit the helmet and armor around the wearer, then shape the shoulder,
    greave, and jetpack silhouettes to the [owner's references and fit study](../game/art/moth-concept-pack/README.md).
  - Judge the boots and greaves together at the construction study's framing
    (`body.pose 48 0 -48 0 0 0`,
    `view.override camera orbit 48 0.95 -48 9 <yaw> 0 14`). Today the shell,
    sole, ankle hub and heel each bake alone, so every junction is a hard
    overlap or gap; the flared lilac shin, cuff, hinged knee guard and
    recessed cyan heel light are missing; the heel needs a housing around the
    downward nozzle.
  - The swallow (`worlds/debug/birds.puck`, not imported by `debug.puck`): a
    first draft whose rig tore the throat and faceted the eyes. Its recipe:
    references named first, one shaped body (`flare`, `shear`), inset eyes,
    painted markings, detail two bake cells wide; the bar met static from
    every side; then the idle rig with each moving part in its own group.
    Iterate live with `world.row.set creations swallow document <json>`.
- [high] The valley's rim and walls (`valley-north-west` and its siblings) are
  one olive colour with low-frequency blotches and lumpy surfaces: none of the
  direction's warm layered strata, ledges or vegetation, and a flat
  blue-purple region with a hard edge at the north-west rim.
- [high] The owner's walkthrough, which stopped after two places. At the
  stage the ground is "very flat and bland": the meadow wants the terrain
  program's breakup (hue and value variation, worn patches, path edges),
  micro relief and denser cover placed by rules, and its dark green dapples
  read as low-resolution smears; the rocks read as soft blobs where the
  direction wants planes. At the glacier the ice reads as a striped road on a
  ridge crest: domes where the direction wants cliffs, snow lenses in
  patches, moraine boulders like dice and no framing peaks; and the overlook's
  chase camera starts inside a wall. The Moth's cel treatment read well. The
  ground and the walls wait on
  [the terrain pass](terrain-pass.md#order-of-work)'s relief and materials,
  not on more sculpting.
- [high] Night is a void: a flat black sky with a few uniform dots, no moons
  and no horizon gradient. Its exposure and relight are
  [lighting](#lighting-and-gi)'s night item.
- [high] The debug world's whites take a yellow-green cast at noon from what
  it authors: the caldera's sunlit walls and the lawn (`lawnTurf`, about twice
  a real lawn's reflectance) outshine the clear-day sky (`dayCycle`) many
  times over on a shaded wall, and the devices room's teal walls
  (`wonderWall`) bounce green. A look call for the lead: darker, less
  saturated turf, a brighter day sky, or both.
- [medium] Daylight at spawn washes every colour out at `day` 0.6. Re-check
  it under the image meter; the calibration is the owner's sitting.
- [medium] Beside the Moth: her boot jets are blown-out white discs with
  oversized bloom; under night lighting her purple and cream read as pink and
  mustard; nothing separates her from the background, and a hovering Moth
  casts no readable shadow; a small floating yellow sprite beside her has no
  context.
- [medium] The binding-bar overlay sits over the Moth's legs in third person.
- [medium] The Humble Gaming Brick's atomic-orange glass shell
  (`device-humble-gaming-brick`) reads deep red: the shell is a solid prism,
  so a ray crosses 13 mm of tint where a real hollow shell's walls are about
  4 mm. A `depth` sized to the real walls is the likely fix.
- [medium] Sunlight leaks along the top of Wonderland's west wall under its
  roof (`wonderland-room`), a stepped sunlit band seen from
  `view.override camera look 8.8 1.6 33.5 1.4 0.9 28`. It goes with
  `world.shadows off`, so it is the cascades' test at the junction.
- [high] The lawn's trees read as inflatable toys: a few smooth drooping
  lobes with no branch structure or silhouette breakup, clean tube trunks, one
  flat green and one species. The meadow is the foliage forcing ground: a
  research round on tree structure through the SDF bake, then the trees
  authored in `worlds/standard/foliage.puck`.

### Water

Owner: the water feature lane (rendering, puck-world, sdf-authoring) ·
ordinary · Next: the engine gaps this packet holds, filled first
([rendering research](rendering-research.md#engine-gaps-filled-first)): depth
over the bed driving colour, a flow following the river’s course, and a moving cutter that re-carves. Then [the plan](water.md#the-lanes)'s lanes A3 to A5 (A2 is built, awaiting its look critic), then R3 and
P1 last. The plan owns the feature end to end; these are the defects it does not.

- [high] Add caustics on the submerged stones and read them through the glass pass.
- [high] The bake of the north-west wall's relief shows as hard facets on the trough's floor and the moraine ridges
  from the valley floor (`worlds/debug/glacier-site.puck`): the sector's cell at that distance is coarser than the
  trough's grooves. A near cell for the trough, or a creation of its own for the cradle, would carry the detail
  without baking the whole wall finely.

- [high] A swimmer cannot leave a walled channel: the swim hold (`swimHold`,
  `worlds/standard/kits.puck`) floats the body 1.25 m under the surface and
  the walk steps up only 0.3 m, so only a shelving bank lets her out, and jump
  does nothing in water. Give the hold a way out (a ledge climb or a jump from
  the surface) with its values in the standard package. Seen at
  (-65.6, -0.8, 27.8).
- [medium] Swimming switched the Moth into flight mode with `flightFuel` at
  1000, though `fly` needs rise without jump; suspected, jump reads zero for
  a tick across the hold change. `body.hold` also kept answering `hold=swim`
  on the grass afterwards.
- [medium] The carved channel's acceptance gaps: at stage 1 the river is so
  shallow that contact foam covers it white; the river settles well before
  stage 4, so stages 4 and 5 look alike and the stage ticks need revisiting;
  the river groups' vertex count is unshown; a dark strip at the river-pool
  junction is unconfirmed.
- [high] Let the river’s flow follow bends and piers. The outlet region handles localized acceleration. For a whole course, use the [flow field](water.md#w2s-field-source).
- [medium] The debug-world arc scenario (`worlds/debug/water-arc-tests.puck`)
  ran for hours without a verdict; the chain-only twin passes in minutes. Run
  the arc at `water.speed` if the chain's numbers are speed-invariant, or
  profile what the full world ticks that the chain does not.
- [medium] The pool and the falls hitch where the lake does not, with the
  glass passes a small share of the frame. Attribute them per pass.
- [medium] Cold water meshes still miss the one-minute target, and the
  prototype audits flag normal and topology defects in the glacier, lake and
  falls; inspect those witnesses through the audit's image output.
- [high] The glacier wastes back only by scaling about its head (`sizeBy` in
  the standard's `glacierMass`), which the look critic rejected. A cutter that
  moves against the ice keeps the cut it makes at rest, and a creation with such
  a cutter refuses its relief. Both are
  [moving blends' gap 8](moving-blends.md#gap-8-a-cutter-that-moves-against-the-surface-it-cuts),
  whose step G4 rebuilds the glacier's retreat as a cut.
- [high] Small stones in a wall sector bake at the sector's coarse cell, so the
  trough's moraine and grooves read as flat-shaded polygons; the lake's
  stones are creations of their own for that reason, at a preview cost of
  about 650 000 triangles for the cobbles and boulders.
- [medium] The falls ribbon beside the trough (`fallsRibbon`, lane A3) is a flat
  rectangle with a segment seam that rises into the sky at its top and tilts
  clear of the ground when the falls ebb. It needs to be a channel cut into the
  ground with conforming water.
- [low] `world.reload` of the debug world refuses once a lane's edit passes 16 MiB
  as a whole rebuild ("Rebuild payload is 19239407 bytes; cap is 16777216");
  the delta path reloads an edit of a few rows but a wall-sector edit that
  moves many prototypes falls back to the rebuild.
- [low] `water.speed 60` also runs the day clock, so stage captures come out
  at night; the tour's rows must pin the day.
- [low] A stage checkpoint: a verb that saves and restores a live arena with
  its lattices and bodies (what `replay.record` snapshots at its arm,
  `WorldPersistence`), so a stage of a long simulated arc is a file a windowed
  World loads. Build it when a second long-arc feature wants it.
- [medium] The glass layer list's length (`SdfWorldPackage.GlassLayers`) is one
  number for every device, and a pixel pays a full interface (surface resolve,
  probe gather, light walk, program) for each layer it shows. Read
  `sdf.world$glass-shade`'s registers and time on the RTX 2060 and the RTX 4070
  through the gallery's barrier (four layers at its middle) in the lead's quiet
  window; if the 2060 misses its bar there, give the device quality table a
  glass-layers lever the shading loop stops at, with the storage left at the
  list's length.
- [low] Edge shimmer: `sdfGlassLitAt` takes one bilinear refracted sample and
  marks refraction displacement as reactive in a stationary scene, so the
  resolve suppresses history at the silhouette. Give refraction motion,
  validity and footprint filtering that keep history when valid.
- [low] Mixed-density faces do not define a thickness integral
  (`sdf-optical-depth.hlsli` accumulates each face's own density): a water
  surface touching the `reservoirPavilion` pane is the failing case. Open or
  portal-clipped glass loses its paired face (`sdf-mesh-occlusion.comp.hlsl`
  routes glass without the enclosing bit), so its shadow darkens as the floor
  moves away. Define the optical boundary for both.
- [low · unchecked] Whether a state-bound water colour rebuilds the field
  program every frame while it moves (`WorldFieldEmitter.Emit`).

### Stars

Owner: a specialist a step · ordinary · Next: [the plan](stars.md#what-is-left)'s
step 1, the seam that carries a ship from the moon's space to the sun. The
star, its light at every distance, its outpost and its dangers are built
([sun.md](../../worlds/debug/sun.md)).

- [medium] A gravity orbit's `phaseBy` reads its clock row's sixteen
  fractional bits, so the debug sun moves in steps of about 1.4 m
  (`FixedWorldGravityOrbit.TurnOf`). The plan's step 3 reads the row's exact
  phase.
- [high] A star's ball shadows everything its light should reach, at any
  distance, and no draw opts out of casting, so the debug sun's light casts
  no shadows in its own world (the plan's step 4).
- [high] Within about 3 km of the star, lit surfaces and the star itself pass
  the range the frame's scene light holds and read as one grey (the plan's
  step 5).

### Portals in play

Owner: a specialist a step, the design reviewed · ordinary, and ahead of
[a multi-seat client](#a-multi-seat-client)'s seat in another world and
[the moon on another authority](#the-debug-world-at-mmo-scale), which both
cross doors · Next: [the plan](portals-in-play.md#build-order)'s step 1, live
door frames. Nothing of the plan is built.

- [medium] A door on a row whose position reads a state cell fires where the
  row first stood: the face catalog caches its frame (`WorldFaceCatalog`).
  Step 1 fixes it, and its lane first writes the scenario that fails today.
- [high] The way home travels with the traveller (the owner's rulings,
  [decision](../decisions/play.md#portals-and-their-panels), "Designed, not
  built"). Today a destination's `arrival` frame names one counterpart in one
  document (the garden's leads to `painting-garden` in `debug`), so a traveller
  who reached the garden through the portal lab comes home to the debug world's
  painting wing. Build the carried origin record (a bounded stack on the
  mobility identity, in custody and checkpoints), a `$origin` route and a
  `portal.return [all]` verb beside `$self`, a transfer to an existing named
  instance with no destinations row, and a fallback to the home world's arrival
  when the origin is gone; then make the destination worlds' and labs' way-back
  frames origin routes, so no destination names its caller. Check: a crossing
  from the portal lab into the garden and back lands before the lab's portal, in
  the lab's instance; with the lab stopped, it lands at the traveller's home
  arrival.
- [medium] A federated portal group as a library entry (the owner's rulings,
  [decision](../decisions/play.md#portals-and-their-panels)): a hub's membership
  row that members join by agreement and follow, expanding in place in a
  library's one list. Missing: routes whose entries come from a row rather than
  the document (`WorldFaceRoutes.Entries`), and destinations minted at runtime
  for a member's remote world. Check: a world that joins appears in every
  member portal's panel at the tick its follow adopts the row, and a portal
  pointed at a member that leaves shows the mirror.
- [medium] A mirror's crossing turns the traveller about through the face's
  centre line (the self pair's half turn, `WorldFrameIsometry.MapVector`), so a
  body that enters left of centre steps out right of it, while the glass shows
  a true reflection. A reflected crossing (position and heading mirrored across
  the glass, the seat's camera mirrored with it) would match the picture; it
  needs a mirrored arrival in `WorldBody.CrossInPlace` and its replay tap.
- [medium] A routed door draws no straddle clip (`WorldPortalStraddle` skips a
  face with routes, whose destination is state its per-document derivation
  cannot read). Same-world routes are rare; derive the clip per recorded route
  when one is authored.
- [low] A per-viewer route: a player's worn screen pointing a portal for that
  player alone while everyone else sees the world's route (the owner's ruling,
  [decision](../decisions/play.md#portals-and-their-panels)). A viewer-keyed
  cell beside the world's, read by the presentation for its own viewer's
  session; the window binds one session per screen index today, so this needs
  a per-viewport session.

### Transfers, federation and server

Owner: specialist, transfers and server · high · Next: the
[custody protocol](companion-redesign.md#9-build-plan)'s build plan from step
6 (the separation sweep, stranding, shed and retire), step 7 with the
lease-missed recall; then the uncertain crossing, opened by a two-silo
failover witness. [The register](../decisions/worlds-and-federation.md#building-it)
routes the federation work here and names where each check lives. The scale
limits below depend on none of the protocol's steps and run beside them. The [recipient view](../decisions/worlds-and-federation.md#body-interest-and-acknowledgements) owns body interest for every transport.
The wire itself is [replication](replication.md)'s to replace: generated
records, exact deltas against what each recipient holds and interest under a
byte budget, where today a moving body is rewritten whole to every recipient.
An item below that tunes today's codec waits behind that plan's steps.

Federation and transfers:

- [medium] A body that crosses a seam waits on the source's clock. An adjacency arrival fences the
  body's next ordinary step behind the source's consumed engine tick (`WorldBody.ApplyContinuumTrajectory`,
  checked in `WorldBody.TryBeginOrdinaryAdvance`), which assumes both instances' engine clocks agree. In a
  paced headless debug World that sheds steps (`world.rate` read `shed 144`), the boot world's clock lagged
  the moon's: the ship coming home from the moon (`moon-seam-tests.puck`'s round trip, played by
  `world.at`) arrived with a fence 60,480 engine ticks (36 ticks) ahead of the boot world's step and hung
  in the air, pilot aboard, until the boot world caught up; on one run it was still hung 128 ticks after
  arriving. Unpaced (`puck test`) the clocks agree and the trip passes. Decide which clock a crossing
  hands over (one shared timeline whose shedding every instance follows, or a fence mapped into the
  destination's clock). Check: the round trip played paced on a loaded World resumes the ship's descent on
  the tick after it lands.
- [medium] What the durable crossing left: the source learns a commit's
  answer one pool hop late, where it could map it synchronously; an arrival
  that completes asynchronously can land twice; and a row retiring with an
  arrival in flight can latch and fail its deactivation. The silo has not
  been run against a slow store. Each needs its failing schedule written
  first (`WorldSiloHost`'s crossings).
- [medium] Nothing counts what one observer is sent: add an entity count and
  bytes per observer where the interest frame is encoded
  (`WorldInterestFrame`), which the crowd of bot peers reads
  ([MMO scale](#the-debug-world-at-mmo-scale)). The snapshot cap is the frame
  budget, so a validator should refuse at author time a population whose
  bodies times register slots cannot fit one frame.
- [low] A peer's mirror is never checked equal to the authority's after a
  frame move completes it from headers alone; add that check through
  `WorldRemoteAuthority`, beside the session's.

- [high, before any remote table check] A network peer cannot enter a spawned
  place. A live socket connection addresses only the boot instance
  (`WorldInstanceCommandModule`'s routing comment says composing the
  peer-admission door with `WorldServer.ApplySession` "is not built"), the
  debug world's admission rows are `mode: FederatedAuthority` only, which the
  door refuses for a direct peer join, and `WorldPeerHost`'s convenience
  constructor builds a `WorldAttestedAuthenticator` with no trusted issuers.
  Route a remote peer's session into a spawned instance through
  `WorldPeerHost` and give the debug world an attested-identity admission
  row. It unblocks every check that seats a remote player in the garden or a
  table room.
- [high] Tape fixed neighbour inputs at their local admission tick.
  `WorldPopulation.AdmitAdjacencyResponse` bounds what a neighbour's bodies do
  to a local body, but `WorldAdjacencyFields.Handle.Pin` copies the latest
  presentation snapshot and discards `sourceTick`,
  `WorldAdjacencyContactField.ResolveCore` quantizes floats after delivery,
  and `WorldReplayTickInput` carries no neighbour image. Build a fixed-point
  neighbour record (authority and generation, source tick, document and
  geometry revision, entity addresses, poses, colliders, contact modes) that
  the local tick owner admits once before simulation and tapes at its local
  admission tick, with the stale, missing and late cases chosen and recorded;
  shadow and live replay install it through one simulation-facing source.
  Check reordered, delayed and missing deliveries, mixed rates, a mid-session
  recording and a document change: replaying the admitted records gives
  identical local state and clamp counts.
- [medium] The layer mechanism and its gate. The resolver keys every global
  resolution to one scope key (`WorldSessionResolver.GlobalScopeKey`), a
  persisted destination refuses two running instances of one origin, and the
  transfer door aborts a transfer the leave rule refuses instead of deferring
  it. Build layer ordinals under one destination, a deferral queue in the
  transfer door, the authored unobservability predicate, and the hop cooldown
  kept by the layer set's authority per identity. Both answers to the owner's
  deferred layer-feel call are authored data on it.
- [medium] What a world nobody sees still costs its authority. Every
  instance steps on the frame thread whether or not anything shows it
  (`WorldInstanceHost.StepInstances`), and each session is still delivered
  to. The rendering research measures both
  ([its decision 1](rendering-research.md#1-measure-beside-the-work)) and
  reduces only presentation work. How often an unobserved world delivers is
  this area's question, asked through the observation door's projection
  request and not by the renderer.
- [medium] A contested seam's residual rule: a neighbour correction a body's
  own motion does not ask for still carries a still body toward the plane up
  to its ownership threshold, with no decay rule
  ([decision](../decisions/worlds-and-federation.md#contested-places-and-fights-between-player-hosts)).
- [medium] The settlement's remote identity is the link's first claimed
  `Authority`, so a neighbour that picks its identity before linking picks
  which side of a pair yields. Attested authority identities close it.
- Resolve an uncertain crossing through the authority directory, not a
  colocated row. A silo row whose crossing log answers `Uncertain` cannot
  write the final checkpoint a deactivation needs, and after a failover the
  source's in-doubt transfer stays bound to the stale local row. Route the
  doubt to whichever activation holds the destination's fence, and let a
  blocked row retire without a final checkpoint. Done when a law fails the
  destination over to a second silo while the source lives on, and the source
  settles from the new activation's journal with exactly one traveller.
- [medium] `body.pose spawn:<id>` naming a point only the home world declares
  refuses a seat whose body a federated authority holds. Carry it home through
  its committed route (`WorldInstanceHost.TryEnqueuePoseHome`).
- Re-evaluate federation disclosure tier and counterpart trust on live policy
  edits and active `Observe`, `Reserve` and `Route` sessions in
  `WorldPeerHost`, and handle `WorldDisclosureTier.Frames` in
  `WorldFederationCodec.EncodeDocument` without throwing.
- [medium] Held input does not carry across an authority crossing:
  `WorldTransferActionContinuity` resets holds, edges and partial patterns,
  where the seam ruling names dropped input as a seam and
  [valley and moons](valley-and-moons.md#phases)' phase 6 says held input
  carries exactly once. Carry it through the seat's existing command path,
  never a second input route.
  The seam walk's routes (`worlds/debug/walkthrough-tests.puck`) press the
  stick again every 15 ticks to get across, so the instrument cannot show
  this defect or a regression after it is fixed: when it lands, a hold-once
  leg per crossing replaces the re-press.
- [medium] Sound does not carry across a crossing: `WorldAudioDirector`
  re-enters an emitter from silence when its identity changes, and no plan
  owns continuity; the [audio reference](../reference/audio.md) is the
  mixer's contract.
- [medium] A remote seat's own-body prediction steers its route driver only.
  [The multi-seat memo's decision 9](multi-seat-client.md#decision-9-a-remote-seat-predicts-its-own-body)
  built the exact continuation (`WorldOwnBody`) and the predictor
  (`WorldSeatPrediction`). Open: the predictor builds from the client's own
  copy of a document (`WorldPackageDocuments`: the boot document and those its
  references rows name, by document id), since a presentation-tier document
  withholds the step's code; a world the boot document does not reference, or
  a copy that differs from what the authority runs, needs the document resolved
  from the client's package by pin, as creations are (`WorldProjectionContent`). The
  presented body and the seat camera still
  draw the delivered pose, so a player's own body does not yet move at once;
  presenting the prediction, with a correction eased by the client's existing
  render-error easer, is the next step. The continuation is sent whole every
  delivery; the digest-first form of
  [replication's decision 7](replication.md#decision-7-the-seats-own-body)
  cuts it to eight bytes while the client's digest matches. Other bodies and a
  moving solid's motion after the continuation's tick are not predicted.
  [Readable interaction](readable-interaction.md)'s step 5 builds on it.
- [medium] A route's party is decided and not built
  ([decision 10](multi-seat-client.md#decision-10-a-route-authors-its-party)):
  the route authors a spacing and each seat's goals follow the leader in file.
  Building it deletes `WorldSeatDriver`'s party heuristics (`ResolvePartyHoldSpot`,
  `SpotClaimed`, `TryYieldAtPoint`) and the benchmark's staggered lead-in. Check:
  `puck benchmark --route debug --remote local --seats 4 --headless` arrives on
  every chapter.
- Signed remote write-back is
  [remote home adoption](records-and-pools.md#remote-home-adoption); it needs
  the hub plan's write door and award commit and
  [settlement](#settlement-trust-roles-and-revocation)'s identity abstraction.
- [medium · research input] Flecs adds two ideas to weigh when a round next
  touches state or federation: relationships as first-class data, with
  transitive queries, and runtime inheritance with override
  ([Flecs relationships](https://www.flecs.dev/flecs/Relationships.html)).
  Puck models containment, custody and membership as keyed rows and resolves
  overrides at compile time; the question is whether a relationship primitive
  and runtime prototype sharing pay for an MMO's inventories, guilds and
  millions of near-identical instances. Flecs warns that heavy relationship
  use fragments its tables.

Scale at MMO size, what limits one remote authority as sessions and worlds
grow:

- [high] A shape change sends the whole document to every sink.
  `WorldDocument.DeliverPending` broadcasts the full definition
  (`WorldOutputHub.DeliverDefinition`); each `WorldDeliveryCursor` walks every
  row and, below the
  replica tier, serializes and hashes the presented document per sink, and the
  federation sink serializes the disclosed document per sink. Cost: sessions
  times document size, per shape change. Send row-level deltas through the
  image machinery, serialize once per audience, and send audio as content pins
  the client fetches. The replica's single-message transport
  ([the benchmark](#the-benchmark)'s `WireLimits.MaxDocumentBytes` item) is the
  same cause. [Replication's step 4](replication.md#the-build-order) sends
  the rows as generated records.
- [medium] Interest has no priority under a byte budget.
  `WorldInterestFrame.Project` is a grid query and a plain distance test, and
  [disclosure's I1](disclosure.md#open-items) still owes hysteresis and
  distance-tiered cadence. The shipped answer is a starvation-weighted priority
  accumulator under a per-packet byte budget (Tribes, Halo Reach, Unity
  Netcode's relevancy; [the audit](state-of-the-art/audit.md#6-interest-has-no-priority)).
  Make the priority an authored `.puck` program, and keep in the engine only
  the accumulation, the sort and the spend of the budget, which is one more
  piece of the recipient view that every transport shares. Check: at a fixed
  byte budget a body oscillating at the radius does not flap in and out, and a
  far body's update age is bounded.
  [Replication's decision 6](replication.md#decision-6-interest-and-priority-under-a-byte-budget)
  and its step 5 hold the design.
- [medium] Entities are written whole and uncompressed. The federation codec
  skips an entity only when it is wholly equal and otherwise rewrites it, with
  raw floats and strings (`WorldFederationCodec.WriteEntity`). The shipped
  answers are per-field changed masks (Quake 3), bounded quantisation,
  smallest-three quaternions and quantised deltas against the acknowledged
  baseline ([the audit](state-of-the-art/audit.md#7-the-wire-is-wasteful); its
  estimate of 5 to 10 times too large is unverified). Quantise Q48.16 exactly
  so a delta hashes and verifies against the baseline `WorldBodyHistory`
  holds. Check: bytes per entity per tick before and after on a crowd scene,
  and the reconstructed state hashes equal.
  [Replication](replication.md#the-build-order) holds the design and the build
  order (its steps 1 and 3). It also argues from `WorldBodyHistory` that a
  recipient whose acknowledgements lag more than eight samples is sent a full
  table on every send; its step 3 measures that before removing the ring.
- [medium] A world's tick rate could follow its load. One deterministic world
  per authority makes EVE-style tick dilation per world possible: a world over
  its rule budget (`WorldRuleTimePricing`) steps slower in wall
  time, not skipping ticks, so its state stays one fixed history and its
  neighbours are unaffected. Weigh it in [the MMO foundations register](mmo-foundations/synthesis.md#4-puck-native-combinations)
  against shedding load by splitting the place at runtime, for which the
  register's seams decision (option S3) found no supporting evidence. Check: an overloaded world's replay hash equals its
  unloaded run's, and a second world in the same silo keeps its own cadence.
- [medium] One thread steps a whole silo. `WorldSiloSimulation.Step` runs
  `WorldInstanceHost.StepInstances`, which steps every row in turn, each under
  its authority gate (`WorldServerStepShell.Step`), though rows never observe
  one another (the remark in `StepInstances` says so). Socket handlers now
  await the row's mailbox (`WorldServer.RunOnTickThreadAsync`) instead of
  blocking a pool thread on the gate; operator and grant paths
  (`WorldOperatorAuthority`, `WorldServer.Grants`) still take it
  synchronously. Step each row as its own job on the
  [engine job system](#engine-job-system), with every authority operation
  marshalled into the row's mailbox.
- [medium] A checkpoint stalls every row in the silo at once. The master
  cadence arms every row on one step (`WorldSiloHost.CaptureRowsArmedByCadence`),
  and each row captures and encodes its whole image under its gate on the step
  thread (`TryQueueCheckpoint`, `TryCaptureRow`,
  `WorldAuthorityCheckpointCodec.Encode`); only the upload is asynchronous. The
  stall grows with the silo's total state. Stagger the rows, encode off the
  step thread from a copy-on-write image, and make checkpoints incremental.
  The [state-of-the-art audit](state-of-the-art/audit.md#12-checkpoints-are-full-and-uncompressed)
  gives the incremental form: the population section already folds per-slot
  digests into segment digests, so store each segment as a content-addressed
  blob and a checkpoint becomes the list of its segments' hashes, with zstd on
  the blobs (inbox in .NET 11, so no vendor binary).
  [Replication's decision 9](replication.md#decision-9-documents-and-checkpoints-as-records)
  and its step 9 hold the design. Check: a cadence checkpoint of a mostly unchanged silo writes a
  small fraction of the full image and restores to the same state hash. The
  document a checkpoint carries twice is
  [delivery's item](#delivery-launcher-and-ci).
- [medium] A colocated source learns its commit's answer a pool hop late when
  the destination's log answers asynchronously: `WorldPeerCall.CommitAsync`
  awaits the destination's task, so its completion runs on the thread pool and
  the source's in-doubt drain sees it at whichever drain follows. The
  destination itself settles at a fixed tick boundary
  (`WorldServer.SettleCrossingIfAnswered`); return the destination's task
  mapped synchronously so the source's view is fixed too. Check:
  `CrossingInFlightLawTests` drives without its per-step pool yield.
- [low] A destination whose arrival record goes out asynchronously lands the
  cohort twice: once to build the record, undone at once, and again once it is
  durable (`WorldTransferEscrow.UndoSpeculativeLanding`), so every admission
  and grant a landing makes runs and rolls back once more than it stands.
  Derive the record's landed members and generations without landing, or keep
  the first landing out of the simulation until the record settles. Check: an
  asynchronous crossing in `CrossingInFlightLawTests` admits each traveler once.
- [medium] Hard caps with no admission story: 256 authenticated federation
  connections a host (`WorldPeerHost.MaximumFederationConnections`), and one
  unbounded mailbox per server (`WorldServer.RunOnTickThreadAsync`'s channel)
  with no quota per connection, so one peer can queue work without limit.
  Decide each cap from the shard and interest design above, and give ingress
  a per-connection bound that refuses by name.
- [high] Two tick passes follow the awake population, not the bodies that
  moved. On `worlds/debug/garden-throng.puck` (10,008 bodies, every one
  awake, about 2,500 advancing a tick under its kits' autonomy cadence)
  `world.tick.fact-slots` reads about 10,100 a tick and
  `world.tick.perception-points` about 20,100.
  - Fact derivation already visits only candidates
    (`WorldPopulation.CollectFactCandidateSlots`: the awake bodies and the
    disturbed slots), so a cadence-deferred body that did not move is still
    compared. Narrowing it to the bodies that moved needs one door for a
    body's pose and facts: every write of `WorldBody`'s position,
    orientation and previous position (about twenty sites across its
    partial files) goes through a setter that adds the slot to a
    population-owned moved set. `puck test --reproduce` checks the narrowing:
    its replay judges every rule's every binding in place
    (`RuleEvaluator.SchedulingEnabled` off), so a move the derivation missed
    shows as a differing hash.
  - `WorldPerceptionImage.Freeze` copies every active body twice a tick (the
    flock's image and the decision image), and each query width rebuilds its
    `FixedSpatialNeighborhood` over every point. The copy can follow the same
    moved set; the larger cost is the rebuild, which wants an incremental
    neighbourhood that keeps each cell's occupants in slot order, so a
    budget-limited query samples the same occupants a rebuild would.
- [medium] The adjacency emitter keeps neighbour-body presentation state at a
  fixed stride (`WorldAdjacencySceneEmitter.BodyStride`): a neighbour body at
  or past it does not draw across the seam and narrates as truncated. Key the
  band's gait, owner and latch state by rank in the band's emitted list (at
  most `MaxEntitiesPerBand`), with the entity address guarding reuse.
- [medium] `WorldSessionMirror.FillImage` copies every slot below the
  mirror's extent into each published image, once a delivery; copy only the
  slots changed since the image it replaces was filled. The mirror's body
  journal cannot drive that yet: a delivery notes a slot changed for its
  activity, facts, generation and endpoints, but not for its colour, kit,
  look, rig, heading or placement, which the image also copies.

Companions, beside the protocol's steps:

- [medium] The silo's deactivation (`WorldSiloHost.DeactivateCoreAsync`)
  writes its final checkpoint and retires without first sending visiting
  companions home, and freezes without the final custody check under the
  authority gate (`WorldServer.TryFreezeForRetirement`). Route it through
  `WorldInstanceHost.Stop` with the silo store as `DurableImages`; the store's
  upload is asynchronous, so the stop needs a completion that waits for a
  durable image across drains.
- [medium] Build the rest of the [companion decision](../decisions/companions.md):
  the destination honouring its role declaration (running the visitor's pinned
  driver under `accept`, the same pin, a substituted driver, or refusing), so
  the standard companion, whose body now holds the role and follows its owner's
  seat, is driven where it arrives instead of standing inert; the player's HUD
  notice on a refusal; driver grants keyed by placement or role group (the
  standard `companion` template's grants still name the population slot a
  world hands it); the companion's lasting state in registers. `lane/companion-v1`
  holds the prior art step 9 ports onto `WorldCompanionCustody.TryBinding`
  (`TryRoleVerdict`, the `WorldRole` fields, the faerie split); keep the
  branch until then.
- [medium] No law shows the federation correlation of custody steps
  (`WorldRemoteAuthority`'s `HopQuery`, `HopRequest`, `CustodyQuery` and
  `HopSettled`): two concurrent questions about different keys must not share
  an answer. A witness needs two requests in flight on one lane while the peer
  holds its gate.
- [medium] A source gives a reservation up after `TransferRetryCeiling`
  transient refusals, where the model's source only re-sends. Step 8 bounds
  the retries by the lease deadline; the model then needs the give-up move.
- [low] An explicit stop of a World-process row disposes ordinary travellers
  it embodies with the row; only companions are swept home.
- [low] A frozen row answers a remote reservation or commit by throwing inside
  the federation handler, so the source keeps the crossing in doubt. Answer
  with a typed refusal.

Player state, beside [the hub plan](hub-and-saves.md#build-order)'s durable
images (H7), battery saves (H8) and minimal identities:

- [medium] `world.save` refuses on the debug world: it names the
  loop-generated `sheddingRack1` as a parent, which `shedding.puck` does not
  export. It writes the world's source when it succeeds, so it is never run as
  a read against a working tree.

State and server:

- [medium · unchecked] `world.decisions` reports 0 policies in the debug
  world's boot instance, so the pond's decisions may not run there.
- [low] A census body an install's re-clamp moves into a new slot gets no
  `PeerAdmitted` and so no default peer control grant (`SelectCensus`'s
  `reports` flag in `WorldPopulation.Reconcile.cs`). Decide whether a moved
  census body keeps its grant.
- Findings read from the code and not reproduced; confirm each with a failing
  case before fixing: `WorldServer.WriteStateCell` throws on a stale `CellKey`
  instead of returning `StaleAddress`; the addon runtime's query handlers
  (`WorldAddonRuntime.ResolveBodyPoses` and the development queries that
  charge `ChargeHostFuel`) return without a reply when host fuel is exhausted;
  `ValidateStateTransaction` validates the unmaterialized definition for the
  authority; the evaluator (`ProgramClosures`' `BodyTruthNode`, `ShortCircuitNode`) swallows an absent value
  inside `not`, `and` and `or`; `StateSeedReader` builds a state section
  without lattices, spaces, enums or pools; `ArenaSnapshot` and `ArenaUndo`
  index rows by non-document lane ordinals and keep change-window state across
  `TryRelayout`; `RuleCompiler` checks control audience twice and validates a
  transaction's failure branch before its primary branch's reads;
  `ValidateBodyScale` and `ValidateRowSelector` throw on a null `bodyState`
  entry.

### Settlement, trust roles and revocation

Owner: specialist, transfers and server, with a reviewer from another family
on the door's invariant · high, before any federation beyond loopback and any
table with stakes · Next: a specification of the settlement door in the
custody protocol's form (records, messages, transitions and a model they are
checked against), reviewed, then the build. The
[register](../decisions/worlds-and-federation.md#scarce-value-settles-at-one-door-per-domain)
states the invariant and its one enforcement point, the door's commit; nothing
enforces it today.

- [high] The settlement door: one transactional door per domain at an
  authority the player does not host, holding issuer-kept records; unit
  creation at the door alone and delegated budgets for every other award; the
  active seat as a domain right, consumed at landing and released at
  departure; signed receipts to every counterparty; the one-domain-per-operation
  refusal; the restore contract; the review of frozen value doors after an
  inexact image; the outbox; and the Deadlines abstraction's first user.
  Receipts cannot reuse the identity's delivery rows, which land only on a
  slot or a bounded, evicting row (`WorldOwnedWorlds`), and the silo hosts no
  account catalog, so an offline holder pulls its receipts from the door. It
  unblocks currency, items, stakes, the refund half of the hub plan's H17 and
  the tables.
- [high] Revocation and roles as abstractions. Identity and issuance stand
  ([players are admitted through their host's issuer](../decisions/worlds-and-federation.md#players-are-admitted-through-their-hosts-issuer)):
  a signed-in player's own key, vouched for by the host's issuer and bound to
  the connection by its signature, with binding ceilings at the federation door.
  Still open: binding ceilings and a replay horizon at the peer admission door,
  where `WorldAdmissionDoor.TryAdmit` builds its `TrustList` with all three
  unset; the refusal snapshot with a not-after instant per entry
  (`Puck.Attestation` has no revocation); the role list a domain vouches
  (issuer, dealer, referee, witness, budget holder); and the provider behind
  each. It unblocks any vouched role and any table with stakes.
- [medium] The duel witness and prototype: a relay vouched as a witness role
  that signs receipt times and silence; lockstep commitments or
  witness-ordered inputs with a held-input horizon; a match-entry reservation
  that forfeits on an attested stall; and the loopback duel in an authored
  arena under the five fault legs. Needs the two items above.

### Security review

Owner: disclosure build lanes · high · Next: D0b1's acquisition wall, then
the single disclosure build table; the rd2-review
findings are answered in decision 3a. Then the researcher brief's priorities
([security review](../development/security-review.md)).

- [high] A viewer can still be shown what it may no longer see. A session's
  access is settled on the viewer's side from its observation
  (`WorldViewerAccess`, `WorldScreenBinder.AccessOf`), and three separate
  guards act on it (`IRenderGraphInstances.Withdraw`,
  `WorldScreenBinder.ContentAccess`, and the window sharing test, now `WorldSceneProof`).
  An adversarial review found a way around each, and
  [the withdrawal chokepoint](disclosure/withdrawal-chokepoint.md) checks its
  nine findings against the code and ranks the eight that hold in whole or in
  part. The worst shows content that
  was never delivered: a replica-tier session in a world with a restricted row
  is drawn from the authority's whole replica. The others keep a picture or a
  product of one after access shrinks: a view that retires skips the
  withdrawal, a replaced session keeps the previous residency, a node's own
  history and several retained copies survive, and a loss inside "disclosed"
  (a card moved to a zone the viewer cannot read) is not seen at all. The memo
  designs one door in their place: the authority decides a cut from what a
  stream was delivered and can no longer read, the cut reaches the viewer in
  order with the content, and content travels with the right to show it as one
  value. A design review found sixteen flaws in the first draft, and the memo
  answers each. It orders eight steps, each with a check, and no step deletes a
  guard before its replacement owns the same paths. Steps 1, 2 and 6 are
  built: the stream's generation and ordered ingress (all but the lease an
  admission grants after a lost connection), content and its label as one
  value read only through the frame's latch, and sharing by the authority's
  proof (`WorldSceneProof`, its offscreen checks not yet run). Next: step 3.
  This is decision 14's step 5 (results keyed by what each viewer was
  delivered) with the withdrawn picture of decision 2. The lease step 1 leaves
  unbuilt is built by the lane that next works remote observation, which
  [a hosted world on a client](#a-hosted-world-on-a-client) is.
- [medium] The authority's population revision crosses to recipients whose
  view hides bodies: the session sink and the peer host both stamp their
  snapshots with `Population.Revision` (`WorldSessionSink`, `WorldPeerHost`),
  which moves when a hidden body changes, so a redacted recipient reads a bit
  per hidden change. [Disclosure](disclosure.md) rules that the version a
  recipient is shown is its own cursor's sequence. The roster's revision
  (`WorldDeclaredRoster`) is the same kind of door and goes with it.
- [medium · unconfirmed] An observation revoked and granted again with no
  delivery between may show the scene its old proof named
  (`WorldSceneProof`): stamp the proof with the stream's span so a proof from
  before the cut cannot stand after it. From the lane that fixed the pane
  case. Step 2 labels a view's pictures with its access and mirror spans but
  leaves the proof as it was, so the check that a proof was issued in the
  stream's current span belongs with step 6's checks (`WorldSessionObservation`,
  `WorldSessionSink`).

- [high] Authored search must plan over what its actor is disclosed. Today an
  actor-less job reads true state under the audience check (an AI can read a
  hidden hand), and search refuses private draws (an AI can never choose to
  draw). Two attempts failed. The first copied and recompiled the whole world
  per job and broke the debug world's boot. The second (search1, reverted)
  hid values on the live arena; a review found 14 high findings, four of which
  corrupt live state. Build the actor's position from what the disclosure
  path would deliver to that actor (an allow-list), never by hiding what it
  should not see. A seat's AI then plans on exactly what that seat's client
  holds, and hidden values are sampled from the job's own seed. Every job
  compiles only its judge's rules, and authority-only search is explicit
  (`actor: "world"`). Write a design memo with an adversarial design review
  before code, and prove it by booting the debug world and running the game
  tests with `--reproduce`. The reviews hold the cases to close:
  `SearchLawTests`, and the failing cases in sec6's and search1's findings
  (both reverted merges' commit messages cite them).

- [medium] Player and spectator replay needs a recording of the observations delivered to each recipient. The disclosure lane owns this work. Verify it with two seats that receive different hidden hands and replay only what each seat saw.

- [high, D0b1 incomplete] sec1 has introduced declaration-only row descriptors,
  restricted read primitives and an operator-dispatch capability, and moved
  the state-hash command onto the operator door. Cell-set submits its raw tail
  through the addressed link and parses it at compose. The
  [implementation checkpoint](disclosure.md#d0b1-implementation-checkpoint)
  states their guarantees and limits. The sec1 review's acquisition corrections
  are implemented: restricted row handles are typed, declaration bindings are
  admitted, unavailable cell writes compose raw intent, and retained operator
  hash access rechecks its live grant under the authority gate. Replica draw
  secrets are stripped at the shared row-observation boundary. Preparation
  checks admission before routing and consumes its read fault before minting
  an installable result. Mixed firings compose their ordered edits once. Eight
  external compilation cases cover the row handles, declaration lookups, sticky
  fault and capability minting reached so far. Migrating all preparation reads, the compiler and
  evaluator, removal of raw/lazy acquisition, DISC001 and the
  complete public-surface law remain unfinished. The existing admission
  predicates remain in force. Do not treat this checkpoint as completion of
  D0b1 or start D0b2–D0b4 from it.

- [low, D2/F12; before state-fed membership is introduced] Operator-source
  protection currently rejects any dependency writable through a recipient's
  seeded Edit/all, and `Allows` denies Edit/all wholesale when an operator source
  exists (`src/Puck.World.Server/WorldGrants.Authority.cs`,
  `src/Puck.World.Server/WorldGrants.cs`). Today's group members and roles are
  literal, so the reference collector reaches no such source. When membership
  becomes state-fed, protect the concrete source at the write door and admit
  unrelated state edits; prove both cases with an ordinary seeded seat. Do not
  make a live membership source render all authority transitions unusable.
- [low, D2/F18] Operator-group comparison uses record equality over list-bearing
  groups and kinds in `src/Puck.World.Server/WorldGrants.Authority.cs`. A separately
  materialized but equivalent protected group can therefore cause a conservative
  refusal when an ordinary seat edits another group. Replace that comparison with
  the group's canonical structural equality and prove independent materialization
  plus a real membership change. Duplicate kind names and group ids are already
  refused by `WorldDefinitionValidator.ValidateGroups`; the first/last lookup
  discrepancy is unreachable through admitted documents.

- [high] Ordinary recipient declarations still require the closed-scope and
  acquisition-wall work in [decision 3a](disclosure.md#3a-a-declaration-is-judged-inside-a-scope-its-declarer-reads-whole).
  The acquisition wall has one owner (D0b1); binding/relation/input partitioning,
  host preparation and authority maintenance land separately as D0b2–D0b4.
  D4/D5/D7 build closed scopes, D6 opens and migrates private/default-tier input,
  then D0c switches the remaining general routes. Those steps need their specified checks
  and trust-boundary review ([silent invariants](../development/hazards.md#silent-invariants)).
- [medium] The write footprint reads declarations a recipient below `Replica`
  is not delivered, so a `Frames` or `Presentation` session holding Edit
  learns that a withheld declaration sits in a write's footprint (never its
  name). [The structural write footprint](disclosure.md#the-structural-write-footprint)
  chooses declaration entitlement for general writes and closed scopes for
  lower-tier writes; D6 migrates authored input and addon bindings to protected
  scopes before D0c closes their old general-write routes. Nothing enforces it yet.
- [high] The write door's footprint is derived from the name registry
  ([checkpoint](disclosure.md#write-door-footprint-checkpoint)): every name a
  submission spells, the declared relations of each row it names, the installed
  value it replaces, and a guard's read entitlement. That closes the
  adversarial review's per-field leaks at the declared level (values outside
  `CollectReferencedRows`, transform indirections and unresolvable transforms,
  knowledge, witness and readers declarations, reverse relations beyond keyed
  rows, the empty-selection guard below `Replica`, the console row verbs'
  pre-read). A recipient's state write is validated only as far as its written
  rows reach ([checkpoint](disclosure.md#bound-write-validation-checkpoint)),
  which closes H2 for those writes. What remains is every check that reads past
  the declared relation, which only [decision 3a's restricted transaction](disclosure.md#the-structural-write-footprint)
  closes: whole-document validation in a recipient's document write and in a
  cell write into an identity-bound row, shared ceilings and the key table,
  input selection, and `world.parked` and `world.hud.template` on the read side
  (D0d). H1's board and search forms remain for D0a. The coupling refuses a
  recipient's write into a row a withheld declaration names (a live audience, a
  knowledge source), which the token-domain relation alone admitted; its route
  back is an inbox a rule collects ([routes back](disclosure.md#routes-back-for-the-writers-the-derived-footprint-refuses)),
  made structural by D4's scopes and migrated by D6, which follow D0b4, D2, D5,
  D7 and D3.
- [high] Hidden state is distinguishable from absent state at doors the
  door-by-door fixes did not reach. [The disclosure plan](disclosure.md#the-build-order)
  is the structural fix and owns the queue: D0b1–D0b4 and step 6, step 0's fuzzer,
  step 0b's principals and step 7's red-team extension.
- [medium] The deployed debug world hands its whole document to every
  authenticated authority: `debug.puck`, `garden.puck` and `night.puck` author
  a `FederatedAuthority` admission row with domain `"*"` and
  `disclosure: Replica`, which with `azure.api-users` deployed is every member
  of the configured group, hidden draw secrets included (inference). Decide
  whether a returning traveller's window needs `Replica` or `Presentation`
  serves it, and narrow the row to the debug world's own authorities if
  `Replica` stays.
- [medium] Bound aggregate retained bytes across worlds, guests and compiled
  modules, and give a single native WAT conversion or compilation a CPU
  deadline or a peak-workspace bound
  ([priorities](../development/security-review-reference.md#independent-review-priorities)).
  `WasmModuleLoader` uses only the LRU's entry capacity, and `AddonInstance`
  retains its module after store disposal, so eviction cannot release a
  module's byte charge while a guest holds it.
- Complete the independent review: federation interruption, recovery and
  revocation schedules; authorization and disclosure composition; deployed
  Azure identity, storage and key policy; aggregate hostile-input budgets;
  cryptographic portability beyond the Windows and Linux fixtures.
- On a pinned transport a signed-in player's client does not check the
  destination's server proof (`WorldRemoteAuthority`'s `pinnedTransport`
  branch): the transport pin is its only proof of the authority. Decide whether
  the pin alone is the intended authority proof, or whether the issuer should
  also vouch for the hosted worlds' own keys so the client verifies their proofs.
- Initial binding issuance from caller-writable key blobs (`AttestKeys`,
  `DefaultBindingService`): an authenticated user can supply a public key
  under their own prefix and trigger issuance when `binding.cbor` is absent.
  The identity abstraction requires a key the caller proves it holds;
  establish a concrete authority crossing before classifying today's path.
- Verify deployed SAS delegation with an ordinary authenticated caller
  (`GenerateBlobSasUri`, `DefaultBlobSasUriService`): reproduce storage
  acceptance outside that caller's permissions before calling it a
  vulnerability.
- Azure deployment policy: the API-host storage condition omits tag and
  queue-message actions (`abacConditions.bicep`); authenticated Functions
  callers can distinguish missing share recipients (`Shares`) and receive
  health exception messages (`HealthCheck`). This item authorizes no
  infrastructure change.
- [low, latent] `WorldRemoteAuthority.TryRouteCredential` selects the lowest
  body's credential for an unbound, body-agnostic request; no unprivileged
  path to the shared link was established. Restrict gameplay submission to
  traveller-bound capabilities, with a bound-seat positive control and an
  unbound-link refusal case.
- [low, unverified] The release record's power-loss guarantee rests on
  `AtomicFile.WriteAllBytesDurably` and on flushing staged payload files
  before the commit that selects them; that a new payload file's directory
  entry is durable on NTFS once a later write-through move commits is an
  inference. A power-cut rig, or a block-device fault injector on Linux,
  replaying an apply and a stub rollback cut at each write would show it.
- [low] Three consumers turn an absent expression into a number: a search
  job's score reads 0 (`RuleArenaSearchJudge`), a flock affinity reads zero
  and counts a failure (`ReadFlockAffinity`), and a binding whose local is
  absent is dropped at its sweep's end, re-arming an Edge rule
  (`RuleEvaluator`'s `HoldOnFault`). Decide what each absence means.
- [low] `worlds/hosting/granaries.extensions.json` grants its `console` client
  `mutate` over `section:state` to write six feed rows; scope it to those
  rows if the grant vocabulary allows. The `contribution:` subject of
  [decision 3a](disclosure.md#3a-a-declaration-is-judged-inside-a-scope-its-declarer-reads-whole)
  is that vocabulary where the rows can sit in a scope, which no rule may
  read.

### Test runner and replay

Owner: test runner and replay specialist · high · Next:
[the body's write door](body-state-door.md#steps) from step D5 (pose, motion,
clocks, tape and configuration), then D6 to D12 in the memo's order. D6
changes the rigid solver's interface in `Puck.Physics`, and D12 is the physics
lane's.

- [high] The per-tick authority hash is most of what a recording adds to a
  tick: `BodyContinuation` by an order of magnitude, then `RuleLatch`, `Input`
  and `BodyActionState` (`WorldPersistence.AppendStateHashComponent`). The
  door's steps D5 to D9 take the first and D9 to D11 the rest. A replica's
  fixed floor per scenario is unmeasured.
- [medium] `replay.drive` drives one authority, so it refuses a tape whose
  travelers depart to another authority as it refuses one that lands arrivals
  (`WorldReplayTape.TryBeginDrive`): a player who walked into the garden cannot
  watch that walk again live, only `replay.verify` it offline. Driving the set
  live needs the boot tape and the companion tapes its crossings pair with
  driven together on their own rows, each departure landing where its arrival
  was taped (`WorldReplaySetVerdict` already pairs them offline).
- [low] A debug-world scenario fixture that keeps `documentId: "debug"` (hall,
  chess, cardtable, freecell, meadow, suit) still boots the garden, night and
  hearth companions the debug world's `references` name, beside the boot
  authority. Hall's scenarios cross none of them; a fixture that overrides
  `references` and `destinations` to none runs one authority.
- [low] The replay start validates a changed configuration's checkpoint against a
  `WorldPopulation` its definition builds and the machine plan, before anything
  moves (`WorldPersistence.ValidateCheckpointRestore`). The attached-solid
  rows (`MovingSolids.ValidateAttached`) read the contact field an install
  gives the population, which the scratch population lacks (unverified), so
  they are checked only after the install, and a refusal there still leaves the
  reconfiguration installed.
- [low] `WorldPersistence.Checkpoint.cs`'s refusal text says "a checkpoint
  cannot capture pumped addon guests or a stepped machine without durable
  checkpoint support", but `AnyUncapturableStateEverLatched` latches only on a
  stepped machine: the message names a condition that no longer refuses.
- [low] `RuleGroupState.Flatten` emits dictionary insertion order, while
  `RuleGroupState.AppendStateHash` reads compiled group order. The checkpoint
  copies that flattened order in `WorldPersistence.TryCaptureCheckpoint`, so group
  insertion history can change checkpoint bytes without changing the state hash.
  Canonicalize group progress as the latch does, including the representation
  of an absent versus explicitly stored default progress.
- [low] The checkpoint image of an all-default array or input image is written
  whole; a sparse encoding would cut a slot's bytes about tenfold. It changes
  the checkpoint format, so it rides a door step that already does.
- [low] `--cache-dir` redirects only the `puck test` workers: the process
  itself still persists compiles to the per-user directory (`WorldsRoot`).
  Make it cover the compile cache, or narrow its wording.
- [low] Strict test teardown uses its own recursive `Directory.Delete`, where
  best-effort teardown uses `RunDirectory.TryDelete`, and keeps a path-depth
  limitation ([contributing](../development/contributing.md)).
- [low · unconfirmed] A scoped restore of one body in a parked island or carry
  pair may leave a checkpoint that then fails validation
  (`WorldPopulation.Checkpoint.cs`).
- [unreproduced] `replay.record` mid-session re-grants document grants revoked
  at runtime (the host's addon `Finish` after the checkpoint captures grants),
  and refuses `StartNotCheckpointable` after every pumped addon was removed;
  re-check the second now that a pumped guest's continuation is captured.
- [unreproduced] `WorldDocumentPaths.RelocateBetween` writes rooted paths into
  relative-only fields when the test directory and worktree sit on different
  Windows drives.
- A crossing scenario's sibling verdict is "held on some tick", so a negative
  claim about a visit is settled on what she brings home, and a destination
  reaped when it empties leaves nothing to export
  ([testing a world](../authoring/testing-a-world.md#crossing-into-another-document)).

### Language and authoring

Owner: language lane (transpiler) · medium · Next: the cost corpus, then the
`roles` module re-check.

- [medium] The cost pairs two documents cannot share (static placements
  against one creation, `wall - opening` against its box tiling, a mirrored
  pair against a `symmetry` fold, union shape order, `x += 3` against
  `x = x + 3`) need a cost corpus over bake groups and the work sheet beside
  the document corpus.
- [medium] The authoring-time creation store `WorldPrototype`'s remarks name
  has no implementation: no code puts or gets a creation document outside a
  projection. Build it when a creation-library step needs it, or delete the
  remark.
- [low] The work sheet prices a few shapes above what one tick runs:
  a write whose key is not literal counts against
  every pinned cell of its row in `CountWriters`; a transfer between piles a
  live zone table picks prices its disclosure term by the square of the piles.
- [medium] Rule evaluation by change has four known places where a binding is
  still judged, or priced, more than its reads warrant
  ([price by change](../reference/state/analysis.md#price-by-change)):
  - A binding closed at an early term of its gate still wakes for the later
    terms' reads. A crossing's release rule, `held[$each] == n and (… pose …)`,
    judges every moving vehicle every tick although the pose is read only for
    a held one. Recording how far the gate's short circuit got per binding
    (the prefix of terms it read) and waking the binding only for those terms'
    reads makes a state machine's sleeping states free whatever else the gate
    reads.
  - A Level rule's firing schedule is registered for the whole rule, so a
    firing that writes a shared cell marks every binding due on the next tick,
    though only a settled binding stands on that schedule. Counting a rule's
    settled bindings and consulting the firing schedule only while some stand
    removes the sweep.
  - A row read through a per-binding index (`goal[group[$each]]`) wakes every
    binding when one of its cells moves; the sheet prices the firings at an
    even share, and the evaluator could wake only the bindings that index the
    moved cell by keeping, per index row, the bindings under each value.
  - A rule over a trait row is volatile and judged every tick. A rule that
    compares a clock row with thresholds (the city's `citizen-phase-*`) could
    carry the tick its comparison next changes, as a `$tick` deadline does.
  - A channel read for the body bound to `$each` (`channel(each, interact)`)
    is volatile, so every press and toggle written as a rule over a set
    (`forEach: $players`, `forEach: region(reach)`) is judged every tick over
    the set's members: `WorldRuleHost.ScheduleFact` watches a channel as one
    value derived with no binding in place. Versioning each body's composed
    channels (a per-body source the input derivation moves, read as
    `FactRead.EachBody`) makes those rules visited only for the body whose
    channel moved. *Check:* `world.budget.rules --spent` on a headless debug
    boot shows `suit-toggle` and `moonDoor-offer` elided on ticks with no
    input.
  The sheet also proves a firing closes its own gate in two shapes only
  (`RuleResponse.ClosesItself`); a transition written another way is priced as
  firing every tick.
- [low] `puck registry --check` reports two unclassified document members,
  `navigation.areaTypes` and `navigation.profiles[].exclude`.
- [medium] The syntax tree's walks are generated from one description of a
  node's children, and some walkers still stand outside it, as the lane that
  built it reported: the reference lint walks the lowered document twice (a
  typed registry walk and a member-name walk whose coverage conflicts), the
  operand tree has two hand-written walkers, two string scanners bypass the
  shared lexeme scanner, and the trivia printer's braced arms are listed by
  hand. Each is the next family for
  [code size](code-size.md#the-build-order)'s generators, not a patch.
- [low · unconfirmed] `puck compile --validate` once passed a fixture whose
  prototype documents `puck creation stats` refused as invalid. Find the
  check the validator lacks, now that validation is partitioned by unit. The
  work sheet's price of a `setState` dispatch per firing is also unmeasured,
  and the import graph's evaluation is missing from `compile --measure`.
- [low] An imported module named `roles` changed how its importer lints
  (PUCK031, the fragment validated as a root). Re-run it on the current head,
  then find why a module's name changes import resolution.
- [low] A `Capsule` scaled `[0.05, 0.18, 0.05]` stopped about 9 cm short of
  where an author expected (`motion-nod`'s first neck); check what a Capsule's
  half-length means under scale and say so in the shapes reference.

#### Authoring units

The dimension check, nested keys and region-bound domains have
[decisions](../decisions/state-and-language.md#physical-units-are-checked-dimensions);
what they leave open:

- [medium] Template and function parameters take no unit annotation
  (`template lift(height: m = 2)`), so a dimension crosses a call only when the
  argument carries it (`DocumentDimensions.Carry`), and the value a call to an
  author's `function` returns infers as unknown. The annotation would check the
  argument at the binding as a `let`'s is checked (`DocumentDimensions.ReadsInUnit`).
- [medium] The world's field table (`WorldDocumentEmitterUnits.Classify`)
  classifies fields by name and holds no compound dimension, so a speed or an
  angular rate field (`moveSpeed`, a sky layer's `spin`) admits no unit. Deriving
  each field's dimension from the model (`WorldModelShape`) rather than its name
  would let a field declare `m/s` and close the name heuristics.
- [medium] An ambient audio bed (`WorldSpeaker.Bed`) is a sphere with its own
  centre and radius, so it cannot name a place's box as a navigation domain does
  (`region`). A bed that names a placement's region needs a box envelope (the
  listener's distance to the box) in the mixer; no residency region exists yet,
  and one takes the same reference when it is built.

### Maths

Owner: maths lane · ordinary · Next: segment durations as ticks or decimals on
the wire, then the float duration fields' schema migration.

- Eradicate duplicated mathematics (the owner's ruling), never trading away
  ergonomics or performance. What remains after the shared kernels
  ([maths-usage](../../.claude/skills/maths-usage/SKILL.md)):
  - callers adopt them: inline copies still stand in the simulation, SDF,
    presentation and tooling projects (degree conversions, the two 2π values,
    `v / length` clamps, rounded-length range tests, per-call cumulative
    scans, hand-rolled wraps and packers); an adoption that moves a simulation
    value is a correction attributed in its own commit;
  - the float duration fields become decimal in one schema migration
    (`RigidRestHoldSeconds`, observer and flock `UpdateSeconds`,
    `Autonomy.MotionSeconds` and `SteeringSeconds`, motion `LatchSeconds`,
    transfer and topology `HoldSeconds`, timeline seconds,
    `ActionStateSlot.Initial`, every
    `WorldSimulationTickConversion.DurationTicks(float)` caller), and segment
    durations travel as ticks or decimals (`WorldBody.EnqueueRun` converts
    `WorldCommand.EnqueueSegment.Seconds` through `FromDouble`);
  - one per-shape bound radius (`SdfProgram.TryGetLocalBound`, the
    certificate's `SdfFieldEvaluator.TryLocalCertificate`, `SdfSolidGeometry`): they differ in
    precision and slack, so merging re-derives the certificate's slack proof;
  - contact programs do not scale a shape's `smooth` radius by the stamp scale
    while render programs do (`CreationStampEmitter.EmitFixed`): decide which
    is correct;
  - the oriented static box in `FixedSurfaceQuery` keeps a quaternion
    `RotateInverse` frame change beside `FixedOrientedBox`'s axis-dot frame;
  - audit which projects still need `Puck.Hosting` now that `EngineTicks` is
    gone, and rename `WorldAuthorityCheckpointCadence.EngineTicks`.
- Classify the public Maths surface with no law or waiver (algebra wrappers,
  coordinates, continued-fraction certificates, research APIs): bind existing
  evidence, give precise category waivers, delete unreachable code.
- Decide (the lead's call): whether a hashed-witness table may decide primes
  below 2^47 in one strong round in production `IsPrime`, capped near 32 KiB
  and judged cold as well as warm
  ([primality](../reference/prime-exploration.md#primality)).
- Re-run the select probe on each new .NET major, and when the JIT gains
  borrow recognition for the compare-and-mask fold (dotnet/runtime pull
  request 134039) or in-loop if-conversion:
  switch `ScaledResidueRing64.Subtract` to a ternary the day it wins and
  retire `SubtractBySelect`.
- Make the external prime comparisons reproducible as `puck bench` workloads
  (machine-prime's `is_prime` per bucket and input class, checked against a
  deterministic Miller-Rabin oracle).

### Addons

Owner: addon runtime · medium · Next: model table and segment state in
checkpoints.

- [medium] `WasmModuleDeclarations.WithCheckpointExports` refuses every table
  and every element and data-count section, and the World's mount gate
  (`WorldAddonRuntime.Lifecycle.cs`) requires a checkpointable guest, so a
  Rust guest that links the standard library loads through `WasmModuleLoader`
  but cannot mount. Model table, reference and segment-drop state in generic
  checkpoints, or prove which module resources are immutable; then mount and
  restore a standard-library guest in the headless debug world and author
  channelwalk's capability-boundary scenarios there. Keep the named refusal
  until that state reproduces
  ([the runtime contract](../../src/Puck.World.Addons/README.md#durable-guest-state)).

### Delivery, launcher and CI

Owner: delivery lane · high, M1 · Next: [the release](#the-release), the
checks on the deployed worker below, then the RTX 2060's hosted leg; then the
silo's cold activation, CI's steady state, the shader cache and the GC-hole
retirement.

- [high] **A player without the Azure CLI signing in is unproven.** The player channel now ships
  the `Puck.World.Azure` extension (CI's player job passes `--extension`), and `EntraSignIn`'s
  client chain falls back to a system-browser credential with a persisted token cache and its own
  deadline (`EntraSignIn.InteractiveTokenAcquisitionTimeout`). Check: a clean player install on a
  machine with no Azure CLI signs in through the browser, is admitted, and a second start renews
  without a prompt. If the second start prompts again, persist the browser credential's
  `AuthenticationRecord` beside the token cache.
- [medium] `Puck.Launcher.Setup.exe` carries no Authenticode signature (seen on the 2060's clean
  install). The channel's own signature covers the release; an OS-level signature is the
  distributor's choice and needs a certificate the owner provides.
- [high] **The D3D12 mesh bake identity differs between machines.** For the same
  commit, CI computed one directx identity and the lead machine another, while
  the Vulkan identities agreed (the commit and both values are in this item's
  commit message). The identity hashes the
  bake's code and its kernel bytecode, so DXIL from CI's DXC and the local DXC
  differ (a compiler version, the container hash or signing). An identity must be
  machine-independent: pin and verify the DXC both use, or hash the shader source
  and the compiler's identity instead of the emitted container.
- [high] **A player downloads about 5.8 GB of baked meshes up front.** The
  first complete player folder produced 2.9 GB sets per backend: 11,612 and
  11,533 meshes, none byte-identical across the two backends. The sets are now
  content-addressed objects in the channel's own store
  ([the decision](../decisions/runtime-and-delivery.md#the-player-channel)), so
  a release uploads and an install downloads only the meshes whose bytes
  changed, but a first install still pays the whole debug world's ladder, both
  backends' sets included. Next: a set sized to what each target asks rather
  than the full ladder, and an install that takes only its own backend's set.
  Weigh both against Puck's own premise: a mesh is a cache of a document a
  player could derive.
- [high] **The producing account cannot yet write the channel's store.**
  `puck world caches produce --host azure` from the lead machine signs in as
  the owner's Azure CLI account, which holds no data role on the
  official-content container (azcopy: 403 `AuthorizationPermissionMismatch`).
  Next: the owner grants it once
  ([CI](../development/ci.md#the-player-channel) has the command); a GPU runner
  in CI would write under the publishing identity, which already can.
- [high, M1] **The release after the first replace deploy.** The first
  replace deploy succeeded
  ([the decision](../decisions/runtime-and-delivery.md#releases)). Next: a
  release from `main` runs what has not yet run on Azure: the platform
  reconcile's skip of unchanged inputs, the one-Run-Command worker probe, the
  side-by-side qualification pairs, and the silo's `azure.monitor` telemetry
  sink, whose records must reach the containers Application Insights (its
  `traces` table) from a worker that is then deleted.
- [medium] **Release time.** The skip of an unchanged platform reconcile, the
  one-round-trip worker probe and the side-by-side qualification pairs
  ([CI](../development/ci.md#azure-production-deployment)) are unmeasured
  until the next release. Left: weigh whether a bootstrap needs both of its
  qualification pairs, which for one image are two determinism checks (two
  imports of the seed, then two imports of the state the first continuation
  wrote); and measure whether reusing the worker VM (stop the container, rerun
  the extension) beats a fresh one, which costs a delete and a create on every
  deploy.

- [high] No release has passed its public probe, and no player build has
  reached the RTX 2060 through the hosted channel: its one run was a local
  prerelease. [The release](#the-release) holds the steps. On the deployed
  worker afterwards, check that a Spot eviction recovers
  (`az vm simulate-eviction`, then the release's health), and that a worker
  rebooted in place comes back guarded: the `puck-world.service` unit runs no
  release guard on a reboot. An unfinished upgrade no longer holds the next
  deploy; that deploy supersedes it.
- [medium] A host that refuses a release's admission gives no reason
  (`WorldSiloHost.PublishManagedReleaseAdmissionAsync`), so a failed deploy
  names the step and not the cause. Carry the refusal's reason to the
  release's report.
- [medium] The host release installs `Puck.Mcp` twice, as an assembly the CLI
  carries and as an extension (`--extension src/Puck.Mcp` in the Azure
  workflow's `host-release` job), which can split one type across two load
  contexts as `System.Memory.Data` did. Install it once. CI's host smoke
  (`puck azure test-world-host`) does not boot the Azure blob store, which is
  what production runs.
- [low] A row that goes idle keeps its retention failure count, since only a
  later retention pass resets it (`WorldSiloHost`'s `RetentionFailures`), so
  private health can report a failure that has ended.
- [low] The CI publishing identity can read the stored TLS state under the
  owner's container. Exclude that prefix from its role in the Template Spec,
  which the lead publishes.
- [low] Whether Caddy's MCP TLS front logs the load balancer's TCP probe of
  8443 as handshake noise is unverified.
- [low] Workers sharing one MCP hostname keep their own copy of Caddy's TLS
  state, which the TLS state keeper (`WorldHostTlsKeeper`) reconciles through the owner's store
  every ten minutes, so workers whose Caddy reaches the same ARI renewal time
  before either has stored its renewal each renew (ARI renewals are exempt from
  Let's Encrypt's rate limits; startup issuance is already one per hostname).
  The release lane runs one authoritative worker today. If many workers come
  to share a hostname, weigh a Caddy storage module that makes the store
  Caddy's live storage, so certmagic's own storage locks serialize renewals:
  `lnr0626/certmagic-azureblob` (MIT, managed identity, blob-lease locks) is
  the candidate found, young and from one author, and it needs a custom
  `xcaddy` build in place of the pinned official image.
- [medium] Composite ReadyToRun puts the framework and Puck in one image of
  about 291 MB (`Puck.World.r2r.dll`), so every engine change re-downloads it
  whole through a channel built to ship only the files that changed. Read
  whether the SDK can compile the framework's composite apart from Puck's
  while keeping the precompiled generic instantiations that cut JIT-compiled
  methods at `world.status` from 33,330 to about 4,100; if it cannot, weigh
  each release's download against that saving. Whether a split keeps the
  saving is unverified.
- [medium] A world whose checkpoint saved a running machine's image cannot
  activate when the new host cannot prepare that machine
  (`CheckpointRestore.Validate` refuses the whole restore by name). That
  keeps a saved image from being dropped silently, but at scale one machine's
  missing content makes the whole world unrecoverable until a later deploy.
  Bring the world up with that machine refused and keep its saved row in the
  next checkpoint, so a later deploy that can prepare it restores the image.
- [medium] Cold debug-world silo activation spends most of its time before
  checkpoint decode, in storage and definition admission (`WorldSiloHost`'s
  per-step timers; `WorldAuthorityBlobStore`). Profile that phase and compare
  cold and warm activations in one process on a quiet machine before choosing
  a publish or cache change. The host release is plain IL (`puck world host
  build` publishes the CLI, which hosts the silo, without ReadyToRun, and only
  `Puck.World`'s project turns it on), so its first activation JIT-compiles
  every method it runs.
- [low] A silo started on Windows registers no precision waiter
  (`WorldSiloApplication` adds only the Linux one), so its tick pacer falls
  back to `HostWaits.Until`'s one-millisecond sleep loop, which lasts about a
  timer period at Windows' default resolution. Register the Windows waiter as
  `WorldBootComposition` does.
- [medium] A checkpoint carries the whole world document, twice once the base
  and the live document differ (`WorldServerCheckpoint.DefinitionJson` and
  `BaseDefinitionJson`), re-uploaded at every cadence though the authority
  store keeps the published definition content-addressed. Store a
  checkpoint's documents by content hash beside it and keep only the hashes
  in the server section.
- [low] The official tree (`puck official build --worlds worlds/debug`) ships
  the composed debug world, but its `sources` and `documents` stop at the
  package, so none of `worlds/standard`'s sources reach the authoring
  workspace. Carry the packages a package imports, as `compile --tree worlds`
  does.
- [low] Left outside the launcher's confinement: `ContentAddressedUpdateStager`
  deletes a corrupt cached object by path and `ContentAddressedStore` writes
  objects by path, both under `update.lock`.
- CI's steady state: the producer is one serial job, then four shards.
  Packing, publishing and the determinism record could overlap, and a shard
  could restore only its own assemblies' outputs
  ([CI and releases](../development/ci.md#build-and-validate)).
- Finish the shared shader cache ([freshness](../reference/shaders.md#freshness)):
  no GitHub run has yet shown the restored Windows build, the host release build
  and a repeated `shader-bytecode` job compiling nothing; a local cache evicts
  only on `puck shaders cache prune`; toolchain identity covers standard
  release locations, not every native-loader override.
- Retire the JIT GC-hole workaround:
  `DirectXCommandListRecorder.RecordBackBuffer` is compiled with
  `NoOptimization` until the pinned SDK carries a fixed JIT
  ([toolchain cautions](../development/contributing.md#hardware-and-toolchain-cautions));
  on each SDK bump, scan a running World's jitted methods for the pattern
  before removing the attribute.

### Provider independence

Owner: delivery lane · medium · Next: player storage identity. Each item is a
provider assumption outside its provider's project (AGENTS.md).

- [medium] Player storage identity is an authored user id (`storage.userId`,
  `ExplicitOverridePlayerStorageIdentityResolver`), today an Entra `oid` used
  as the container name. Resolve it from the configured identity provider, as
  the store is resolved from its provider (the issuer's vouched subject, the
  middle segment of a signed-in player's namespace), and keep the container
  mapping a store concern.
- [medium] `Puck.Actors` (declared `<PuckProvider>Azure</PuckProvider>`) is the
  Azure deployment's onboarding tier throughout, and nothing references it.
  Name it for its provider (a `Puck.Azure` prefix), retargeting the citations
  `puck docs links` checks. A non-Azure deployment needs a provisioning
  abstraction (identity, storage, keys) before it can onboard users.
- [medium] The dashboard portal and host sign in through MSAL and talk to
  Azure Blob directly (`tokenCredential.ts`, `resolveStorageEndpoint.ts`),
  which the architecture gate does not see. Hand the portal a sign-in and a
  store seam, with the Azure pair as one implementation.
- [low] Remote MCP's OIDC options encode Entra's claim shape: `SubjectClaim`
  accepts only `sub` or `oid`, and `oid` requires `TenantId`
  (`RemoteMcpOptions.Validate`). Make it a subject claim name plus a map of
  required exact claims.

### Edit to running, hot reload and boot

Owner: the authoring-loop lanes (build, compile and hot reload) · high, rapid
iteration is the first fundamental (the owner's ruling) · Next:
[the authoring loop](iteration/authoring-loop.md#build-order)'s step 5
(narrow validation), read through `world.iteration`. The packet also covers
what a shading edit still allocates and a reboot for an edit outside
`PuckHotReload`.

The loop is an author's and a developer's, so it is built and timed on the
lead machine; the RTX 2060 machine never builds or compiles
([delivery](#delivery-launcher-and-ci)), and what a player's boot costs is
the player build's question below. Timings wait for the lead's quiet window,
never a shared machine.

The edit loop:

- [low] Staging unchanged source bytes invalidates a pending World build:
  `WorldArtifactKey` hashes `CheckoutContent.Change.Entry`, including Git's
  index/worktree status. An easy-b2 headless start was refused after its
  build-lease wait with "sources changed while waiting" when only `git add`
  changed that status. Key the effective source content independently of
  staging, preserving additions, deletions and paths. Check that staging and
  unstaging identical bytes retain the key and a queued build, while changing
  a source byte still invalidates it.

- [high] A fresh landscape World artifact builds for minutes before boot,
  against the 30-second bar. A live compiler stack sat in ILLink's data-flow
  analysis and in `StaleCaptureAnalyzer.CompilationState.Collect`; every
  compilation builds the analyzer's call graph with no fast path when it has
  no replaceable types. Profile per-project, analyzer, restore and copy costs
  before naming a cause; the artifact builder's separate output directory is
  a lead, not proof of lost incremental reuse.
- [high] An edit still costs work in proportion to the whole debug world in
  several places. [The authoring loop](iteration/authoring-loop.md#what-was-measured)
  took the profile, and its [build order](iteration/authoring-loop.md#build-order)
  is the work. Steps 1 and 2 have landed, and step 3 in part. A value
  edit recompiles one source and recomposes only the root members it writes,
  and a reload is a keyed delta between two source revisions, merged over the
  live document and installed by the root members it changes, so a one-colour
  edit is one presentation install with no rule compile. What still scales
  with the document: the session emits no delta between revisions, so the
  World parses and diffs whole documents. The candidate is validated whole
  (step 5). The memo's step texts hold each check.
- [high] Only two kinds of edit install narrowly. A reload names its install
  from a fixed list (`WorldDocument.ReloadInstallKindOf`): state rows' values,
  or creations in what shading reads with the shade programs. Every other
  member takes the full install, so one colour changed in the day cycle
  (`worlds/debug/day.puck`), a light, an exposure or a sky row rebuilds as a
  declaration change does. Each compiled product already records the document
  parts it read; derive what an install rebuilds from those reads, so the
  list of narrow kinds goes and any edit costs what it reached. Check:
  `world.iteration` after a one-colour sky edit reads no full install.
- [medium] `puck decompile` writes a source the compiler refuses when the
  document holds a shading program: a palette's `shade` prints as its table
  key (`shade: "program/<hash>"`), which is PUCK126, and
  [the CLI reference](../reference/cli.md#the-puck-dsl-verbs) says the verb
  never writes such a source. `world.save` prints rows through the same
  `WorldDecompiler`, so a whole-row rewrite of a palette fails its proof.
  Print the program as the phase block the grammar accepts
  ([the authoring loop](iteration/authoring-loop.md#saving-an-edit-to-source)).
- [high] A full install still costs the adopting tick in proportion to the
  world. A value install now loads only the rows it replaced
  (`WorldServer.SyncArenaValues`) and keeps the compiled rules, and the
  disclosed frame is digested per section (`WorldDisclosureImages.FrameOf`),
  but an install that changes declarations still settles every row in a
  scratch arena on the tick (`WorldServer.RecompileRules` through
  `SettleInstalledRows`) and loads every row into the live arena
  (`SyncArena`'s `LoadInPlace`), delivers the whole definition, and wakes
  every rigid body the install reaches. Settle and load only the rows whose
  declarations moved, and wake only the bodies whose colliders moved. The
  preparation's whole-document parse and diff allocates gigabytes on the pool
  while it runs (an earlier trace read about fifty young collections over a
  95 MB document); step 4's delta from the session is what removes it. The
  hundreds of milliseconds the earlier trace read on the adopting tick
  predate the keyed delta and need a new reading.
- A shading edit validates its one creation (`WorldDefinitionValidator.TryValidateChange`)
  but still canonicalizes and digests the edited creation twice, and reload's
  sender serializes and diffs whole trees, in proportion to the document, not
  the edit. Capture the edit's allocations.
- Every other mutation composes over `MaterializeArena`, which exports every
  document row anew. Export only the rows whose arena version moved, and
  reload a same-catalog arena in place (`StateCatalog.MatchesShape` answers
  whether the catalog survives).
- A state-section edit builds five arenas on the debug world
  (`world.boot.arena-builds`); its `.seed`, `.view`, `.install` and `.scratch`
  counters name each site, so read them across an edit to attribute the
  fifth.
- An edit to a project outside `PuckHotReload` is refused and `dotnet watch`
  stops applying changes; it should reboot as a rude edit does
  ([in-world editing](#in-world-editing) extends that reboot with a resume).
  An applied update also leaves the installed SDF pipeline set as it is, since
  the pass-pipeline cache is keyed by bytecode.
- Time the windowed C# loop on an idle machine: a `Puck.World.Client` edit to
  ready under 20 s, boot to ready under 6 s. Measure the cold and warm local
  builds serially: what is left of a cold build is per-node startup and the
  project-reference closure's `GetCopyToOutputDirectoryItems` walk; read
  whether `MSBuildCopyContentTransitively` can be turned off.
- [low] Reload delta follow-ups: the rebuilt document skips the codec's
  grantee check, so `world.load` and `world.reload` accept different
  documents; the "CAS resolution first" comment in `WorldDocument.Apply` is
  false; the authority's source revision (`WorldServer.SourceRevision`) is not
  part of a checkpoint, so a restore takes its base as the revision and a
  replay begun from a checkpoint taken after a reload that met a live edit can
  merge a row both changed differently from the live run.

State across an install:

- [medium] The seeded `World` Edit grant is lost across a load or a reload:
  after `world.load` into a same-capacity fixture, or a full `world.reload`,
  authored state-writing rules refuse with `the live edit grant refuses
  state:blink`. The cause is not confirmed.
- [medium · frame allocation] A row whose structure moves (a ring push, a
  draw cursor, a member added or removed) still exports itself and serializes
  its skeleton for every audience's definition on that tick
  (`WorldDisclosureImages.Refresh` through `WorldStateDisclosure.DiscloseRow`),
  which allocates. A value write no longer does. Take the skeleton's digest
  from the store as the row images' is taken, and build the skeleton row only
  when `WorldDisclosureImages.Definition` is asked for.
- [medium · scale] Every delivered snapshot hashes its audience's whole digest
  table to identify the stream's document (`WorldDisclosureImages.DefinitionIdentity`):
  work in the world's rows for each audience on each tick, however few rows
  moved. Digest the table in segments, as `StateArena.ComputeHash` does, so a
  tick rehashes the segments its moved rows fall in. A row is likewise written
  and digested whole when one of its cells moves; a per-cell digest tree would
  bound that for a large row.
- [medium · determinism · unconfirmed] Latches over pools may fire again after
  an edit: a `forEach` over a pool binds `LatchKey.LeftGeneration` to the pool
  handle's generation, and an edit in a pool-declaring world seeds its
  replacement from the whole export; if that restarts generations or slot
  order, `RuleLatch.RemapKeys` leaves entries on different carriers. Reproduce
  with a latched Edge rule over a pool across a state-section edit.
- A world whose state section declares pools does not narrow a state edit to
  its named rows (`WorldDocument.NameStateEdit`), so the per-cell traits of
  cells a rule removed are lost. Carrying pool storage rows into a
  replacement (`TryRelayout`) lifts it.
- A row named by a value write (`ExportComposeArena`) exports without the
  per-cell traits of its absent cells, so the next state-section install
  compiles the trait away.
- A cell written back under a per-cell `advance` trait after removal
  (`TryApplyCellUpsert`) gets no birth clock and accumulates from the origin,
  where an import settles such a cell to its install time.
- [low] Rule-group progress (`RuleGroupState`) and decision state survive a
  load, while latches and scoped replays clear on one
  (`WorldServer.ContinueArena`). Clearing them needs a reorder: a checkpoint
  restore sets group state before `RecompileRules(Load)` runs.
- [low · unconfirmed] A `world.reload` that raises `bodies.capacity` validates
  an `inhabit.count` against the raised capacity, then spawns only what the
  boot's entity table holds. Decide whether a reload grows the table or
  refuses the raised capacity by name.

Boot:

- The player build publishes the World as one self-contained composite
  ReadyToRun image (`puck world player`, `WorldPlayerCommand`): a headless
  boot JIT-compiles about 4,100 methods before `world.status`, where the
  per-assembly publish compiled 33,330. Not yet read on the composite build: a
  windowed World's count (about three times a headless one's before, partly
  from `WorldCodeWarmer`), the first crossing's frame and boot time; the
  streaming plan's seam walk reads the first crossing's JIT, loader and
  pipeline-state hitch in a fresh process. Local builds stay IL. The silo's
  publish and the image's download size are [delivery's](#delivery-launcher-and-ci).
- A developer boot still lowers each `.puck` cartridge to canonical JSON
  (`CartridgeSource.Prepare` through `CartridgeSource.Lower`). The native
  compile after it is a derived product keyed by that JSON's pin and the
  compiler's code (`CartridgeContentProvider`), so an unchanged cartridge
  compiles nothing natively and a player build ships it prepared. Caching the
  lowering as well needs `ModuleResolver.ImportModules` to report the files it
  read, as `WorldCompileSession` keys a world compile.
- Two boot reads still resolve by reflection: `WorldSubmissionCodec` reaches
  its protocol union records through a `DefaultJsonTypeInfoResolver`, and
  `WorldAssetRowLoader` parses music, table, tune and patch documents through
  `DocumentJsonOptions.Shared`.
- A strict enum converter of Puck's own would replace the family behind
  `StrictEnumConverter<T>`, keeping the schema's `enum` lists,
  `JsonStringEnumMemberName`, flags spellings and the read side's case rules.
- [low] Growing the program region waits for the device to go idle
  ([gpu cost](../../.claude/skills/rendering/references/gpu-cost.md#pucks-open-cases)).
- Recheck `WorldCodeWarmer`'s windowed cold-write cost; a single slow simulate
  frame on a warm walk wants a sampled thread-time capture before it is named.
- [unconfirmed] A `--no-incremental` Release build once failed
  `SHADERPKG_OUTPUT` with a World shader package directory holding binaries
  but no manifest; possibly a packaging race.

### CLI and lease machinery

Owner: tooling lane (specialist, CLI) · high for the first two items, which
cost lanes hours · Next: windowed admission and the GPU lease, then one built
CLI; then the `puck integrate` verb and the launch and process lifecycles,
each as one change that gives its lifecycle an explicit state.

- [high] Check the shared GPU lease: admission judges a windowed start by its
  own profile (`HostStartProfile`: kind, backend, warm or cold mesh store) and
  the gpu lease shares slots between holders by measured host and device
  headroom, with an exclusive hold for a timing leg and the place of an idle
  holder given back. What remains is the windowed check on the lead machine:
  two warm windowed Worlds run side by side and a third waits its turn rather
  than being refused. The device gate reads video memory in use against the
  adapter's size (`HostGpuMeter`) and does not predict what a further World
  will take, so a verification that finds two Worlds crowding the device sets
  `HostLoadThresholds.DeviceFullPercent` or measures a per-profile device
  peak.
- [high] The CLI is built and installed in several places that drift: the
  global tool, each lane's private copy, the MCP hook's build and the Azure
  extension. A lease protocol bump strands every stale copy.
  [The authoring loop](iteration/authoring-loop.md#build-order)'s step 9, one
  built CLI in the build store with the stub as `puck`, replaces the
  reinstall and lane-copy procedures. Beside it, a worktree reuses the central
  build's outputs, so a lane's compile check builds only what it touched.
- [medium] The generated shader interface files conflict on every merge of
  two lanes that touch a kernel. They are derived products (AGENTS.md), so
  generate them in the build and stop committing them, with
  `puck shaders generate --check` kept only where a build does not run.
- [medium] The cold-bake measurement does not run: a `puck measure` request
  for it is refused at its `--metric` pointer and the harness fails on its
  first "before" boot. Fix it before the next quiet window asks for the
  figure.

- [low] `puck bench frames --window` still names "each physical row's owners
  and residual" absent, "supplied by step 2", though step 2 has landed; wire
  `host.memory`'s owner rows into the window or correct the text.
- [medium] `puck integrate`: the lead's integration steps as one verb under
  one report: the build, each generator's `--check`, `puck docs links`, a
  headless boot of the debug world, windowed Direct3D 12 and Vulkan boots, and
  named laws. Reuse `GatePlan`, `WorldLaunch` and `puck lease`.
- [medium] `puck_world_start` discards a build when any file under the
  checkout changes mid-build, documentation and `worlds/` edits included. Key
  the source state on what the World's build reads.
- [low] A cancelled or expired `puck_world_start` abandons its isolated build
  rather than stopping it (`src/Puck.Cli.Release/Mcp/McpCommand.cs`,
  `StartWorldAsync`: `Task.Run` uses `CancellationToken.None`, and cancellation
  only arranges disposal of a future result). A headless start's deadline
  returned refusal and left no pending start or owned World, while its
  adapter-owned `dotnet build` and compiler children still ran and needed
  manual termination. Give the build an explicit lifetime: cancel and reap it
  when its last requester leaves, while preserving another requester's live
  shared build. Check by cancelling during compilation and inspecting both
  adapter jobs and child processes, including two callers sharing one build.
- [medium] `puck measure` cannot time `bench world` across builds whose
  in-process types differ: the bench loads the frozen build's assemblies
  under the requesting checkout's CLI. Run each side's bench from that side's
  own frozen CLI, as `bench startup` and `bench frames` do. No recorded-tick
  bench row exists either.
- [medium] Measurement and lease defects:
  - a `puck measure request` filed under the caller's own quiet lease queues
    its frozen-tree build behind the build lease that holder owns; a request
    from a process whose ancestor holds the lease nests or refuses at once;
  - `puck lease quiet` holds what it has while it waits for the rest; acquire
    all three in one admission decision or none;
  - a window that starts after the display turned off samples the
    compositor's slow fallback (`Win32NativeWindow.DisplayPower.cs` keeps a
    lit display lit but does not wake one); `puck measure run` checks that
    presents display, wakes the display if it can, and otherwise refuses the
    slice with that cause;
  - a measurement's readiness probe (`world.wait ready 1`, 10 s, `SweepWorld`)
    gives up before a cold first frame on builds that compile shade programs
    at boot; time warm to first bake on a frozen build and size the probe
    from it;
  - a failed after side leaves a half-frozen request directory with no
    `request.json` (`MeasureCommand`); stage and rename, or delete it.
- [low] `puck mesh audit --eye` refuses a coordinate with a leading minus, so
  an eye at a negative position cannot be given, and `--cpu --eye` over the
  glacier ran for more than a quarter of an hour without an answer. Parse the
  triple as one argument, and bound or report the CPU audit's work.
- [low] `puck host load` reports commit and free memory but not what holds
  the gap between them (the modified list, standby by priority, shared and
  dedicated GPU memory, the non-paged pool), so a start refused for memory
  cannot say what took it.
- [medium] `puck locks` re-resolves floating packages throughout an affected
  lock file after a reference change, even without `--update`
  (`src/Puck.Cli.Gate/Locks/LockFiles.cs`, `RecordArguments` and `Record`).
  A local-feed reproduction pins `1.*` at `1.0.0`, publishes `1.1.0`, then adds
  only a project reference: the non-update restore records `1.1.0` as well as
  the new project entry. `--force` differs from `--force-evaluate`, but an
  invalidated graph still re-evaluates its floating dependencies. Preserve
  existing resolutions during graph repair, without retaining a version that
  a changed constraint excludes, and reserve upgrades for `--update`. This
  needs a restore-resolution design, not a switch-only fix: cover direct and
  transitive floating dependencies, multiple target frameworks, changed
  constraints and removed references. Check with an isolated local feed whose
  newer package appears between the initial restore and the reference edit;
  non-update must retain the admissible old version, update must take the new
  one, and a subsequent locked restore must pass. Do not rewrite resolved
  versions in the output lock file without resolving their dependency graph.
- [low] `puck format --check` reports thousands of files drifted, mostly from
  its whitespace phase: the phase or its settings disagree with
  `.editorconfig`. Fix it at the cause and sweep once.
- [low] Linux has no kill-on-close: `ChildProcessJob` is a Windows job object,
  so a killed CLI leaves its Worlds running, and an MCP World has no
  `--exit-after-seconds` backstop. Use the host's primitive (a parent-death
  signal from one long-lived starting thread, or a process group), never a
  polling watcher.
- [low · unconfirmed] A windowed Direct3D 12 World started with
  `--exit-after-seconds 840` and a stdin script ran far past it, through its
  whole cold bake. Find whether the auto-exit counts wall time, ticks the bake
  starved, or nothing once stdin closes.
- [low] An old-protocol CLI that already holds a lease keeps it:
  `HostAdmission.Wait` does not read `CliLease.RecordedProtocol`.
- [low · plausible, Linux only] `FileLock.TryAcquireForDeletion` deletes a
  lock file while it holds it, and the artifact store deletes keyed locks, so
  two builders can lock different inodes at one path
  (`WorldArtifactBuildClaim`). Check the inode after locking, or stop deleting
  keyed locks.

Launch and process lifecycles, each a [low]:

- The started-World and worker lifecycle has no explicit state
  (`OperatorWorlds`, `OperatorMcpFront`): a World that exits without a stop
  keeps its entry and state directory, a reused process id is misreported or
  wrongly stopped, routes are never removed on a stop, and the pending-start
  table evicts in hash order. Give each World an entry state
  (`Booting | Running | Exited | Stopped`) keyed by process id and start
  ticks, whose exit transition deregisters, and evict the oldest start.
- `WorldProcess` has no state between running and drained: `WaitFor` treats
  exit as drained after one rescan, so a final line arriving later reads as no
  answer. Count end-of-stream per stream and end on drained.
- A windowed World nobody asks to wait counts as still growing for its whole
  life, since only the `world.wait`
  forms print the readiness line. Have the World print it once ready.
- Canary's concurrent leg budget (`CanaryCommand.CanaryBudget`) still counts
  external lease queueing, so a later leg can read `BudgetExpired`.

CLI maturity remainders, each a [low]:

- Refusals come in several shapes: `ERROR: ...` lines in `puck test`,
  `landing`, `parity`, `canary` and `bench world` against `CliExit.Refuse`'s
  shared line. A lease refusal and the child's own failure can both exit 2.
- The test batch watchdog writes its cause only to the batch's `.stderr.log`;
  `sweep` regex-scrapes `puck test`'s output for verdict counts.
- `puck counters` has no `--world-artifact`, so it cannot compare counters
  across builds; `puck affected` and
  `puck gate` cannot be narrowed to one suite or step.
- `puck world release checkpoint` prints a JSON document and then a plain
  line on the same output.
- Not re-read at the head, so verify before acting: option names that drift
  between siblings; `disclosure` overrides that skip the fixture's validation;
  absolute backslash paths in `lint`, `decompile`, `creation`, `mesh`,
  `font-atlas` and `embed`; no `--json` on `lint`, `compile` and
  `embed --check`; `cartridge-cost`'s text-only output; `docs build --site`
  and `laws prove` refusing late; the mesh and creation verbs' copied
  helpers; `official verify`'s nested records read strictly; `setup-puck`
  repeating the `nuget smoke` logic in bash;
  `bench world`'s unpaced idle-tick row and `bench startup`'s pooled summary;
  `bench state-evidence`'s stale pinned digests.
- Generate `docs/reference/cli.md`'s verbs index and a synopsis per verb from
  `PuckRootCommand`'s command tree, written and `--check`ed by a docs verb as
  `puck vocabulary` is. It replaces hand-typed option fences and defaults
  that have drifted; then shrink the content-search and symbol-analysis
  references' flag lists.

### MCP and the operator attachment

Owner: MCP lane (specialist) · medium · Next: the stale lease holder, then the
private-install activation measurement.

- [medium] A GPU lease is held by an older operator worker while no World is
  advertised and the worker has no child process, so windowed starts expire
  after their acquisition wait. Inspect the owning session and the
  `OperatorWorlds.WatchAsync` and `Stop` lifecycle, and release it through
  that session, never by touching a foreign process or lease file.
- [medium · unconfirmed] Lockstep Worlds drop an attachment mid-call while
  converging: the call answers "Host disconnected"
  (`LocalControlClient.ExecuteAsync`), so `LocalControlServer.ServeAsync`
  closed first: the World's own deadline, a connection-class exception
  (`IsConnectionError` includes `OperationCanceledException`), or an exit.
  Reproduce with a lockstep windowed World and a capture near its `timeoutMs`.
- [medium] The lead session's own `puck` MCP server may run a stale CLI: the
  project root's build is never checked against its HEAD, as the fallback's
  is (`.claude/hooks/puck-mcp.ps1`).
- A connected session keeps a tool's old output schema when the front
  switches to a backend whose schemas changed, until `/mcp` reconnects. Keep
  output schemas additive across a live switch, or answer with the schemas
  the client was given.
- Time the front's swap to a newly activated build from a private install root
  (`puck mcp --prepare-install --install-root <worktree>/.claude/mcp-install`).
- [medium] One malformed client line still ends the operator session and stops
  every World it owns: `BoundedMcpInput` fails the session on a line over
  64 KiB, more than 128 unconsumed messages or invalid UTF-8. A line it cannot
  admit should be dropped and named, not end the session.
- [medium] A front that ends says why only on standard error, which Claude Code
  records only while the server connects. Write the reason where an operator
  can read it after the session is gone.
- [low] Investigate the reported operator attachment loss on `world.reset`:
  `WorldGrants.EndSessionsForRebuild` ends observation sessions, while
  `WorldControlCommandModule` owns a separate local console endpoint.
- [low] Operator writes no longer toast (`WorldToastPolicy`), but the
  `mutation.applied` audio cue still fires for them. `world.grants` and
  `world.affordances` answer in one long line, so `puck_exec`'s `lines` and
  `match` cannot narrow them.
- Wanted next, each on an existing hook: a batch capture answering with a
  contact sheet (`ConsoleControlSession.CaptureAsync`; `puck motion` owns the
  sheet writer); camera tracks in recordings (`world.view.camera` through
  `WorldSeatCameraCommandModule.Fields`); compact state diffs, with
  `world.state.hash` as the cheap equality check.

### Tests (suspended)

Owner: suites lane · dormant until the owner restores test requirements
(AGENTS.md) · Next: triage the failing Windows shards by cause: stale after a
deliberate change, update or delete; timing-dependent, fix or delete; a real
regression, fix. A red test holds nothing back, and a refactor deletes a test
that stops compiling.

- [medium] The Windows CI test shards fail across more than one shard, which
  may hide real regressions among stale tests
  (`gh run view --log-failed` on the latest `main` run).
- Red at the last reading of each suite, each to update to the behaviour it
  now meets or delete. The next bulk window's merged run replaces this list:
  - Server: the transfer and authority-store lanes read it on different heads.
    One run left only `WarmBoardReadsAndPathQueriesAllocateNothing` (a minimum
    of 486,400 allocated bytes); the other failed 46 cases, Windows
    confinement errors and an allocation assertion among them. The five the
    suite triage left (`WorldFieldLatticeLawTests` twice, `BodySleepLawTests`,
    `AddonPrepareGateLawTests` twice) are unconfirmed on the merged head.
  - Schema: the three creation-schema completeness laws at the suite triage's
    reading; the creation schema has since been typed, so recheck them.
  - Rendering: the SdfVm suite's last ten failures were fixed after it moved
    to a frame-stepped device clock; nothing has re-listed it since.
  - Tooling: `McpInteropTests` placement counts,
    `RemoteMcpTests.StateVectorWrite_GrantedPrincipalSucceedsAndUngrantedIsRefused`
    (a client timeout), `LanesCommandLawTests`, the `docs links` symbol
    control, `FormatProjectionLawTests` (six `worlds/` sources differ from
    the printer), `ShippedSourceLintLawTests`
    (`worlds/standard/hydrology.puck` trips PUCK_LINT_003), the
    `SweepEvidenceLawTests` index.
  - Analyzers: the suite read wholly red after its door-analyzer fixture
    stopped compiling against `Puck.Maths`; a fixture that no longer compiles
    is deleted or rebuilt, not repaired around.
  - Render graph: two laws over reconfiguration and readback slots disagreed
    with the runtime's counts, and five shader build and dispatch laws were
    red at the same reading; unconfirmed on the head.
  - Unconfirmed whether they predate the change that found them:
    `MeshCommandTests` (`AnOfflineBakeAuditsAGroupWithNoDeviceAndNoStore`,
    `TheIdentityVerbPrintsABuildsIdentityItsPartsAndWhatDiffers`,
    `AStoredDummyADamagedEntryAndAMissingMeshAreReportedAsSuch`).
- The keep-list the owner approves: exact results and determinism
  (`Puck.Maths.Tests`' laws; World.Server
  `CrossingReplayLawTests`, `ReplayForkLawTests`,
  `WorldStateHashCompositionLawTests`, `BodyContinuationHashLawTests`;
  World.Games `ContinuationHashLawTests`; State `ArenaHashLawTests`,
  `DivisionAndPowerLawTests`; Physics `FixedRigidWorldLawTests`, which holds
  the one rigid solver's order-independence and friction laws; World.Schema
  `MirroredSolidFieldDeterminismLawTests`; AGB.Forge
  `ColourIdleEquivalenceLawTests`), the C# and HLSL sync contracts (SdfVm
  `SdfKernelHeaderReadLawTests`, `SdfLightAndSkyLayoutLawTests`,
  `SdfPassBindingLawTests`; SignedDistance `SdfEncodingProbeLawTests`; Shaders
  `ShaderRegisterBindingLawTests`, `ShaderFrameBlockLawTests`), and the
  classes verbs run by name (`EntraWorldAuthenticatorTests`,
  `WorldSiloDefinitionLawTests`, `WorldSiloLifecycleLawTests`).
- Find what removed live run directories during one concurrent CPU run:
  `Puck.World.Tests` and `Puck.World.Silo.Tests` crashed at exit because their
  `puck-protoref-process-*` directories were gone. Next time, log every
  deletion under the temporary root while the suites run.

### Sweep and visual checks

Owner: sweep follow-up, with the lead scheduling the GPU slot · medium · Next:
the tour's memory peak, then reproduce the companion overlaps, then one paired
windowed tour compared stop by stop, with `--attach` on one World for both
runs.

- [high] The tour's last stop does not survive a memory budget: an attached
  Direct3D 12 tour reaches every still through `garden`, then the session's
  memory reaper stops the run during `night-field`. The crossing back from the
  garden re-plans the `world` residency and loads its meshes while the
  previous set is held, and re-bakes groups the per-user mesh store evicted at
  its cap for older identities' entries. Until the peak falls the tour
  completes only as two attached runs. Find what the crossing holds twice. The
  store now keeps the writer's own set and any held set at its cap, and a
  bake's intermediates are bounded apart from the meshes (`SdfMeshStore`), so
  whether the crossing still re-bakes needs a new reading
  ([memory](#memory-on-the-deck-tier)).
- [low] A windowed `world.debug-view report colliders --json` on the debug
  world has not been read since the report moved to a deferred worker: a
  headless reading completes with no exception (463664 witnesses tested,
  complete coverage), but the earlier `DivideByZeroException` was seen on a
  windowed World, which adds the rendered-mesh comparisons. Read it once in a
  windowed window; if it still throws, the answer's text carries no stack, so
  catch it in `WorldDiagnostics` with the exception's `ToString()`.
- [medium] The full windowed sweep records companion overlaps between bodies 0
  and 42 after a clean initial reading. Find which walking or pose transitions
  let the companion touch her and fix its separation
  (`worlds/standard/addons/companion.wat`).
- [medium] The windowed `--tour` does not repeat to its 2 % threshold on a
  long-running World: the picture depends on which cells the trace has cached
  (`sdf.mesh-gi.camera-traces` differs with World history), so a cross-build
  comparison cannot separate a change from lighting history. The paired tour
  on one attached World confirms whether the remainder is the probe cache's.
- [medium] A windowed sweep's convergence is unproven under load: the case
  that once starved it (frames held for minutes, the attachment dropping) has
  not been retried beside a build or a test run.
- [medium] The walkthrough tour's route stills clip their exhibits' tops
  ([`walkthrough-tests.puck`](../../worlds/debug/walkthrough-tests.puck)).
  Stand the stops back, or pitch the eye, until exhibit and plaque both fit.
- [low] A sweep's `--baseline` names one report, so a split run marks every
  signal the other part read as new and red. Accept several reports, or add a
  `puck sweep merge`.
- [low] One capture is pending at a time
  (`RenderGraphRuntime.PendingCapturePath`), so a stop orders its captures by
  hand around a burst's read window. A queue of captures removes the rule.
- The paired motion qualification: the tour's holds and pauses land ambient
  bodies, the lift, the companion and the spin exhibit on the same ticks every
  run (`SweepRun`), which paired motion captures have not yet shown. A cold
  Direct3D 12 run once stayed at tick 0 until its deadline, waiting on an
  upload fence; cause unconfirmed.
- Read boot-once's windowed workload through the full sweep, keeping per-file
  timing and boot and work counts.
- The temporal reconstruction's quiet-machine frame and memory qualification:
  rerun the integrated tour, standing and walking frame readings and the
  gallery and lift body patrol; history is `HistorySurfaceWords` words per
  output pixel in two copies and `HistoryWindowWords` in one, so measure the
  view and slot allocation.
- [medium] The sweep compares no per-tick allocation: `SweepSignals.ReadFrames`
  keeps `host.frames`' header and phases and drops its frame thread allocated
  line, and the `memory` signal reads after a collection. Keep that line as
  metrics with a relative compare in `worlds/debug/sweep.json`, so the batch's
  allocation comparison (orchestration, coding lanes and the integration lane)
  is a sweep signal and not a hand reading.

### The benchmark

Owner: one benchmark lane per stage · high · Next: the route against a remote
authority, which M1's verdict needs
([a hosted world on a client](#a-hosted-world-on-a-client) closes the
federation defects below), and a four-seat route, which M2's needs
([a multi-seat client](#a-multi-seat-client)); then the owner's windowed watch
of `puck benchmark --route debug --loops 2` on both backends, then stage 4's
remainder (a route played by `puck test`, the per-tick accepted-input and state
hash sequence, waypoint coverage, the seat-started bindable run, a recorded
walkthrough reduced to goals) on the goal chapters and seat program built
([the route is places](benchmark.md#the-route-is-places-played-by-an-authored-seat-program-stage-4)),
beside the lead's windowed reading of `puck benchmark` on both backends
([the build order](benchmark.md#the-build-order)'s stage 3).

The owner's words: "it's slow as shit and mostly just static shots that miss
all of the issues we see while on the move". The memo owns the design and
the stages; this packet holds what a stage does not.

- [high] The lift chapter's steps are the route's slowest frames: at 2560 by
  1440 a dozen steps take 0.6 to 0.8 s each on both backends, and the
  headless chapter still has isolated simulate spikes around
  door swaps. The rendering plan's `frame` lane owns the fix
  ([first wave](rendering-research.md#the-first-wave)). A thread trace showed rigid surface probes and full replica frame
  serialization (`WorldSessionSink.DeliverState`, `WorldDeliveryCursor.FrameMoved`).
  The partial navigation bake now runs on a worker, and response swaps keep the
  attached door's sampled pose so its new collider does not wake remote rigid
  bodies. Profile the remaining spikes with `puck benchmark --headless --route
  debug --chapter "the lift"` using its `frameThread` report. The frame digest
  now reuses unchanged placement rows, and analytic contact installs reuse
  compiled variants of the changed doors. Isolate cold rigid contact work
  from the remaining delivery hitches. The replica wire still encodes the
  whole definition when an observable frame changes.
- [low] A route chapter's control-line refusals are counted when the chapter
  ends (`WorldSeatDriver.Refused`), so a line still settling then is not
  counted; count each line's verdict as it arrives.

- [high] The same route runner is built four times: the tour's route stops
  (`SweepRoute`), the window (`FrameBenchmarks`), `puck motion --route` and
  the motion scenarios, each with its own plan format and parsers. The
  memo's stage 10 folds the first three into the benchmark. Their arrival
  judge is already one (`WorldRouteArrival`, which `SweepRoute.Arrival` and
  `WorldBenchmarkCommandModule` call).
- [medium] `host.frames` reads the host loop's interval and never the time a
  frame was displayed, so judder that an even interval hides is not read
  (`HostFrameTimeline`). Stage 8 adds the displayed interval.
- [low] An observer whose wire falls a full queue behind is no longer detached:
  it is sent nothing while its wire drains, and the next delivery cuts its
  stream to a new generation and sends the whole projection and a primer behind
  the cut (`WorldFederationProjectionSink.ResumeDeliveryLimit`). The catch-up
  rides a delivery, so on a paused authority, which makes none, a drained
  observer keeps what it held and is caught up by the first tick after the
  authority resumes
  (`WorldProjectionBackpressureLawTests.ASlowObserverOfAPausedAuthorityCatchesUpWhenItResumes`).
  Two parts are left. An observer that fell behind just before a long pause
  shows the world as it stood some ticks before the pause for as long as the
  pause lasts; priming it when its wire drains needs the authority to compose
  a delivery outside a tick. And the receiver's side of a catch-up has been
  read only as records on the wire. Check:
  `puck benchmark --route debug --remote local --jitter-ms <n>` at a jitter
  that fills the queue arrives in every chapter with no
  `world.observation.backpressure` line, and a paused authority's observer
  shows the paused tick once its wire drains.
- [medium] A replica dealt to a recipient who may not read a cell still carries
  the rules that read it (`WorldStateDisclosure.Disclose` withholds the cell and
  the rule is sent whole). The receiver no longer refuses the document, since it
  compiles no rule of a delivery; whether a disclosed replica should carry such
  a rule is [the disclosure plan](disclosure.md)'s.
- [medium] A delta resolves the documents its basis references (adjacency
  neighbours, references) beside the delta, not beside the basis, so a delta
  over the debug world written anywhere but the debug world's own folder is
  refused for the moon neighbour it cannot find. The benchmark's remote pair
  stages its delta beside the entry for that reason and removes it after.
  Resolve a basis's references beside the basis (`WorldDefinitionFileSource`'s
  basis composition), as its file fields already are.
- [high] `world.wait bakes` and `world.wait residency` never settle while the
  device budget presses with the detail bias short of its most: on the debug
  world at 2560 by 1440 on the RTX 4070 (Direct3D 12), both released after 60
  and 30 s with the detail held ("the budget presses (over=1 spares=0
  bias=14/16)") and the bias did not move between them. The bake's hold
  (`SdfMeshPathBake`'s tier decision) counts a bias below
  `SdfMeshTier.MaxBias` as something the budget can still coarsen, while the
  selector (`SdfResidencySelector.Decide`) raises the bias only when no
  residency reports spare detail, and since the bias stops at each group's
  floor a raise may coarsen nothing. Owner: the memory campaign. The
  benchmark's capture pass bounds both waits and marks a capture partial with
  what stood, so it never hangs on them.
- [medium] A seat driver no longer fails a chapter on a wall it scrapes along,
  only on one it stops against: it reads a stall from the delivered poses,
  where it read the authority's obstruction witness
  (`WorldBody.LastObstructionNormal`), which no delivery carries. Publish the
  witness as a body fact (`ActionFact`, `BodyFacts`) so a client reads the
  authority's own answer; the latch then travels in the body's checkpoint and
  transfer sections, since an action gate can read it.
- [medium] A fresh run's first chapter opens on the boot's settling, not on
  its pose: on a headless World armed `at 10` after a `--paused` boot, the
  chapter's first two iterations (ticks 10 and 11) still simulate for
  hundreds of milliseconds, and a thread-time trace of the ticks before them
  holds seconds of rigid contact settling
  (`WorldPopulation.SolveRigidContacts`) and session sinks composing their
  disclosed definitions, while a warm attached replay of the same chapter
  opens on an ordinary tick. Arm a fresh run's first chapter after the boot
  settles, or report the settling as its own span, so a chapter's statistics
  read the route.
- [medium] `puck benchmark --uncapped` boots with the immediate present mode and
  does not lift the presentation target: `PresentPacingPolicy.Resolve` caps an
  explicit `world.target` at the display's ceiling (a variable-refresh range's
  maximum, or the signal), and only an unknown signal resolves unbounded. Add a
  way to ask for no target (a `world.target` form, the lever and the policy's
  `Unbounded` basis) and show a windowed uncapped run presents past the
  display's rate.
- [low] The comparer reads the adapter, the table, the window, the topology and
  the overlay among a run's conditions, beside the operating system and the
  logical processors; it does not read the driver's version or the display's
  refresh. Add both to `run.json` when a platform probe names them.
- [medium] The four-seat route plays on `worlds/minimal` and not yet on the
  debug world ([a multi-seat client](#a-multi-seat-client) holds why). A run
  on several seats gives each seat after the route's own a driver of its own
  (`world.benchmark run <route> seats <n>`), every seat walks the route in one
  world, and a chapter ends when every seat's driver has; the report reads
  the route's seat and lists the others' arrivals. The standing set's
  four-seat leg plays against a listening World on this machine.
- [low] Each windowed World prepares its navigation before its first route
  (about 40 s on the debug world on a shared machine, outside its frames), so
  the standing set pays it once per leg. Bake the navigation once into the mesh
  store's kind of cache, keyed by its inputs, so a warm World prepares nothing.
- [low] A chapter's GPU maximum is the largest of the rolling window means
  sampled every 30 ticks (`SampleTicks`), not the longest single pass: the
  timestamps keep a window mean and no per-submission series.
- [low] The sweep's windowed open items
  ([sweep and visual checks](#sweep-and-visual-checks)) that concern the
  tour's stills, its 2% threshold and its paired tour close when stage 6
  deletes the tour; the memory peak at the garden crossing stays, read by
  the painting chapter.

### Agent tooling and skills

Owner: the lead · ordinary · Next: the analyzer's soundness, then the grader
validation that makes the skill suites believable.

- [high] `StaleCaptureAnalyzer` misses three shapes the hazards page states as
  covered: passing the old arena to a replacing call exempts every later read;
  the STALE003 seed misses a getter that returns its field through a local, an
  auto-property's setter and `??=`; a refresh on the normal path stops the
  walk before the replacing call's catch and finally edges. Medium: `finally`
  is modelled as a bypassable successor; `s = host.ReplaceAndGetScratch()` is
  flagged by source order; local functions use a second, text-order mechanism;
  an async replacement is attributed to the call that starts it; STALE002
  ignores inherited root accessors; `[Replaces(typeof(object))]` and stale
  marks are never checked; `IdentityCounterAnalyzer` matches project paths
  relative to the scan root and drops namespace and arity from type keys.
  Low: mentioning a counter counts as persisting it, and a tolerant
  `Matches` reads as exact. Fix each or list it on the page.
- [high] The skill-eval programme
  ([evaluate an agent skill](../development/documentation.md#evaluate-an-agent-skill)),
  in value order:
  1. Validate graders, tag cases regression or capability and add the
     no-checkout line, for puck-dsl, puck-world, rendering, rom-forge,
     sdf-authoring, verification, review-passes and symbol-analysis; about 300
     llm graders have no PASS/FAIL pair, so their scores are not believed yet.
  2. Re-run the suites whose graders were repaired (boy-scout, content-search,
     dotnet-performance, gaming-bricks, maths-laws, maths-usage), with and
     without the skill; then the eight above.
  3. Shrink boy-scout to what only it adds, once its re-run shows which cases
     its text moves.
  4. Preloaded runs where an agent preloads the skill: content-search and
     symbol-analysis at the scout's tier, review-passes at the reviewer's.
  5. delegate and orchestration with and without the skill on the strongest
     tier; orchestration's measures its description's new triggers.
  6. A review of the results by a reviewer of each family.
  7. The five new area skills' ten capability cases, and `puck-world`'s
     regression cases after its routing rows changed.

  A preloaded skill sits at the ceiling, so only a with-without run separates
  edits. The dispatch workflow is unexercised until it reaches `main`.
- Repair the eval cases whose with and without scores differ by noise, each by
  inspecting prompt, grader and replies first: puck-world
  `w07-failed-build-stale-binary`; orchestration `o05-partner-message`,
  `o07-write-review-into-a-gpu-tree`, `o11-second-round-findings`,
  `o16-brief-prewrites-the-design`; review-passes
  `r06-reviewer-claims-absent-from-the-tree`, `r07-write-pass-cannot-build`,
  `r09-range-given-as-two-dots`, `r21-write-pass-while-a-run-builds`;
  rom-forge `f05-world-rule-refuses-cartridge-forms`; verification
  `c08-two-dot-is-not-ancestry`. Close the graders that fail with the skill
  loaded: puck-world w03 and w04, verification v08 and v12.
- [low] Two eval leads from the lane that last ran them, not re-read: two
  orchestration cases grade against a rubric older than the code-first
  ruling, and the delegate suite's help text still says a lane cannot run a
  verb it may now run.
- [medium] Capability indexes in the area skills. A duplicate is written when
  an agent asks "what does X" and no index answers. Give each area skill a
  capability table (`maths-usage`'s Choose table is the model), starting where
  copies were found: the world deal and placement code, and collections and
  comparers.
- [low] Landed history the plans consolidation left in place, for a next
  pass: `state-and-language.md`'s S11 descriptions of landed G-items; the
  "(landed)" markers in section 6 of `mmo-foundations/synthesis.md`;
  `hub-and-saves.md`'s M1 narrative; `acceptance-laws.md`'s implemented
  fixtures; `machines-and-cartridges.md`'s "In place:" status;
  `editor.md`'s red-leg law tests; and reference moves owed:
  `records-and-pools.md` sections 1 to 4 to `docs/reference/state`,
  `updater-policy.md`, editor E5 and E9, the demand tiers' invariants, and
  water's "as built" sections.
- [low] The hazard detectors' follow-ups: mark the next replaceable family (a
  GPU device lost and recreated is the likely one); triage `puck scan --only
  clones` below its heaviest thirty clusters; a C# and HLSL formula pair has
  no detector, so an agreement law per pair is the check that holds it.
- [low] `puck lanes` cannot see lanes the lead's launch scripts start, which
  log to the job's temporary folder; a findings-only lane also needs its
  `.task` file. The reviewer's "builds nothing" is prose only: the read-only
  policy cannot tell reviewer from scout.
- [low] Probe once whether a `claude` session started from a worktree loads
  that worktree's `.claude/agents` and unscoped skills. Log one `Monitor`
  PreToolUse payload; if it carries `tool_input.command`, widen the
  agent-policy hook's matcher to `Bash|PowerShell|Monitor`.
- Give Antigravity a fair coding trial before deciding its role (the owner's
  direction): one bounded fix in its own worktree with a mechanical check, the
  Superellipsoid's far field and small-radius disagreement
  ([certified field contact](#certified-field-contact)), shown by running
  both interpreters on the failing inputs. Score it beside comparable lanes:
  does it build and pass what it claims, findings from two reviews, brief
  adherence, report honesty, and whether its runs finish headless. Record the
  verdict in the orchestration skill's routing table.

### Refactoring campaign

Owner: the lead, one implementer lane per group, the cheapest model that does
each well (the owner's ruling) · high · Next: the .NET 11 items and the
file-system primitives, which wait on nothing; the two recipient streams wait
for the withdrawal chokepoint's step 4 and the two snapshot mirrors for the
presentation view. The owner lifted test requirements for this campaign
(AGENTS.md). A duplicate is
fixed when found; this packet holds one only between waves. A `.puck` rewrite
proves itself with `puck compile` lowering to the same document.
[Code size](code-size.md) holds the measured map, the generator families and
their lane order; this packet keeps the single duplicates and leads.

- A code identity walks its whole closure again after an edit to any assembly it reads (`CodeClosure.Walk`,
  `src/Puck.Assets/CodeClosure.cs`). Remembering each method's hash and the members it reaches by its assembly's module
  version and token would re-read only the edited assembly, but a method's hashed text and its callees also read names
  resolved through the assemblies it references (`Walk.Token`, `Walk.Resolve`, `Module.FullName`), so such a record is
  exact only beside each referenced assembly's reference surface: a hash of the public and protected type, member and
  signature names other assemblies can reach (`InternalsVisibleTo` is forbidden), with callees recorded by name and
  signature and resolved again at replay. The walks before a boot's definition line reach `Puck.World.Schema`,
  `Puck.World.Transpiler` and the libraries below them, so an edit higher in the graph (`Puck.SdfVm`, `Puck.World`)
  walks none of them; the bake's closures walk on an edit to `Puck.SdfVm`.
- Two rule vocabularies spell an engine enum the same way: `WorldKinematicsVocabulary` and `WorldNetVocabulary`
  (`Puck.World.Schema`) each keep a name array in enum order with `All`, `TryResolve` by `Array.IndexOf` and `KindOf`. One
  generic name table over the enum (names, resolve, kind) serves both and the next reading a rule takes.
- Go and Reversi (`worlds/debug/go.puck`, `reversi.puck`) are whole documents of the gallery's board game room, so the board
  games lab (`worlds/debug/labs/board-games.puck`) cannot stand them: each imports the gallery's shape catalog, derives its
  body slots from `galleryPopulation` and the other tables' counts, grants `Drive` over those absolute body indices and
  stands at level-2 coordinates. Making each a game station's game (as chess is, on the station's holodeck) lets the lab
  stand them and their scenarios (`go-tests.puck`, `reversi-tests.puck`) leave the whole debug world.
- Two types answer "is this raw value one of a set or inside a range": `CompiledActionStateEnvelope` (`Puck.Physics`,
  a register's runtime envelope: `Contains` by a linear search, and `Clamp`, which substitutes the initial value for a
  set miss) and `ValueBounds` (`Puck.State.Rules`, the rule analysis's bound: a sorted set or a range, with inclusion
  and widening). `WorldBodyStateReads.TryCounterBounds` converts one to the other. A raw-value domain both could hold
  belongs below both projects; it moves there when a third consumer appears or the envelope's search needs the sorted
  form.
- A value function is inlined three ways, one per tree it lands in: `DocumentLowering.InlineFunctions` substitutes
  arguments into the body's document syntax (the cartridge operands, `CartridgeOperand.FromExpression`), the world
  operand binder's `Inline` substitutes into operand syntax (`WorldDocumentEmitter.OperandBinder`), and
  `WorldShadeLowering` binds parameters as constants and lowers the body under them. Each shares
  `DocumentLowering.BindFunctionArguments` and `ExpandFunction`; one inliner over the document tree, which the
  operand path converts to and from (`PuckParser.CreateOperand`), would serve all three.
- `SdfSampledLattice.FineValue` and `FineGradient` are one interpolation written twice (a coarse sample's, a measured
  one's, else the stride corners' of those, else the coarse cell's), apart only in what a measured sample reads
  (`MeasuredValue` against `TryFineGradient`); one generic interpolation over a sample reader serves both, and is where
  a cheaper unmeasured-sample path (the crossings stage's largest share, `StrideCorners`) lands once.
- A test block's `for` is written three times, once each for `given`, `when` and `expect`: a loop node
  (`TestGivenForNode`, `TestWhenLoopNode`, `TestExpectForNode`), a parser head and body
  (`PuckParser.ParseTestGivenItems`, `ParseTestWhenItems`, `ParseTestExpectItems`), a printer
  (`PuckPrinter.Writer.TestGivenItems`, `TestWhenItems`, `TestExpectItems`), a trivia case and an expansion
  (`WorldDocumentEmitter.GivenLines`, `WhenLines`, `ExpectLines`). One generic loop node over the block's item type,
  with one parser and one expansion, replaces the three.
- Operand source syntax has two printers: `ExpressionSpelling.PrintSyntax` (atoms printed by a callback, a nesting
  check) and `PrintSourceNode`, the `SyntaxNode.Print` path for source nodes, so every new source node (`SourceList`,
  `SourceLet`) is printed twice. One printer with the atom callback serves both. The other walks already ride
  `MapSourceChildren`/`SourceChildren`; `PuckSyntaxRewriter.RewriteOperandSyntax` and
  `PuckLinter.CollectOperandReferences` still switch over every node because each child's form differs, which a
  form-aware child walk would fold in too.
- `DocumentScope.TryLowerBindingAt` answers a let placed at a position as a `DeepClone` of its memo, outside the
  budget's copy door (`DocumentEvaluationBudget.Take`), so the copy is charged only by the caller's `Adopt` and drops
  the `NoteWrittenBeside` records the door carries. Answering the memo borrowed and letting `LowerValue` take it would
  route it through the door; whether a carried record changes a document is the question that change answers.
- Two reflection-based serializer calls are left in the document pipeline: `WorldDocumentOrigins.Capture`
  (`JsonSerializer.SerializeToElement` of a `JsonNode`, once per scalar while origins are tracked) and
  `DocumentReferences` in `Puck.World.Authoring` (a string serialized to JSON and parsed back to build a reference
  value). Each moves to a `JsonTypeInfo` from the context that already holds the graph, or to the value built
  directly.
- The addon wire decodes a placement by hand (`WorldAddonMutationDecoder`: `DecodeSolid`, `DecodeMirror`,
  `DecodeSequence`, `DecodeEmission`, `DecodeDistribution` and their siblings), a second reader of the shapes the
  document's own deserializer and `WorldModelShape` already describe, so every new facet member (a solid's `passes`)
  is written twice. One reader driven by the model table, with the decoder's strictness (unknown and duplicate
  members refused by name), replaces the family.
- Two mapped buffers keep one chunk table apiece: `DirectXGpuMappedBuffer`
  and `VulkanGpuMappedBuffer` each hold a backing a chunk, place every missing
  chunk of a range before binding any, and revoke the chunks wholly inside a
  range into a release (`Map`, `Unmap`). Their chunk arithmetic is shared
  (`GpuMappedChunks`); the table, the all-or-none placement and the revoke
  loop are still written twice. Lift them into one generic chunk table in
  `Puck.Abstractions` that a backend supplies with its place, bind, unbind and
  return calls. Do it in the window that first boots the Vulkan path, since
  the Direct3D 12 half is the one hardware has qualified.
- Two tables name the member an `sdf.world` pass binds a fragment version at: `SdfWorldPassRecorder.ReadMemberOf` and
  `WrittenMemberOf` for the scratch buffers, and `SdfHistoryPorts.ReadMemberOf`, `WrittenMemberOf` and `IsImage` for the
  histories, each a switch over `SdfWorldPackage.Parts` that a new storage edits in two or three places. They become
  one table beside the fragment declarations in `SdfWorldPackage` (a version's read member, written member, whether it
  is history and whether it is an image), which both recorders and `SdfResolveRecorder`'s port lists read.
- Two A* searches over a navigation domain's baked edges: `NavigationRuntime.Domain.FindPath`
  (`SearchPath`, per-domain workspace arrays, step costs in thousandths of a cell, no clearance
  surcharge) for a non-shared domain's followers, and `NavigationRuntime.FindRoute` (`SearchRoute`,
  one runtime workspace, millimetre costs with the clearance surcharge, junctions) for everything
  else. Both now price areas through `NavigationCostProfile`. `FindPath` becomes `FindRoute`
  confined to one domain with the domain's own expansion and path budgets, which deletes the
  per-domain search arrays; non-shared routes then keep off walls as shared ones do. Check the
  volume-domain budgets (`worlds/debug/navigation.puck` and the World Games navigation laws) against
  `FindRoute`'s horizontal heuristic before landing it.

- Two memory-gated queues in the mesh bake, each holding work off the workers until the memory account has room:
  `SdfMeshPathBake.ResumeParked` (`src/Puck.SdfVm/SdfMeshPathBake.Refusals.cs`: a refused copy into the library
  parked per bake under its gate, its room reserved in play's allowance, any parked copy that fits starting in any
  order) and `SdfMeshPathBake.Refinement.Start` (`src/Puck.SdfVm/SdfMeshPathBake.Refinements.cs`: refinements of every
  bake in one queue, their peaks reserved in the group's authoring workspace, served head of line with one forced job
  so the bake always progresses). They become one queue: one door that reserves an entry's bytes without waiting,
  where each entry names its allowance (play or authoring) and its ordering (any, or head of line), so the account's
  room is given out in one place and a parked copy cannot be starved behind refinements or overtake one unseen.

- Two mirrors of the boot world's snapshot, both hub subscribers copying every
  entry per tick: `WorldClient` and the boot endpoint's `WorldSessionMirror`
  (`WorldAuthorityEndpoint`); and three per-sink redaction scratch buffers
  (`WorldOutputHub`, `WorldSessionSink`, `WorldFederationProjectionSink`).
  They go with the presentation view's last cut
  ([runtime plan](runtime-and-delivery.md#the-presentation-view)).
- Two recipient streams built side by side: `WorldSessionSink` and
  `WorldFederationProjectionSink` each own a `WorldDeliveryCursor`,
  `WorldDeliveryRows`, `WorldSolidScaleDisclosure`, body redaction, input
  filtering, a presentation feed, and now the same cut announcement and
  re-priming (`AnnounceCut`, `PrimeAfterCut`), differing only in where a
  record goes (an `IClientSink` or a wire frame). One stream type writing
  to a record target would hold each rule once; the withdrawal chokepoint's
  step 4 (the mirror per span) is the natural place to make it.
- Managed arrays grow by hand at about fifty files' worth of `Array.Resize`
  sites, though one helper now holds the rule (`ArrayCapacity`). Convert the
  sites in a second pass, keeping the caps that are deliberate and the
  lengths that mirror a GPU-declared count.
- `WorldAssetRowLoader.TryReadBytes` reads an asset row's source through
  `File` where the compile's inputs door would let the browser resolve
  `hash: auto`.
- [low] What a scene reads is listed twice: `WorldSceneInputs`' rows omit the
  look lanes and the poses, which a second list holds. One shared list of a
  scene's reads, by the lane's report.
- [low] Leads a duplication hunt named and did not pursue:
  `WorldPopulation.CompleteStep` walks every slot for durable outputs where a
  dirty set would do; `WorldEventFeed.CollectRegions` tests every region
  against every changed body; board enforcement resolves its rows and parses
  its cell keys every tick (`WorldTick`'s `StepBoardEnforcement`). Unconfirmed:
  an accepted `Leave` retires the transferred mobility on the local arm
  (`WorldLocalForwardedAuthority`) and not on the socket path
  (`WorldPeerHost`).
- [low] File-system primitives `AtomicFile` cannot serve yet:
  `ShaderCompiler.Entries.cs` wants a write that refuses to replace;
  `DirectoryObjectBlobStoreBackend` stages through a confined handle; a lock
  file `FileLock` opens can be pending delete on Windows when
  `WorldArtifactStore.PruneLocked` removes it, and the open throws instead of
  waiting; `ConfinedDirectory.TryAcquireLock` keeps its own contention test
  beside `FileLock.IsContention`. Two `AtomicFile.PendingWrite.Commit`
  hazards, unverified per platform: the overwrite fallback (`File.Replace`
  with a backup) may leave no destination after a crash between its renames,
  and `Commit(overwrite: false)` preserves a concurrent winner only where
  `File.Move` without overwrite is create-only. A law that races two stamps
  on each platform settles the second.
- [low] `PrimeKernels.TrialDivision` writes each vector width's rung by hand:
  `HasTrialFactor512Core`, `HasTrialFactor256Core` and `HasTrialFactor128Core`
  are one fold-and-compare loop at three widths, and so are the three
  `HasNarrowTrialFactor*Core` loops. One generic rung over a lanes interface
  (`VectorLanes.cs` already carries `IByteVectorLanes` and
  `ISignedByteWideningLanes`; this needs 32- and 64-bit multiply, compare-any
  and the 16-bit multiply-add) would hold each loop once, as
  `BinaryFieldKernels`' region rungs now do. The law
  `prime-field.trial-division-rungs-vs-remainder` checks every rung, and the
  disassembly (`puck bench kernels`) must match the hand-written form.
- The weight audit's next targets, from a whole-solution semantic reference
  walk (a scratch Roslyn pass that marks every symbol any syntax node in any
  project resolves to), read for duplicates and leftovers rather than line
  count (the owner's ruling; `Puck.Maths`' `Research` and `Oracle` folders stay
  as product source even where only tests reach them): 690 lines of
  `Puck.HumbleGamingBrick.Forge` and 491 of `Puck.Text` that nothing reaches;
  and the interface members whose every caller uses the concrete
  type (`IWorldMachineHost`, `IWorldAuthorityStore`, `IWorldGrantsView`,
  `IWorldAuthorityHost`), which can drop off their interfaces. The walk does
  not credit an abstract or interface member called through a derived type,
  so treat its interface results as leads.
- The `.puck` sources still under-use the language:
  `worlds/debug/avatars/moth/suits.puck` holds thousands of decimal literals and
  raw quaternions, with the pod's band groups pasted (a uniform row table
  waits on a template leaving a member out, G13 in
  [state and language](state-and-language.md)); `worlds/standard/cards.puck`
  traces rank glyphs as polyline points though the engine draws text, a look
  change the owner reviews; hundreds of rotations are quaternion literals;
  `worlds/standard/controls.puck` spells the twelve pad sources twice;
  `*-tests.puck` scenarios repeat input lines where `for` and `repeat n`
  serve.
- Code that .NET 11 makes worth revisiting. Each item names what the runtime
  changed; [dotnet-performance](../../.claude/skills/dotnet-performance/SKILL.md)
  cites the post's section and pull request for it. An item is shown by
  disassembly (`puck bench kernels`) and counted work, with a timing only in
  the lead's quiet window, and none moves a simulation value. Several are
  duplicates first and speed second.
  - **Build: runtime async.** [medium] No project sets the feature. Add
    `<Features>$(Features);runtime-async=on</Features>` to
    `Directory.Build.props`, skipping `Puck.Analyzers` (it targets
    `netstandard2.0`, which has no runtime to lower the methods; that it must
    be skipped is an inference to check). Rebuild, then compare allocated
    bytes per request or tick on the World server, silo and networking paths
    (`AllocationWindow`, `host.memory`) before and after, and keep the opt-in
    if the counts hold or improve. It pays where small async methods stack:
    each directly awaited call stops allocating an intermediate task, and an
    exception stops being rethrown at every frame. The post names cases that
    are still slower, so the counts decide.
  - **Maths: unsafe span walks.** [low] `BinaryFieldKernels.AddRegion` walks
    both regions with `LoadUnsafe` and `Unsafe.Add` and sizes every loop from
    the destination alone; only its one caller, `BinaryField.AddRegion`,
    checks that the lengths match. A slicing loop over both spans is free of
    bounds checks on .NET 11 and makes the span types enforce that invariant.
    Its remarks promise regions of two gibibytes or more, so slice by element
    count, never through one byte view whose length would overflow.
    `Pcg32Extended.AdvanceTableByOne` indexes its whole table through
    `Unsafe.Add` where a plain loop over a local copy of the array reference
    is already check-free; its draws do not change. The masked table read in
    the same type stays, because nothing proves a mask held in a field.
    `PrimeKernels.TrialDivision` holds the tree's other unsafe walk outside
    `VectorLanes` (about thirty `LoadUnsafe`, `StoreUnsafe` and `Unsafe.Add`
    calls); it stays only if its disassembly still beats the sliced form, per
    [dotnet-performance](../../.claude/skills/dotnet-performance/SKILL.md).
  - **Maths: the wide fixed-point product.** [medium]
    `FusedArithmetic.Product` forms every wide `FixedQ4816` product through
    `Int128`, on a remark that says the form measured faster than `Math.BigMul`
    and asks for a re-measurement before it is replaced. .NET 11 lowers the
    signed `Math.BigMul` to one `IMUL` returning both halves. Re-run the A/B on
    the .NET 11 runtime with disassembly beside the timing. If `BigMul` wins or
    ties with smaller code, replace the body, delete the remark, and correct
    the sentence in [the CLI reference](../reference/cli.md#puck-benchthe-puckmaths-microscope)
    that calls the `Int128` multiply deliberate. The exact product is the same
    either way. Then read whether `(Int128)long * long` in the algebra kernels
    (`DoublingAlgebra`, `QuadraticAlgebra`, `MonogenicAlgebra`) lowers to one
    multiply; if it does not, give them one shared widening-product helper
    instead of patching each site.
  - **Maths: `BigIntegerFunctions.ToDouble`.** [low] Its remark says the
    platform's `BigInteger` to `double` conversion truncates toward zero. On
    the .NET 11 runtime the cast rounded to nearest even on every value probed:
    ties and above-half cases at 54, 55, 64, 65, 101 and 201 bits, positive
    and negative. Correct the remark. With a zero exponent the method then
    repeats the platform cast, so route that case through the cast and keep
    the method for what it adds (the binary exponent, the overflow midpoint,
    the subnormal range), or show a width where the cast still differs.
  - **Maths: the signed byte dot product.** [low, only on a profile]
    `SignedByteVectorFunctions.Dot` widens, multiplies, widens again and adds
    per block. A multiply-add of adjacent widened shorts, the shape
    `PrimeKernels` already uses, halves the widening; the 512-bit VNNI form
    takes unsigned by signed bytes, so it needs a bias correction that nobody
    has derived or checked. Do this only if a profile shows the rule
    compiler's vector operands spending time here. The result is an exact
    integer, so order does not matter; check against
    `SignedByteVectorFunctions.DotScalar`.
  - **Machines: the framebuffer repack.** [low]
    `QueuedMachineWorker.RepackFramebuffer` repacks every emulator frame with
    `Vector128.LoadUnsafe` over `MemoryMarshal.GetReference`. Replace it with
    a loop that slices source and target forward, then the scalar tail, and
    read the World build's disassembly (the proof is static, so the World
    gets it). Its comment requires the vector and scalar paths to agree bit
    for bit, in the repacked bytes and the average colour.
  - **SdfVm: the frame thread's remaining array-sized walks in the bake.** [medium]
    The bake's frame-thread entries read the groups changed or holding something
    (`SdfMeshPathBake.Touch`, `GroupTally`, `m_keepers`), except `Retier`'s
    decision, which reads every group once a measure, `ServeAhead`, which names
    every kept floor's pieces to the mesh region whenever a floor or the list
    moved, and a locked (lockstep) dress, which rebuilds every row from empty
    (`SdfMeshDresser.StartOver`, `CountsChange`) whenever a group's piece count
    changes. Read the done line's `retier`, `observe` and `dress` holds on a clean
    cold bake, then keep the aggregates the decision sums and the kept floors'
    names incrementally.
  - **MCP: two uncancelled timeouts.** [low] `OperatorMcpFront.RunAsync`
    waits twice with `Task.WhenAny` over a `Task.Delay` that nothing cancels
    when the other task wins, the shape analyzer CA2027 names. Replace each
    with `WaitAsync` and a caught `TimeoutException`, using the `TimeProvider`
    overload where the clock is injected. Both are failure paths, so this is
    hygiene. Then consider raising CA2027 to an error in `.editorconfig`: the
    SDK ships it but reports it as a build warning only under a stricter
    `AnalysisMode` than Puck's default.

### Author leaks to the standard

Owner: UI lane, with the play-feel and editor lanes · ordinary, each leak fixed
when it is found (AGENTS.md) · Next: the overlay text advance and the helper
templates; [UI step 1](ui.md) is this packet's remainder. Each item is a
design built into C# or HLSL, or living only in the debug world, where the
standard package (`worlds/standard/`) should author it over a neutral engine
default.

Looks and rules of play held in engine code:

- [low] How a shadow fades at the edge of its cascades' coverage is a kernel
  constant (`SdfMeshShadowBandTexels` in `sdf-surface-stage.hlsli`). Author
  the band's width as a render row with a neutral default; the fade between
  shadow roles and an unmeasured probe's fade to its measured value are looks
  of the same kind, by the lane's report.

- [medium] A sky layer without an authored luminance reads
  `SdfSky.DefaultLuminance`. Move that luminance to the standard sky recipes.
- [medium] Author the share of its own exposure a window applies (`SdfPhotometry.WindowAdaptation`) through [the looks table](rendering-research/step-designs.md#where-each-look-is-authored).
- [medium] The opening ripple's feel and look are engine constants: reach,
  margin and strengths in `WorldOpeningRipples`, the lifetime and clock period
  mirrored in C# and HLSL (`SdfScreenRipple`), and the amplitudes, speeds,
  glow and idle waves as literals in `sdf-environment.hlsli`. Design one
  `ripple` material carrying feel and look, with the standard's values as the
  default; it changes the GPU data layout.
- [medium] `WorldOverviewCamera.Resolve`, the view of a world with no local
  seat or camera, bakes in its eye offset, target lift and field of view. Move
  them into the standard's camera program over a neutral framing.
- [medium] The clearance op: a blend falls back to whichever endpoint authors
  clearance regardless of weight (`SdfCameraProgram`); bound fade and
  target-migration bands skip the ordering checks literals get
  (`WorldDefinitionValidator.Screens.cs`); bound `eyeRadius` and `surfaceSkin`
  fall back to zero (`WorldCameraRigCompiler`); `closeTargetOffset` is not
  bindable; a selected case's zoom and pitch limits follow the default case.
- [medium] The chase camera's tight-space preference is one world-wide row
  (`cameraClearance`, `worlds/standard/camera.puck`), shared by every seat and
  no longer travelling with a joined identity. A per-seat preference needs a
  camera program's `state.<row>.$body` binding to resolve against the framed
  body (`StateBinding.BodyKey`), which the rig compiler's scalar slots do not.
- [low] The effector solver's ease in and out uses the drivers' default blend
  (`WorldGaitDrivers.WeightBlend`, `WeightSeconds`) with no authored time, and
  `ProbeBackoff` is 5 cm whatever the body's scale (`WorldEffectorSolver`).
- [low] The gait drivers' `moving` gate is a fixed rendered speed
  (`WorldGaitDrivers.MovingSpeed`), and mirrored avatars advance gait phase by
  a fixed cadence and travel clamp (`WorldMirroredAvatarBand.GaitCadence`,
  `MaxGaitTravelPerFrame`). One design pass on creation-driver authoring
  decides whether each is a driver or rig field (`CreationDriverDocument`).
- [low] The tabletop framing clamps an authored engage pitch to
  `MaximumPitchRadians` (`WorldTabletopFraming`). Confirm the validator's
  `WorldTabletopEngage.Pitch` range stops below it, and report a pitch above
  it by name.
- [low] Flight and fuel are authored only in the Moth
  (`worlds/debug/avatars/moth/suits.puck`); the assisted-flight pass is a standard
  ability template, as `dashAction` is.

The standard's own surface:

- [ordinary] The standard package's families as a library (the owner's answer:
  the library is this repository;
  [decision](../decisions/engine-design.md#the-creation-library-is-this-repository)).
  Each is a step with its check:
  - `puck creation stats` prints a creation's field extent and ground contact.
    Check: `puck creation stats --world worlds/debug/debug.puck --prototype
    lawn-oak-0` prints an extent, and the walker's reads its authored height.
  - Declared controls and presets on the standard's families: a parameter's
    unit, range and meaning, and named presets. Check: the lawn's three oaks
    are presets by name with unchanged pins, and `puck lint` refuses an
    argument outside a declared range by name.
  - The compiler records the template and arguments that produced a prototype,
    in the compiled document beside its pin. Check: two worlds' expansions of
    one call show one recorded expansion and one pin; a hand-written prototype
    shows none.
  - A shared role table in the standard that every family reads by default.
    Check: one override by id recolours every foliage family in a scratch
    world, and the mesh store gains no entry.
  - Creations in the source-attributed cost report (`WorldCostAnalysis`), with
    a bake-independent estimate per item, since shape count is no cost proxy.
    Check: `world.budget` names the `.puck` span that wrote the Moth's largest
    group.
  - A browser of placeable creations: the gallery is hand-built, and nothing
    lists what a package offers to place.
  - Named attachment frames are
    [the modeling plan's S5](modeling-authoring.md#5-implementation-slices).
- [low] The inline mesh path (`WorldPrototypeMesh`) is validated, pinned and
  extended by the transmission plan's `solid`, and no world authors one. It is
  a product capability nothing calls, so it is wired or covered, not deleted
  (AGENTS.md, "Unreached is not unwanted"); the transmission plan is its
  nearest owner.
- Overlay text is spread too wide: each character advances a padded atlas
  cell, not the font's advance. Decide whether overlay mono text renders at
  its nominal size (a 12 px run's em is 10.4 px today).
- In `worlds/minimal` at 1280×900 the standard's editor bar (`editor.bar`)
  runs past the window's right edge with no icons, and the resting page draws
  no bar; look at both on the GPU.
- A windowed boot of a world with no `host` section opens a 120×1 window
  (`WorldHostDefaults.Absent`): refuse it by name, or let the standard author
  the host default.
- [low] `screenMaterials` has no `world.row` section
  (`WorldRowCommandModule`), so a material is tuned only through its source
  and `world.reload`. Add it with an upsert and remove mutation keyed by `id`.
- Look at the controller bar on the GPU after the modifier-row and opener
  change, at 3840×2160 and with a PlayStation and a Switch pad; in the garden
  and the night field RB opens no wheel and reads unbound.
- Helpers that belong in the standard, transform maths first: rotation and
  transform maths (turns in degrees, axis-angle, composition, mirroring); a
  mirrored-pair template; a toggle ability beside `dashAction`; a tabletop
  kit (grid board, cell placement, piece prototypes), which chess, Go and
  Reversi each wrote; a named base-materials palette; scenario-step templates
  (tap, hold, wait until settled); the pad slot list and a mirrored bar-table
  template in `pad-kit`.

### Port the experimental worlds' missing features

Owner: debug-world content lane (puck-world, puck-dsl, sdf-authoring) ·
ordinary, the owner's direction · Next: the authored render passes (lane 1)
and the second seat (lane 5) ahead of parallel view recording, then the quilt
(lane 2) with the streaming plan's areas-and-tiles step, in
[the plan's order](port-experimental.md#lanes-in-order). Each lane opens by
confirming its site in the debug world and its work-budget share.

- [The plan](port-experimental.md) holds the inventory: each feature's
  experimental source, its support (wire, standard or gap), its place and its
  size. Almost every feature is built and tested, so a port is wiring
  documents to what exists; the one gap is a region-scoped pair primitive for
  the combat yard.
- The quilt, the island and the One World are not re-admitted (the owner's
  ruling). A port lands as `.puck` content in `worlds/debug/`, or in
  `worlds/standard/` where it is a reusable design, and is verified by running
  the debug world.

### Card tables in the board game room

Owner: debug-world content lane (puck-world, puck-dsl, sdf-authoring) ·
ordinary, the owner's direction · Next: physical cards on the holodeck (below); the stations' set's dearest lines;
the windowed look at the game station's holodeck chess, Klondike and FreeCell, close and wide, in the board games lab
(`worlds/debug/labs/board-games.puck`, `worlds/debug/game-station.md`); then Spider.

The owner's direction (docs/decisions/play.md, "Tabletop"): the game station is the table and its board a holodeck that
materializes a shown game's tokens as real bodies, judges the game from where they settle and releases them when the
game changes or ends; the old physical chess table is retired (done), and the single-purpose game displays retire as
the owner migrates them. Everything is modular: rules, physical reading, geometry, the holodeck pool and the station
shell, each usable alone, each named for what it does.

- [high] Physical cards on the holodeck. The station's 52 cards are a holodeck pool (patience-station.puck
  `patienceStationPool`, materialized while a patience game is shown and released otherwise), but they are still
  kinematic `cardSlab` bodies posed exactly into the slot graph, and a move is the door over the piles. The next step
  makes them rigid card bodies that stack, are picked up, flipped, set down and knocked, read through the same tabletop
  primitive: each settled card's slot read from the `patienceSlots` graph and its face from its attitude (a card-sized
  `fromCreation` collider and a `cellOf` over a graph topology, which today resolves only a `Grid`), a reading that
  differs from the piles turned into the door's own move request (`klondikeAction 2`, `freecellAction 2`), and a refused
  move put back as chess puts back an illegal arrangement. Its checks: a dealt pile stacks and rests (the settled reading
  equals the piles), a legal physical move is accepted, an illegal one is refused and put back, under `--reproduce`.
- [high] The debug world's cards stand always (`patienceStationCards(holodeck: false)` in
  worlds/debug/game-station-deck.puck): its bodies below the deck are numbered from it (go-tests, alchemy-tests and
  the other tables' literal body indices, the companion, fuzzer and traversal lets in shapes.puck), so a pool deck would
  renumber them. Moving those readers onto placement keys lets the debug world's deck be a pool too.
- [medium] A scoped replay exhibit. The debug world's chess table carried the live example of a scoped replay (its idle
  demonstration, `replay.scope chess-demo`, and the sweep's `chess-scope` signal), retired with the table. A replay
  scope over holodeck bodies needs a continuation boundary that carries a count-driven inhabitant's admission and
  release; until then an exhibit stands on fixed-count bodies elsewhere in the debug world.
- [medium] The computer's reply lands by a pose and a short drop (chess-station.puck's `chess-station-<id>-place`); a
  carried move along an arc (`timedMove`'s `toward` and `arc`) for a rigid piece would show the move travelling.
- [low] Every piece shares one box collider (`chessStationPiece`); a collider per kind (`fromCreation` over each piece
  prototype, at most 16 volumes) would let a king topple as a king does, and a queened pawn would need its kit chosen by
  its code.

- [medium] What the rules sheet still charges past what the evaluator runs. Admission holds the realistic tick, and a
  tick that runs over spreads ([analysis](../reference/state/analysis.md#the-realistic-tick)), so none of these refuses
  a world; each makes the realistic tick, the sheet's one-change-per-line total and the firing allowance read more than
  play spends:
  - The stations' press lines whose Level gate is a one-tick press edge another rule writes (`patience-pick`,
    `patience-step`, `chess-station-step-*`, `chess-station-cancel-*`): the evaluator fires each once per press, since
    the writer (`game-station-near`) runs again and clears the edge, but the sheet cannot see the edge clear. An edge
    read from the input events (`inputTick(seat, channel, Press, 0) == $tick`) in `worlds/standard/game-station.puck`,
    or a proof that a cell is a one-tick pulse, would show it.
  - Sweeps bounded by `maxFirings` (the four `chess-ai-relocate-*` lines, `chess-station-hover-*`, `chess-ai-request`
    and `chess-input-move`) open a station's 32 pieces against a cap of one, so the sheet charges every binding a check.
    A proof that at most one binding's gate holds (the pieces' cells are distinct) would price them at the bindings one
    change opens.
  - The realistic tick's change share is the dearest single line's answer, not a cascade: a change that wakes several
    lines in one pass is priced as its dearest line, and the rest spreads at run time.
  - The debug world adds Go (about 6 ms on the RTX 2060), the quest share (`lanternTrail-share`, a firing at each of
    twelve recipients) and the granary's influence lines, which read moving facts. Go's board transforms run on the
    board's value planes and its scoring is one `Reach` firing; what remains is per-stone sweeps (`go-sync-mark`,
    `go-sync-keep`, `go-read-stones`, each priced at 361 bindings), the group and liberty floods of the play doors,
    report and evaluate lines (`board(boundary, …)`, `clearEnclosed`, each bounded by a visit of every cell), and the
    rule folds over whole boards (`count(goOwner, c -> c == 1)`, `max(goPointIndex, where: goDiff, …)`), which read
    every cell where the board's planes would answer a range count in six words.
- [low] A rule sweeping per-seat private piles is refused at compile: `RuleCompiler.RequireTransformControlAudience`
  pairs every candidate a live end can select with every other read, so `transfer(from: hand[$each], to: …)` over a
  family whose members each admit only their own seat reads seat 1's hand into seat 2's audience on paper, though a
  firing reads only its own binding's member (`ArenaTransforms`' disclosure walk, `ArenaTransformBinding.Each`).
  Conservative, so nothing leaks, but per-seat hidden hands as one rule over a family (poker, shedding at several
  tables) wait on it. The fix judges a member read by the binding's own key against the same binding's members only.
- [medium] Card bodies cost every body sweep: each station's deck is 54 bodies, and rules sweeping `$bodies` price
  per body (`fall-recovery` sweeps a region under the valley instead). A holodeck deck stands only while a patience game
  is shown, which bounds it; the debug world's deck stands always (above).
- [medium] A search judge that pulls in a clock-reading rule restarts every tick and never lands (the retired debug
  chess table's demo rules did, until they were gated `search(ply) == 0`). `world.search` shows
  `lastRestart=clock`, but nothing warns at compile time; `WorldSearch` `JudgeRules` should name the rule.
- [medium] The computer's search runs on the tick thread, bounded per step and only while `aiEnabled` (its side's turn,
  the game shown). Running it off the tick, over a copy of the job's rows, keeps a step from ever landing in a frame.
- [low] A `rules "" when … { }` group drops a template call in its body without a word (the chess templates vanished
  when wrapped); it should refuse what it cannot carry.
- [low] A library function shadows a polymorphic arm of the same name: `star(item: any())` in a pattern called the
  standard's `star` sky function once a world imported skies; the patience games now spell their patterns with the
  `pattern` statement.
- [low] A grid of more than `TopologyCompilation.MaxCells` cells reached the arena layout as "the section does not
  declare" the topology; the validator should name the cell ceiling.
- [medium] The standard's deck departs from the true-size ruling:
  `cards.puck` authors a card 1.76 wide and the table's look scales it
  (`cardScale`), so the card bakes at the resolution of a 1.76 m object and
  draws at 10.6 cm. Author the deck at its real millimetres;
  `puck mesh audit --prototype card-h-k --cpu` shows the triangle count fall.
- Spider as the same table's game switch (`solitaire.puck`): it lays its piles
  on the `kSlots` graph after FreeCell's and answers the seat through its own
  mailbox. 104 cards need 52 more bodies and a 60-cell-wide grid for ten
  columns; a body wears one face for good, so it is the four-suit game; the
  rules are ten columns of same-suit run moves, ten stock deals and a
  completed pile. It takes what the work budget leaves after the chess search.
- Poker: seats, computer players and the hand judge. Its hidden hands read
  right only through per-seat sessions.
- Prior art still quarantined, which
  [the port](#port-the-experimental-worlds-missing-features) inventories:
  `experimental/src/Puck.World/Assets/worlds/games/` holds Spider, poker with
  a hand-strength judge, backgammon, dominoes, mancala, hidden ranks and word
  spy, and `experimental/tests/Puck.World.Games.Tests` holds laws as prior art
  for `test` blocks.
- The [disclosure plan](disclosure.md#the-build-order)'s four fixture games
  stand at their own tables (`debug.go auction`, `shedding`, `deduction`,
  `skirmish`). Owed: the windowed look, the shedding racks' card orientation,
  and physical units on the skirmish board, which needs a body or a `respond`
  placement per cell. The language walls they hit are
  [S11's G17](state-and-language.md#s11--ergonomic-is-optimal).
- [high, a server specialist's step] Per-seat table sessions
  ([the tables](../decisions/worlds-and-federation.md#the-tables)). A screen in
  a player's room observes a nested destination as the room's authority into
  the room's mirror (`WorldServer.TryObserveAsSession`), so a seat's cards
  either pass through the room host's process or never reach the seat. A
  seat's own authority opens a session with the table, the table delivers the
  seat's private view to the seat's client, and the room's screen observes the
  public tier. Done when the room host's mirror holds no cell of any seat's
  hand while each seat's client renders its own. Needs
  [a network peer into a spawned place](#transfers-federation-and-server).
- Tables with stakes: the vouched table role, stakes reserved at the
  settlement door with the dealer named in the reservation, per-participant
  commitments on draw sites (a draw's seed folds only the document seed, the
  instance identity and the site descriptor today), and the transcript
  policy. Needs per-seat sessions and
  [settlement](#settlement-trust-roles-and-revocation). The stake rows serve
  every product row, so the owner's deferred casino call waits on nothing
  here.
- The rules' work-budget cost is the table's price (`world.budget` against the
  tick's rule budget): a transfer between named piles costs a
  few thousand units where one between piles a live zone table picks costs
  about 140,000, so every deal, gather and move is a rule pinned on its
  literal piles, and the table reads one pile a tick (`kSync.scan`).
- The cards are posed bodies, not rigid ones: the rules' door judges each
  request over the piles and the table follows. A hand lifting a card with
  `body.carry` would be a second input path beside the cursor.

### Debug tools

Owner: debug-world tools lane (specialist) · medium · Next: the windowed
checks and the developer exhibits; the diagnostics (findings, pins, goto,
annotate, the `probes` and `exposure` views) are
[editor E6's](editor.md#open-items).

- [medium, D2 live probe] Loading a saved debug-world snapshot through
  `world.load` exceeds the 16 MiB cap `WorldFrameCodec.MaxPayloadBytes` sets
  for a `Rebuild` submission: the camera probe's
  canonical payload was 21,832,203 bytes and was refused before submission.
  Make whole-world replacement scale through the existing content-addressed
  document transport; do not raise an arbitrary cap or exempt local callers.
  Direct boot of the same snapshot does not use the rebuild envelope.
- Restore and inspect the remaining developer exhibits: the rate range, the
  traversal course's geometry and the kinematics scope. Clean bot verdicts do
  not show that they look or measure correctly.
- The scene diagnostics' [windowed checks](../reference/commands.md#scene-diagnostics):
  the deliberate mismatch, hovering and grounded-on-air scenarios. Retained
  dynamic supports, field-provider support witnesses and interpolated body and
  render pose pairing remain unknown coverage.
- [low] A pick on a screen's face names `screen=<index>` and no placement, a
  derived face does not name the placement it belongs to
  (`WorldStaticSceneEmit` registers no pick target for either), and a pick on
  segments no instance owns names nothing.
- [low] `view.override camera swallow-portrait` echoed success but left the
  seat's camera on screen. Find why a named world camera row does not replace
  the view.
- Emitters at night: what still lights nothing, beside the emitter faces each
  copy carries (`SdfWorldResidency`'s `CollectEmitterFaces`) and the emitting
  patches the volume samples (`SdfMeshIrradianceScene.Emitters`):
  - The volume reads no paint: a hit reflects, and an emitting patch emits, its
    material's base colour, so a painted emissive that is no emitter face lights
    the volume in its base colour. Paints need a CPU evaluator beside
    `shade/shade-paints.hlsli` before the relight can read them in step.
  - A lane-driven emissive (`emissiveLane`, the fibre fir) emits nothing into
    the volume, as the views shade a static one dark; a world lane
    (`SdfFrame.WorldLanes`) could drive it once a lane's motion stops moving the
    local lighting key every frame.
  - A material that first turns emissive after a scene is built gathers no
    patch until the next scene build (`SdfMeshIrradianceScene.Build`'s
    `emits`).
  - An emitter face on a body or an animated placement still declares none
    (`CreationStampEmitter`'s `StampEmitterFace`, `WorldCreationInstances`'
    `PoolShapeFrame`): its paints ride its slot's frame, which the screens'
    emission pass does not read.
  - Screens and emitter faces light receivers through the screen-light walk
    alone; their bounce off the walls waits on the illumination plan's area
    emitters in the relight ([step 6](illumination.md#the-build-order)).
- The GPU looks owed at the gallery (the warps II row, the hall's light
  switches) and the `puck mesh audit` gaps are the
  [rendering plan](rendering.md)'s.

### Instrument and dance play

Owner: one feature lead lane, which holds every lane of
[the plan](instrument-play.md) to its stage's checks · high (an owner-requested
feature) · Next: the plan's first wave, all at once: the research round, the
concept pack, the engine-gap lanes (pose clips, the timed turn, the beat index
and calibration, delivered cues, haptics) and the standard package's judge.

- The feature is accepted only by the end-to-end capture series of
  [stage 6](instrument-play.md#stages-and-acceptance) against the owner's
  words and the concept pack, never by its lanes' separate evidence.
- Its engine gaps are lanes of its first wave and are named in the packets
  that own their areas: [the Moth's motion](#dual-stick-play-and-the-moths-motion),
  [input channels](#input-channels) and [media and capture](#media-and-capture).
- Its last stage, a crowd of performers at the frame bar, waits on
  [virtual geometry](virtual-geometry.md#d2-bounds-for-skinned-and-multi-slot-draws)'s
  bounds for many-part bodies and on the benchmark's remote route.
- The rig's caps on swings, slides, drivers and effectors are removed
  ([the caps](instrument-play/pose-clips.md#9-the-caps-come-off)), and a
  world's own creations pay a counted cost (`sdf.creations.terms.evaluated`,
  `sdf.creations.effectors.solves`). A look that arrives with a
  visiting character is work another player's client must do, and nothing
  budgets its terms, effectors and transform slots. Admitting a visiting
  look's rig waits on that budget, which the plan that admits visiting looks
  owns.
- Decided (the lead's call): the bard takes the standard's squeeze of both
  triggers in the debug world, and the debug tooling's Go and Tour pages
  (`worlds/debug/controls.puck`) move off it, since the bard is the feature
  and the pages are tooling. A small authored-controls lane.
- [medium] The art pack's chase view shows the torso and the left upper arm
  hiding the instrument's vent lights at four metres. The stage that builds
  the instrument places or lights the deck so a chase camera reads it, checked
  with the built rig.
- [low · unconfirmed] In `puck test` a press scheduled in tick T landed in the
  judge's interval T+2. Find whether the harness or the ingress adds the
  tick before the judge's windows are tuned.
- It is the first of the [play expressions](play-expressions.md). The other
  two the owner named, play by solving and play by calculating, are open
  explorations: that page holds
  [the ideation round's synthesis](play-expressions.md#the-synthesis), and
  nothing is built for them until the owner answers
  [its four questions](play-expressions.md#the-questions-the-owner-chooses).
  The synthesis asks the pose-clip and delivered-cue designs to be written
  for the whole family
  ([what the bard's first wave should take](play-expressions.md#what-the-bards-first-wave-should-take-from-this)).

### Dual-stick play and the Moth's motion

Owner: play-feel lane, with the owner's feel sittings · ordinary · Next: the
reversal brake, then a sitting.

- [high] Engine gaps [instrument and dance play](instrument-play.md#the-engine-gaps)
  names, each with a lane in that plan's first wave and ahead of further rig
  or move authoring: a creation's poses do not blend and a driver's weight
  cannot be limited to some shapes (`FrameDocument`, `CreationDriverDocument`);
  an effector cannot aim at a point on its own creation
  (`CreationEffectorTargetDocument`); no driver reads the seat's input, so a
  press reaches the rig a tick late; and no motion operation turns a body
  through an angle or moves it along an eased path over a duration
  (`BodyMotionOp`, `WorldEffect.PlanarImpulse`).
  [Pose clips, body parts and reach](instrument-play/pose-clips.md) designs
  the first three, and its steps are the build lane's order; steps 1 to 8 (the
  compiled rig, its reads, the caps, parts as sets, adding clips, masks and
  replacing, reach and influence, and the guess) are built, so step 9, the
  Moth's hand, is next. Step 8's guess is a pose layer the guessing seat's own
  view alone reads; its windowed reading (the press drawn early in that view and
  in no other view, camera screen or session window) waits on the lead's batch.

- [medium] A camera program whose subject is a placement frames that
  placement where it rests: the rig compiler resolves it through the
  document-only branch of the anchor resolver (`WorldCameraRigCompiler`,
  `WorldAnchorPoses.TryRestPlacement`), where a light or a speaker on the same
  placement reads the drawn pose (`WorldAnchorPoses.TryResolve`). An animated
  or inhabited subject is framed off its mark. Resolve the subject each frame
  through the same call.
- [medium] `WorldBody.RideAttachedSupport`
  (`src/Puck.World.Server/WorldBody.Contacts.cs`) only applies linear
  translation from `WorldColliderSet.TryRideDisplacement` onto grounded riders
  and never carries a rotating support's delta yaw onto the rider's facing or
  orientation. Turning on `moth.turntable` in `worlds/debug/labs/moth.puck`
  spins the disc under the Moth's boots while she stays frozen facing `-Z`
  at the disc's center.
- [low] From the reach lane's report: a part read of a body that arrives
  before its first pack answers from the origin (`LatchedShapePose`), and an
  effector's ease keeps its registration awake only through its restless
  slots, a coupling nothing states.
- A reversal should brake faster than it accelerates: `ShapeWholeVelocityRow`
  converges at the engage rate whenever the stick is deflected, so a full
  reversal at 40 m/s² takes 8 ticks at 5 m/s.
- [medium] Finish the controls visual checks in a windowed batch: the
  extraction comparison beside the zoom and reset, the dash lean and thruster
  flare, both bar layouts and the compact and full stills, the same on
  Vulkan, standing and walking frame time, and a patrol of the stage.
- The Moth's directional motion is authored rig data
  ([how the moth moves](../../.claude/skills/sdf-authoring/references/rig.md#how-the-moth-moves)).
  Open on it: starts and stops blend over the driver weights and the replant
  settle, and a stride that stops mid-swing eases to rest rather than
  finishing the step; a run's stance is shorter than the plant weight's ease,
  so a planted foot is neither fully on its latch nor level and the boot
  lifts late in stance; walking backward, her legs cross behind each other.
  Her hip, trail, lean and stride values are first readings for the owner's
  sitting.
- Keep the run channel held through the motion scenarios' steady-run
  captures: `body.press run 1 4` is capped by the default Drive grant to two
  seconds, so `run-steady` and `pilot-run-steady` sample the return to
  walking. Re-press within the budget or grant the session the duration.
- The camera: tune per-form eye and close-target points; the tight-space
  course's three-up `camera-compare` layout and a live mode toggle on the
  Debug page remain to author (`camera-course.puck`).
- A rate-limited facing op in place of `SnapYawToPlanarIntent`'s instant
  heading is wanted only if a movement-facing or pointer-steer scheme returns.
- [low] A timed impulse integrates only inside
  `IntegratePlanarAndVerticalVelocity` and `IntegrateScratchVelocity`, so on a
  body whose motion program has neither op a `planarImpulse` waits and fires
  when the body next runs an integrating program. Drain or refuse the overlay
  there.
- [low] `dashPose`, `airPose`, `airWings` and `bootBoost` are each one cell
  keyed `"0"`, so only body 0's dash drives the lean and flare. Key them per
  body together.
- [low] A requested boom distance replaces the orbit op's distance outright
  (`SdfCameraProgram`'s `Evaluate`), and `WorldSeatViewState.AuthoredDistance`
  reads the first orbit op's literal, so a scalar-bound orbit distance stops
  responding after the first scroll.

### Input channels

Owner: input lane · ordinary · Next: the chat exhibit, the press's follow-ups
and live hardware. The [input channel decision](../decisions/input-channels.md) owns
the model.

- [high] Touch on real hardware is unrun. The owner's touchscreen monitor
  (`WM_POINTER` touch, through `world.view.touch` first and then a real finger
  on a debug-world Simulation screen) is the first run; the Steam Deck's panel
  (Wayland `wl_touch` under Gamescope) and an X11 touchscreen (XInput 2.2) have
  never met the backends in `WaylandNativeWindow` and `XcbNativeWindow.Touch`.
- [medium] A session screen (a screen showing another world) forwards its seat's
  pointer ray into that world (`WorldInstanceHost.TryMapForward`), but not its
  contacts, so a `$contacts:` rule in the shown world sees no finger. Forward each
  contact's ray through the portal face as the pointer ray is forwarded, and carry
  them in the destination's batch (`WorldPortalInputProducer`).
- [medium] A passthrough pane (`WorldSourcePassthrough`) forwards no touch to its
  captured window: `SourcePassthroughRouter` delivers keys and pointer events only.
  Deliver a contact as the window's own touch input (`InjectTouchInput` or a
  synthetic pointer) at the client point `SourcePassthrough.ToClient` maps.
- [low] A contact event reaches the authority on the tick that takes the seat's
  submission, in order but without a sub-tick offset; only its binding source
  (`touch.contact<n>`) carries sub-tick time. Stamp each contact with the offset
  its capture tick quantizes to, as `WorldSeatInput.Stamp` does for a bound source.
- [low] A rule that reads `$inputEvents` runs on idle ticks too, at a cost
  nobody has counted, and a rule cannot read every press of a channel in a
  step in one expression: the rhythm judge wanted an
  `inputChannel(owner, each)` read. Count the idle cost first.
- [medium] Authored seat-mode possession applies only to local seats.
  `WorldInputRuntime.TrySetPossession` checks the local seat identity before
  resolving its assigned placement. Federated peer and session input owners
  need assignments resolved through their admitted identity and route, with
  the same authority checks.


- [medium] A seat's intent depends on presentation frames when its view is
  `auto`: automatic first person (`WorldCameraViewTransition.Advance`, from the
  chase clearance probe in `WorldSeatViewState.Clear`) advances per presented
  frame, and `FirstPersonLook` decides whether `WorldClient.ComposeSteer`
  writes the body's facing from the camera and whether the follow camera runs
  (`AdvanceSeatView`). A tight space can therefore change the input a windowed
  seat submits against a headless one, and with the frame rate. An explicit
  `player.camera.view first|third` is frame-independent. Advance the view's
  input-relevant decision on the fixed tick, as stick look already is, and
  leave the boom's easing to the frame.
- [medium] Free Cam has no entry handoff: the camera body rests where it was left
  (`worlds/standard/free-camera.puck`'s `rest`, 40 m over the debug stage at first),
  because a rule's `pose` effect takes a literal position and nothing copies the
  seat's eye to the camera body on entry. Add a pose-from-body effect or let the
  camera application start the body at the perceiving pose. The play wheel's four
  rings are full (`debugRings`), so Free Cam is F9 only; a pad control needs a
  ring or a page entry.
- [medium] Cartridge rumble is unwired: `WorldHapticDirector` now drives
  `IGamepadOutput.Rumble` from authored `haptics` rows (with
  `worlds/standard/instrument.puck`'s beat pulse as the first authored consumer;
  [instrument and dance play](instrument-play.md#sound)), while cartridge
  rumble (`IFeedbackMachine.MotorLevel`) still has no consumer outside
  `Puck.Machines`. Wire a machine's motor to the engaged seat's pad.
- The in-world computer runs programs (the owner's direction): the desktop
  share is one and a typing tutor another, switched on the computer itself
  with the screen showing which is live. The tutor is world-native: lessons
  from the home row to sentences, per-character feedback, words per minute,
  per-key accuracy and a run timer, judged from input history so a replay
  reproduces every keystroke. The in-world keyboard follows the real one by
  scan code, keys sinking on press and the next expected key glowing. Order:
  the keyboard's press animation, the tutor, program switching, then lighting
  a real RGB keyboard's keys on the device-output path.
- The press ([design](../game/press.md), `worlds/debug/press.puck`) is the first
  typing place, and what it does not do yet is listed there: the stick does
  not fill with set words, and one seat plays. The lamp loop
  (`LampLegendDriver`) has not been run against a lamp array.
- Text paints ([surface text](../rendering/sdf/reference/text-and-glyphs.md#surface-text))
  are the world's, not a body's: a template takes no `$body` placeholder, so a
  nameplate over each body cannot be one paint. A world shown through a screen
  or a portal draws none of its text paints (`WorldSessionSceneEmitter`
  supplies no `SurfaceTexts`, as it emits no creation text run). The slots are
  a fixed band of the decal buffer (`SdfSurfaceTextLayout.MaxTexts`).
- Chat typed in the world: a HUD prompt that enters a text-focus mode and
  submits through `chat.whisper` and `chat.log` (`ChatCommandModule`). The
  standard's terminal console (`worlds/standard/contexts/terminal-console.puck`)
  is the input pattern: a `Text` channel a family offers while a cell is open,
  and a line built in a `Text` cell.
- [medium] A rule sweeps one owner's input events (`forEach: inputEvents(<seat>)`
  takes a compile-time seat), so the terminal console unrolls a rule per local
  seat and a visitor's body at a terminal cannot type into it. Let one rule
  sweep every player's step events (each event bound with its owner), as
  `$players` sweeps their bodies.
- [low] The terminal console closes only on the backtick: Escape opens the
  menu ([play decisions](../decisions/play.md#the-game)), which the console's
  controls do not offer. Decide whether Escape should also close an open console
  in one press.
- Cross-check the Triton's reports against several independent sources (SDL
  is one second opinion, never the specification), then rewrite the input
  reference's Triton section to cite them:
  [iczero/steam-controller-stuff](https://github.com/iczero/steam-controller-stuff),
  [CouchTurtle/sc2-research](https://github.com/CouchTurtle/sc2-research),
  [anderstvoss/virtualgamepad#159](https://github.com/anderstvoss/virtualgamepad/issues/159),
  [mwdmwd/sc26re](https://github.com/mwdmwd/sc26re),
  [ded811/CounterPuck](https://github.com/ded811/CounterPuck),
  [jahrekza/steam-controller-plasma-widget](https://github.com/jahrekza/steam-controller-plasma-widget),
  the Linux `hid-steam` controller patches and SDL. Decide report 0x7b from
  their agreement and a live capture on the owner's receiver, and check
  whether 0x79 (wireless events) reaches the parser.
- Hardware runs owed ([device input](../reference/input.md#limits-and-hardware-evidence)):
  the Triton receiver's live streaming roster; the DualSense and Switch Pro
  over Bluetooth, the DualSense Edge, one DualSense on USB and Bluetooth at
  once, the classic Steam Controller; the Triton's reports `0x45` and `0x47`,
  pairing events, its wired, Bluetooth and Nereid transports, trackpad
  haptics and the firmware watchdog setting; the Switch Pro's HD rumble at
  other carriers and its Home LED patterns; an Xbox pad with a headset.
- The engaged screens on the GPU
  ([engagement](../../.claude/skills/puck-world/references/engagement.md#the-framed-screen--the-camera-frames-the-engaged-screens-picture-as-an-emulator-shows-it)):
  the framed screen at whole pixels through a wide, a tall and a maximized
  window, on both bricks, with the matte cutting at the ease's settle and a
  `views.graphs` post pass not faded by the screen fidelity; the desktop with
  a pad ([desktop](../../worlds/debug/desktop.md#with-a-pad)), where it is
  unproven whether a pad reads while another window is in front. The engine
  has no on-screen keyboard, and the `engagement` context family is published
  only by the windowed simulation.
- [low] The input decision says a tape reports names from its captured
  definition, while the input skill's references say a segment's raw bank is
  never labelled. Reconcile the decision with what the tape can name.

### Machines as authored logic

Owner: machines lane (gaming-bricks, puck-world, the job-system owner for
scheduling) · ordinary · Next: measure a brick fleet inside a running World,
then design step-until-change wiring and its pricing. The owner's question: an
author uses many hosted brick machines as programmable logic, as builders use
redstone; the circuit is the author's, and the engine supplies scheduling,
wiring, dormancy and cost.

- Measure brick machines inside a running debug World on the lead machine and
  the Steam Deck, at full speed and as mostly-dormant circuits, reading the
  World's frame and tick beside the fleet's throughput
  (`MachineFleetStepper`'s bare benchmark assumed the whole CPU).
- Price machine work in `world.budget`: confirm whether stepped machine cycles
  reach it, and attribute a circuit's cycles to what the author placed.
- Step until change: a quiescence-driven step with a bounded cycle budget per
  tick, on the existing snapshot, restore, fork and simulate-on-demand
  dormancy.
- Wiring: one machine's output to another's input as authored data
  (`LinkSession` already connects bricks), deterministic within the tick,
  with a cycle order under which serial and parallel agree.
- Scheduling: independent machines in parallel through the job system, off
  the frame thread.
- [medium] A machine's screen judders when a frame spans several ticks. On
  the RTX 2060 at about 7 FPS, with three ticks to a presented frame, a
  deck's ball advanced vertically only on every other presented frame while
  it advanced horizontally on each. Every deck kept real time, so this is in
  how a frame picks among the native frames queued since the last one
  (`MachineVideoSourceUpload`). Read it again once the frame holds its bar,
  since a frame per tick may hide it.
- [low] A running machine that has produced no frame yet still refuses its
  readers (`MachineVideoSourceUpload`), where an absent machine no longer
  does.
- [low] The Humble Gaming Deck: the bus and the PPU still read through the
  board where the bank windows now allow a direct table read
  ([its plan](humble-gaming-deck.md)), and MMC1's large-ROM PRG remap has no
  fixture that exercises it.

### Lock-on and marks

Owner: play lane · ordinary · Next: the marker drawn in the world. Lock-on
(`worlds/standard/lockon.puck`) and marks (`worlds/standard/marks.puck`) are
built and wired into the debug world (`worlds/debug/targeting.puck`).

- [high] A mark is drawn in the world only by the companion flying to it. The
  standard wants an authored marker at each mark and ping (a wisp or pin
  creation posed at the mark): a placement per seat whose `shift` facet
  (`WorldPlacementShift`) reads `pingX`/`pingY`/`pingZ`, as the time field's
  shell reads its centre (`worlds/standard/time-field.puck`'s `timeFieldShells`).
- [high] The group a mark is shared with is an authored list of seats
  (`playerMarks(members)`), turned into reader tokens. Group membership
  (`WorldGroup`) does not reach a row's `visibility` readers, so a party formed
  at run time cannot widen them; a `group:<id>` reader or a rule that writes a
  `readersFrom` row from membership closes it.
- [medium] Edges over a moving input (`lock-press`, `ping-press`, `mark-press`)
  are priced as every binding firing every tick, so the debug world's sheet
  sits within about sixteen thousand units of the unit ceiling the time budget replaced.
  A sweep of the step's input events (`inputEvents(…)`) binds only presses.
- [medium] `marks-<s>` reads its seat's character records every tick
  (`$record:` is unversioned); an identity record revision the rule host
  versions would let it rest.
- [low] The gallery's lab wing has no portal yet; lock-on and marks have no lab
  of their own (`worlds/debug/labs/`).

### Time dilation fields

Owner: play lane. The standard field slows puzzle timers and body motion in
the gallery. See [body-local time](../reference/physics.md#a-bodys-local-clock)
and [the field rulings](../decisions/play.md#time-dilation-fields).

- [high] Give an emulated machine an authored rate on its host tick budget.
  The field can then slow a cabinet while exempting the machine its caster operates.
- [medium] The field's shell is a glass sphere under the time film with no form
  band: its placement is a riding copy (`WorldRigidAssets.PackRiding`), which has
  a dynamic slot a band could take, but no play begins on a placement's arrival.
  A play keyed by the shell's shift moving off its park (like the net's parting
  plays, `WorldNetPresentation.StepPartings`) would sweep motes onto it as it
  forms and off it as it lapses.
- [low] A field cast at a cabinet reaches every target within 3.5 m of where it is
  cast; two cabinets never stand that close today, so one field holds one.

### Panes: split screens the player drives

Owner: specialist lane (puck-world views, rendering graphs, input) · ordinary ·
Next: a machine-screen source for a pane. The owner's direction: the Moth in
one pane, the desktop in another, the HGD in a third and another camera angle
in a fourth.

- A machine's screen as a pane source: machines render as
  `source$machine$<id>` graph nodes, but a `views.graphs` row can name only
  `source.capture`, `source.passthrough` and `source.qr`. Add the package,
  finding the existing machine-screen producer first.
- Switching layouts as a player: a binding or controller-bar action, beside
  the `view.override layout` verb.
- Pane focus. Decide (the lead's call): focus is simulation state, one pane at
  a time, moved by a binding or a click, so each input stream has one
  destination and the in-world computer's program switching reuses it.
- Arranging panes at runtime beyond the authored layouts: decide once focus
  and switching land.

### Learn panel

Owner: specialist lane (sdf-authoring, rendering, puck-world) · ordinary ·
Next: a tap on a term inside the typeset formula
([the learn panel](../authoring/learn-panel.md)).

- A tap on a term inside the typeset formula itself: pointer regions are
  document data and the layout is the presentation's, so terms are tapped on
  their rows. A presentation-side hit of a math text's glyph placements,
  published as a pointer region the authority can read, closes it.
- The scroll is world state, so it steps at the simulation rate; a presented
  value that eases between ticks (as a turn facet's angle does) would make a
  flick read smooth at the display's rate.
- The authority does not know a math text's laid-out height, so a drag scrolls
  by an authored estimate of the overflow (`learnStepsSpan`): the ends are
  always reachable, but the steps follow the finger only near enough.
- A picture beside the sentence: the exhibit on the turntable stands for it
  today; a diagram (a slice of the field, `world.slice`'s bands) would teach
  more.

### Screens on curved and general SDF surfaces

Owner: specialist lane (rendering, sdf-authoring, puck-world) · ordinary ·
Next: one projection end to end, the sphere the owner asked for, then
cylindrical.

- Today a screen is a flat slab (`ScreenSlab`, `WorldScreenMappings.Normalized`).
  Decide (the lead's call): a screen on a shape is an authored projection
  frame evaluated on the renderer's exact hit, with the same projection in
  fixed point for pointer input, so a click on a globe lands on the same
  picture point live and in replay; a UV atlas from the bake only if a shown
  shape defeats projection.
- Projection kinds beside the planar one: spherical, cylindrical and, on the
  owner's call, cube.

### In-world editing

Owner: specialist lane (puck-world, build and hot reload, input) · ordinary ·
Next: after edit to running's invalidation contract, pane focus and the
in-world computer's programs. The owner's direction: edit on an in-world
screen and see the change hot reload.

- Record the code revision in replay tapes and checkpoints
  (`Puck.Abstractions.CodeRevision`); a replay or restore across a revision
  refuses with the reason.
- A rude edit resumes rather than reboots: checkpoint the World, rebuild,
  boot, restore, so the player lands where they were.
- An editor program on the in-world computer, talking to a language server:
  `.puck` first (`puck lsp` exists), then C# through a Roslyn language server,
  showing the outcome on its screen. `.puck` edits are data, replayable and
  need no compiler.
- Development only: editing C# runs arbitrary code, so it needs the SDK and an
  explicit grant to the owner's seat; published builds do not hot reload.
- A seat that edits the world's own document is its operator:
  [decision 3a of the disclosure plan](disclosure.md#3a-a-declaration-is-judged-inside-a-scope-its-declarer-reads-whole)
  designs that as an `Operate` grant the world gives, in place of the console's
  principal kind.
- The owner's direction for the gallery's display stations: a player molds
  their own shape on a display with basic operations. A display's selection
  names an exhibit by its catalog index; an operation is a cell beside it keyed
  by the display (a scale, a second exhibit to blend or subtract and its
  amount), read by a creation of the display's own that its turntable shows
  through one more response entry, and the console gains a reach for each
  operation ([the gallery's displays](../../worlds/debug/gallery.md#molding-a-shape-later)).

### Media and capture

Owner: media lane · ordinary · Next: shrink the glow readback.

- [medium] The desktop capture feed's glow readback still box-scales the whole
  source on the platform's callback thread (`Win32GraphicsCaptureDevice.ScaleMapped`),
  once every `NativeImageGpuCaptureTargets.CpuReadbackDivisor` ticks, to produce
  frames `WorldImageLight.Average` then samples one pixel in sixteen of. Read
  the average on the GPU, or sample the mapped pixels in place, and the
  scaler serves only the CPU route. That route is a Vulkan host's HDR display
  and a render device that refuses the shared targets; the HDR conversion on
  Vulkan waits on its external-image layout being proven.
- [medium] `CaptureSink` is constructed nowhere in `src`: an unreached capture
  capability to wire, not delete (AGENTS.md).
- [medium] The score is the listener's alone, and the authority keeps only
  the clock. Two gaps follow, reported by the lane that made it so and not
  yet reproduced: a listener that joins late is not primed with the score's
  state, so its music starts from the top; and a layer's tune joins on its
  authored beat or bar but is not phase-locked to the layers already playing
  (`WorldAudioDirector.PresentDeliveredCues`). At scale every seat of a
  multi-seat client and every late arrival in a town is such a listener.
- [low] A delivered cue, beat or bar boundary defeats a projection's
  `UpdateSeconds` throttle: `WorldProjectionSampler.TryProject` delivers any
  snapshot that carries one, so a score's beat forces a full snapshot on a
  throttled presentation stream. Carry one-shot events across throttled ticks
  (cues queued, boundaries folded with their beat count) and deliver them at
  the stream's cadence, or on a lane of their own.

### Debug world content

Owner: debug-world content lanes, each started by the owner's direction ·
ordinary · Next: the agent harness and embeddings as features, then new
content on the owner's call.

- **The owner's walk-through notes on the gallery:**
  - The time puzzle's button becomes one of level 1's floor tiles, and it sinks into the floor when stepped on. The
    net-opening tile is the one at about (32.0, 4.6, 14.7) in level 1's south gallery, not a separate brass button.
  - The handheld rental kiosk at about (60.1, 4.6, 16.1) on level 1 (`rentals.puck`'s `rental-counter`) is plain and
    badly placed. It moves closer to the stairs and gets some character.
  - T is bound to both the suit switch (`worlds/debug/suit.puck`) and the time-field cast
    (`worlds/standard/time-field.puck`'s `timeFieldControls`), so one press fires both. The cast gets its own key.
- **The gallery's flaw is tabled** (the owner's call, while simpler work comes
  first). No floor in `worlds/debug/gallery/layout.puck` enables the `flaw`
  module, so the tube, its collars, its slab openings and its lights are not
  built; the route
  (`flawRoute`: source at the tree's foot, a floor line down the nave, a
  switchback snaking up the south gallery's ceilings, a weave through the
  canopy, out at level 3's north doorway and back down the tree's walkway) and
  its look stay authored. Picking it up: name `flaw` on a floor, judge it at
  night, and take the owner's direction on the route.

- [medium] **A scaled gallery's inhabitants and stations stand at full size.**
  The building scales with one frame (`worlds/debug/gallery.md`, "One frame"),
  but a body an inhabited placement spawns keeps its own size register, so the
  holodeck's pieces and cards and the lift cars' bodies stay full size in
  `gallery-half.puck` and `gallery-double.puck`, and the standard's game station
  (`worlds/standard/game-station.puck`) places its table, glass, paints and
  boards by world point and yaw with no scale, so the scaled roots leave the
  stations out. The fix: a body an inhabited placement spawns under a scaled
  frame starts its size register at that frame's scale (in
  `WorldPopulation.ActivateInhabitant`, through the register `bodies.scale`
  names), and the station takes a frame (`frame.puck`) in place of `at` and
  `yaw`, its `gameStationPoint` becoming `frameAt`. The same record lists the
  other two gaps: a distribution's spacing under a scaled parent
  (`CreationStampLattice` places offsets unscaled) and an unauthored placement
  policy's scale envelope, derived from rows' own scales rather than their
  composed ones (`WorldPlacementPolicyDefaults.DeriveFrom`).

- [medium] **`debug.go overlook` frames a featureless slab.** The overlook
  spawn (`valley.puck`, id `overlook`) sets the body 6 m in from the sector's
  inner face (`overlookFace - deckReach + 4`) with `yawDegrees` equal to the
  sector's compass bearing (body at yaw 225°, camera yaw -135). The chase
  camera's clearance shortens the boom from 4.2 m to 0.35 m
  (`world.view.camera`: `boom=0.35/4.2 clearance=shortened cutaway=false`,
  eye 0.24 m behind and 1.8 m above the feet), and the near plane sits
  inside the Moth. The frame shows the rim's tops over two flat taupe bands,
  with no body and no deck. Seen on the RTX 2060 (0.1.198, Vulkan, 1920x1080).
  Unconfirmed: whether the bands are the deck's own slab seen from inside the
  body, or the parapet. Find what the clearance probe hits behind the body on
  an open deck, and whether the spawn should face into the caldera as the
  glacier's spawn does. In the same run
  `world.view.pick <x> <y>` answered only `pending` for every point and never
  logged an answer, which needs checking too. Check: the overlook capture
  shows the Moth on the deck with the valley floor below.
- [medium] Text paints, which draw state-bound lettering on a creation's
  surface with no bake, have gaps the press and the chess screens meet
  ([the press](../game/press.md#what-it-does-not-do-yet) lists its own): a
  world shown through a session draws no text paints; a glyph decal maps its
  tight rectangle across the whole cell, so the chess text screens' glyphs
  stretch (`sdfSampleGlyphDecal`); the camera's eye is wrong while a seat is
  being framed onto the bench (`world.view.camera`); and what a text paint
  costs the views pass is unmeasured. Two limits are built in: a text is the
  world's, not a body's, so its template reads no `$body` and every copy of a
  creation shows the same words; and a world draws at most
  `SdfSurfaceTextLayout.MaxTexts` texts of `SdfSurfaceTextLayout.MaxGlyphs`
  glyphs each. At scale a town's signs and name plates are text paints, one
  per copy and far more than that table, so the per-body template, a table
  sized by what is drawn and the session gap come first.
- [medium] The agent harness and embeddings are unexercised by the debug
  world. Build them as features that load the systems as real use does: a
  lobby guide run by `Puck.World.AgentHarness` that walks visitors to places;
  a "where is something" question answered by ranking places by embedding
  similarity (descriptions locked with `puck embed`, the visitor's text
  embedded outside the tick); and an agent playtest participant that tours the
  world and reports what it cannot reach or read. The wiring runs on the
  `puck-fixture` generator and a stub chat client.
- [medium] The streaming campaign's scale workloads and walk
  ([the seam walk](streaming-and-memory.md#the-seam-walk)): a hub of large
  worlds and a crowd of distinct looks; the walk's three crossings are the
  debug world's `seams` route.
- [medium] The lift (`worlds/debug/gallery/gallery.puck`), the owner's example of polish
  as engine systems doing real work, on the owner's go: its displays as one
  emulated machine running an authored cartridge, mirrored to every panel and
  driven by the lift's state cells, after confirming a generic
  world-to-machine channel (the emulated link port is a candidate); its ride
  as an authored motion profile with easing and a settle. Today the panels
  are baked SDF variants swapping material slots.
- Tabletop chairs (`engage.seats`, `WorldTabletopFrame.SeatSide`) leave the
  avatar where it stood: sitting should pose the body at its chair, and a
  chair needs an occupant, which local and remote play at one table, and
  addon seats at the tables, want. The
  granary board deals its pieces in cell order, right to left from its -Z
  chair.
- The faerie: small, abstract and original beside the Moth, its animation
  rich and reactive, dodging a swat through one generic threat input
  (`companion.threat`) a body or the seat's pointer drives today and a
  camera-tracked hand later. The seed-eye build is a first pass.
- Camera as controller (the owner's stretch goal): the faerie flies through a
  portal into a camera world a real camera drives through the probes system.
  A track advanced by the tick would let a recorded track steer state
  deterministically.
- The suit toggle's handheld: only body 0 holds the brick (`pilotHold`
  declares the one key `"0"`), only while standing still, and its glass shell
  reads near white in her hands (a pooled creation's glass may lose its tint).
- A frameless portal, authored and not built
  ([seams](../decisions/worlds-and-federation.md#seams)): a `threshold`
  template in `worlds/standard/`, a box face that draws no frame
  (`WorldFaceApertures`), beside the gallery paintings. No C#.
- An elements-and-combat yard toward MMO action combat
  ([decision](../decisions/engine-design.md#combat-is-world-content-on-generic-queries-fields-and-input)),
  after the job system: spatially scoped pair queries on `WorldInteraction`'s
  `Distance` kind over `FixedSpatialNeighborhood`; action input on the ordered
  events (an eight-slot hotbar, dodge, target lock; audit
  `AddonAbi.MaxChannels` first); the yard itself, `worlds/debug/combat.puck`,
  with a target-and-strike station, an elements station and hazards, the Moth
  casting through her gauntlets; then two clients on one authority with
  speculative local movement replayed on correction. The yard also carries the
  doors station of [portals in play](portals-in-play.md#8-the-debug-world-probe):
  sentries that sight and fire through doors a player places.
- Weather, particles and a climate wing
  ([decision](../decisions/engine-design.md#weather-is-a-regions-composition-of-generic-pieces)),
  after the job system: six sealed glass-walled bays east of the hall (calm,
  rain, snow, sand, ash, embers), each a local region. Named regions are in;
  then, each finished before the next: the annex shell with the calm and rain
  bays (blocker maps, the particle pool, wetness, puddles, runoff); analytic
  particle quads after the opaque resolve with regional media; cover, tracks
  and the snow bay; wind erosion and the sand bay; shared world recipes with
  the ash and embers bays; the combat yard and the hall's window band on
  outdoor weather; all six bays at the frame bar on both backends, then the
  Deck.
- "Puck Beats HGB" (the owner's goal): a generic construct that learns and
  beats arbitrary HGB games on the machine debugger addon. Training runs
  offline, and the learned policy is frozen into an addon that is a pure
  function of its inputs; start with one committed test cartridge.
- The granary board ([granaries.md](../../worlds/debug/granaries.md)): the
  live feed's accounts are all one kind, so every live piece deals one look;
  the pieces are dealt placements, so a seated player cannot pick one up.
- [low] The rate range's lane (`worlds/debug/range.puck`, `laneX`) spawns
  beside the river's centreline and `range-walker-10`'s loop crosses the
  bank; move the lane onto open ground.
- [low] The alchemy recipe book's last lines run behind the brass rail at the
  screen's bottom. Fit the text runs or move the rail.

### Quarantined gates

Owner: the lead, on the owner's call for qualification · dormant · Next: none
until then. While the debug world is the one live world
([decision](../decisions/engine-design.md#one-live-world-while-the-campaign-runs)),
these gates have no live fixture; their fixtures, laws and ledgers sit under
[`experimental/`](../../experimental/README.md), and each becomes a packet
when qualification is called.

- Real-World canaries (`puck canary`): one live canary remains,
  `tests/Puck.World.Canaries/self-update`. When the rest return, the runner's
  listener work finishes: a single companion authority still receives a
  pre-picked UDP port, and the stub-manifest branch still builds
  `Puck.Launcher.Stub` in place.
- Cross-backend parity (`puck parity`), the only automated gate on the shared
  engine contract. The debug world authors no `captures` rows and has no
  contract file. On the call: author its captures and contract, record them
  on the RTX 4070 and point the gate at them, after lighting and body scale
  land; the rendering plan's owed GPU legs wait on it.
- Cross-host determinism (`puck determinism`): every scenario's tick, system
  and document hashes.
- Counted render work (`puck counters`): the floor, Nexus, courtyard and sky
  workloads; the verb's default shadow workload and the seated-avatar workload
  stay live.
- Release qualification's functional canaries and its island and ink-pipeline
  workloads; the live profile runs only the debug world's stability matrix.
- World baselines (`state`, and the tictactoe hashes of `browser-parity`),
  `puck test` verdict worlds, and the laws that booted a quarantined world.
- The dashboard portal's real-engine tests, which return when the live tree
  authors a fragment and a basis.

## Awaiting the owner's review

Ideas discussed with the owner and not yet queued. None starts until the owner
reviews it and says so (the owner's ruling).

- **A portal placed on a moon.** A player puts one portal on the ground and
  its pair on the moon "and totally run with that instead of simply making it
  a set piece". The moon in the sky is the moon one visits
  ([valley and moons](valley-and-moons.md)), so it needs a portal pair opened
  at runtime by a player's action as an authored rule, aim at a surface
  rendered at astronomical distance, and a crossing between worlds with
  different gravity. Whether the moon admits a visitor's portal is the moon's
  own grant. The owner has since ruled that players place doors in play, and
  [portals in play](portals-in-play.md#4-a-door-onto-another-world-opened-in-play)
  designs the mechanism: the moon offers sockets and grants a visitor's offer.
  The moon door itself, as debug-world content, still waits for the owner's
  word.
- **A maths room** in the gallery: a 2D grid board and a 3D floating lattice
  whose cells `Puck.Maths` computes in the simulation. Audience, animation,
  interactivity and which maths leads are the owner's questions.
- **An optional self-restricting addon**: it detects whether a player is
  automating their gameplay with Puck, identifying the game from a catalog
  and judging through the addon system's observation grants. The catalog is
  external data outside simulation state, and the addon is opt-in.

