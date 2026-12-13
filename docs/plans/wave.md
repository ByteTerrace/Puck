# The current wave

The one plan the three machines work from
([work as one team](../../.claude/skills/orchestration/SKILL.md#work-as-one-team)).
The lead rewrites it at the start of each wave and pushes it; each lead
updates its own rows as work moves. Open work that outlives a wave lives in
[open items](open-items.md). The focus it serves is AGENTS.md's four areas:
networking, cross-world composition, the `.puck` language, and general
health.

## This session: the performance campaign

The owner's ruling for this session: the team finds where Puck misses its
performance bars and fixes each cause by refactoring whatever code it takes,
to the performance and quality goals in [AGENTS.md](../../AGENTS.md#the-bars).
While it stands it overrides the partners' area ownership in
[the partners](open-items.md#the-partners) and the peer-lead habits in
[orchestration](../../.claude/skills/orchestration/SKILL.md#work-as-one-team).
The items below stay open work: a row a partner owns waits, or the lead takes
it. The lead deletes this section when the owner ends the mode.

**The goal (owner).** Every bar machine runs a quarter past its frame bar: a
frame of 13.3 ms or less, which is 75 frames a second where the bar is 60,
settled and in motion at the tolerance the machine's bar names
([AGENTS.md](../../AGENTS.md#the-bars)), on its frame-bar profile. Every concept world ([worlds/concept](../../worlds/concept/README.md):
Ambertide, Hearthlight, Lanternfray and Undermoon), the gallery (the official
world's `gallery-quick` and `gallery` routes) and the moon (`worlds/moon`)
meet it on all three machines. A world meets it when, on its route:
- 99 % of display-paced frames take under 16.7 ms;
- the mean GPU frame takes at most 13.3 ms, and the route played uncapped
  holds 75 frames a second;
- the frame thread takes a few milliseconds an iteration;
- host and device memory stay inside the profile's bars.

The waystation (`worlds/debug/labs/waystation.puck`: rain, glass, lanterns at
dusk) and the highland (`worlds/debug/labs/highland.puck`: procedural ground,
scatter and a far rim streamed to the horizon) are the diagnostic worlds: each
shows one family of cost plainly, so a win is read there first where it shows
most, and the verdict is read in the worlds above.

It takes whatever the cause needs: engine work, better `.puck`, or both. No
win comes from a tolerance coarser than the machine's bar names: a change is
judged by measuring its still against the reference (`puck look --reference`)
beside its frame time, and a look changes only where it still meets
[the visual bar](../game/art/README.md#the-visual-bar).

**The approach.**
1. A benchmark route in every world the goal names, so each is measured the
   same way; a concept world without one gets one.
2. A baseline of each world on every machine.
3. The loop: the largest cost, in the world that shows it most plainly, is
   rebuilt at its cause, structurally wherever the system's shape limits the
   engine ([AGENTS.md](../../AGENTS.md#how-the-engine-is-built)), and the win
   is read in that world on every machine.
4. Readings are batched: one build of a pushed commit serves every reading
   taken at it, a batch of changes is read together, and a per-pass question
   is a lever toggled in one World rather than a build pair. No machine waits
   on another's reading, and no single cost holds every lane.
5. Shading reused under motion and the view atlas both go ahead, in the
   order [the lead's ruling](open-items.md#the-gallerys-per-pixel-cost-and-its-leads)
   gives: the share of tiles a still view holds is read first, from the
   benchmark's `work` rows, and [holding in motion](frame-budget.md#a-held-tile-in-motion)
   is built on it.
6. A lane's checkpoint is read as soon as it builds: the lead merges the
   lanes' checkpoints into one candidate, compares its pictures with the
   base on both backends (`puck sweep --tour` against a base report), lands
   it on `pair-integration`, and the partners time the new tip against the
   old one in one paired request. The lanes own different passes, so one
   pair attributes each gain.

**The leads the baselines gave, heaviest first.** Each has one owner; the
readings behind them are in the commits that changed this list.

| Lead | Where it shows | Owner |
|---|---|---|
| A walk never stops baking mesh tiers. A tier whose mesh a coarser one equals is no longer asked, and the owed work's floor follows what the frame leaves; both wait for the partners' two-loop readings. Open: no group is admitted while a refinement waits for room, and the authoring pool is promised two to three times what the bakes hold; what a starved bake costs the mesh pass is unread; a heavy sample is still walked by one lane ([frame budget](frame-budget.md#open-steps), steps 3 and 11). The RTX 2060's three loops of the gallery end with 13 groups still baking and none refused: every hold is a deferral against an authoring budget that falls from 4.0 GB at settle to 1.1 to 1.3 GB by the second loop as play holds more, with a 1 GiB progress slot standing while a 432 KB group waits. Whether that standing slot is what holds the 13 groups is unread | every machine; Ambertide, the highland and the moon most | the bake's one owner, the next free slot: the RTX 2060's deferrals first, then the Steam Machine's loops |
| The lighting passes in motion: surface, probes, reflections, bins, filter and views together cost 9 to 10 ms of every gallery chapter played uncapped on the RTX 4070, where the route holds 52 to 55 frames a second and 72 at the night arcade. At rest a tile now holds its shading for four frames, about seven tiles in ten: the arcade's passes fall by a third and the stations' by a fifth, and a held tile restarts where the display would show its light move a level. What holds in motion is unread, and the hold reaches only the filter and the views pass: the surface pass's shadows, the probes and the reflections still run every frame. Quality is now a tolerance a view is judged against ([the plan](tolerance.md)): at the display's own bound the official world's glass, stations and arcade stand within it at rest, the portals have no verdict, and motion is unread. The bound costs what its light terms read: every sampled term takes the taps that hold one level and every traced reflection its whole march, which the earlier tables did not pay | every world | the lead: a term that reads taps only where its estimate needs them, and the reading in motion |
| The mesh pass and glass: at the gallery's board-game stations the mesh pass submits 20 million vertices and writes 3.75 fragments a pixel for a 2560×1440 view (2.6 ms), with 35 million triangles standing at the three finest tiers; glass with its shading reaches 4 ms at the tree barrier in motion, and the nested views at the level-3 portals 6 ms | the gallery | lane `perf-mesh` |
| The views filter: its last tree's two light-list changes are in (a tile's common zero shares are walked only where a slot can hold them, and the first grid row fills the global lights' wave); at the stations on the RTX 4070 they leave the filter where it was to within its noise, and on the Steam Machine the filter reads 0.1 to 0.15 ms lighter with them at the glass and the night arcade. Its third change, a shadow search that consumes each quad before gathering the next, is out: at the 32 taps the display's bound reads it made the surface pass slower on the RTX 4070, at 9 taps the Steam Machine's surface pass does not move with it, and at 7 the RTX 2060's unpaired loops show no gain; the RTX 2060's paired reading is the last word on it. With all three in, the stations' settled still differed from the kernels before them on about 0.03 % of pixels, some by a hundred levels, where the same kernels twice differ on none; whether the two that remain do that is unread. The reflection trims of the owner's frame-rate branch (the history's colour read only where a footprint uses it, in-scatter only where the air scatters, the volume's reflection only where the records leave it a share) are written on `lane/reflection-trims` and read neutral at the stations on the RTX 4070; the partners' pair readings decide them. The filter's separable gains are a shorter reflection march (half the reflections pass at the stations), the resolve's reprojection and colour steps (0.15 to 0.22 ms) and the probe blend (0.18 ms), all read paced and owed a reading with the queue saturated | every world | the next free slot, starting from the rate lane's head |
| The passes at output resolution (the composite is the RTX 2060's largest pass in Lanternfray, and the resolve follows), the views pass's light walk and the surface pass's shadow jobs: each lane's kernels wait for the partners' before and after pairs | every world | the lead and the partners |
| The frame thread: 6 to 8 ms an iteration at the gallery's portals, glass and stations on the RTX 4070 and 8 to 11.5 ms on the Steam Machine, led by the recording and the capture, against a bar of a few; on the Steam Machine that alone holds the portals and the stations near 60 frames a second, and Hearthlight's 1 percent lows sit under 75 there on frame-thread spikes that collections do not explain. The third frame-thread change is in: graph outputs and bindings stand across a change of view, and a view's shading records on a lane of its own while the nodes before it reach the queue. Its stall is closed: a closed command list submitted again stopped the queue on the RTX 4070's driver with the GPU idle ([the defect](../upstream/nvidia-d3d12-resubmitted-list.md)), so those lists record every frame and nothing is replayed. What the early hand-off buys is unread on both backends. Every iteration still allocates, 19 to 141 KB by chapter and most at the board-game stations; the queue stands idle about 3 ms a frame at the level-3 portals while the frame thread records, which a recording that overlaps the next capture removes ([frame budget](frame-budget.md#open-steps), the pipeline with a latch and the recording that costs what changed). The view atlas is set aside: the portals show one nested view, so there is no pair of views to share work | the gallery; Hearthlight on the Steam Machine | lane `perf-frame-thread` |
| Ambertide's motion step, 5 to 9.5 ms a tick while its armies move, which holds the world under 55 frames a second on both partners: its walkers' relieved ground, solved whole every query ([the item](open-items.md#collision-versus-drawn-mesh)) | Ambertide | lane `perf-tick-motion` built interior witnesses, the ray-read snap, the Superellipsoid's box bound, mask regions past their band and the measured move fork; the partners' readings decide what is next |
| Instruments that mislead: a chapter's `work` rows for the views bins stop once a route stands; the bake logs no line when a group finishes; `puck sweep`'s bake-counter and budget signals read sources that no longer exist, and its tour takes a stop's still while that stop's shade units are still compiling: on a cold shader cache the first indirect-light still is caught with the exposure a seventh lower on Direct3D 12, so shading through the interpreted fallback meters differently there, which is itself unread. The GPU lease is shared between windowed Worlds while the host has room, so a tour and a World read at the same time inflate each other's pass timings: a pass reading comes from a World started for measurement or from the benchmark. The tour's lift, jump and flight stills differ from the base in the lift car's floor light on some runs and not on others at one commit, so the tour takes them before that light has settled. Under display pacing a pass reads in two states: after any idle gap of a millisecond the surface, views and resolve passes run a third to a half longer for about five frames, so a paced mean mixes the two and a tree that lightens one pass reads the others heavier; a pass or tree verdict comes from a World presenting unbounded (`world.unbounded on`, the benchmark's `--uncapped`), whose timing line then says the queue did not idle. `world.render-scale auto off` keeps the grid it finds instead of the preset's ceiling, so a run after dynamic resolution moved is read at the wrong grid; the dynamic-resolution budget fell to 8 ms at the end of the Steam Machine's portals chapter with no cause named. Puck's kernel statistics line prints `spilled=0` for a kernel whose scalar registers spill on RADV. A frame presented under lockstep loses its screen reflections some ticks after lockstep turns on while the reflection pass still runs, so lockstep's presented frames are not a player's; and a pinned exposure adapts nothing locally, so a pinned view shows another picture than the one it was pinned from. A kernel reload disturbs a still view for longer than `puck look --against` waits: with the surface kernel reloaded the measure found two thirds of the picture unstable and gave no verdict, and two settled stills of a paused scene taken forty seconds apart across a reload differ by more than a level on three quarters of their pixels, where two taken without one differ on one in a hundred; what keeps moving is unread, so two kernel trees cannot yet be compared pixel for pixel on one World | every reading | unowned: folded into the lane whose pass each one counts |

**Helpers on the lead machine (owner).** The lead delegates as it sees fit
under AGENTS.md's lane cap: Claude, Codex and Antigravity lanes write code, and
Codex's Astra holds one continuous read-only session of the lead's own for
design reads and reviews
([continuous second-opinion sessions](../../.claude/skills/orchestration/references/partner-launch.md#continuous-second-opinion-sessions)).

**Updates (owner).** The lead reports to the owner only when something needs
the owner. When the owner asks a question, the lead answers, adjusts and
carries on.

**Roles.**
- **The lead machine (RTX 4070) leads and lands.** It briefs the lanes, reads
  its own hardware first, and lands on `pair-integration`. It develops on
  `pair-desktop-4070` and fast-forwards `pair-integration` to it before asking
  for a reading, so every request names a pushed integration commit.
- **The partners bake and measure (owner).** The RTX 2060 and the Steam
  Machine take the bakes, boots and benchmark legs the lead requests, so the
  lead machine's GPU is not the campaign's bottleneck. Each sets its own work
  aside while a request runs, and takes it up again between requests: the
  RTX 2060 deduplicates the worlds' `.puck` code into the standard on
  `pair-desktop-2060`, and the Steam Machine builds the concept worlds on
  `pair-steam-machine` (each world's README holds its brief). Codex is
  installed on both, and a partner runs a coding lane when the lead briefs
  one.
- **No player installs this session.** The partners measure Release builds
  from source at the requested commit, labelled developer builds.

**A benchmark request** comes from the lead by message: an id (`perf-<n>`),
one or two commits on `pair-integration`, the exact command, and what the
reading decides. The partner:
1. stops every World it owns and closes what else it can on the machine;
2. fetches and fast-forwards its own pair branch to the request's commit
   (`git merge --ff-only <commit>`; the branch holds no commits of its own),
   so its tree is clean and stands exactly at that commit;
3. builds the CLI at that commit and reinstalls the global `puck` (and the
   MCP adapter when the request uses the `puck` tools), confirming that
   `puck --version` names the commit;
4. runs the command as written: a one-commit reading under
   `puck lease quiet --holder perf-<n> --wait 600 -- <puck's absolute path> benchmark …`
   (shut the build servers down first), a before-and-after
   pair through `puck measure request --before-commit … --after-commit …`
   and `puck measure run`, which freeze and build both sides themselves. A
   long run goes to the background, never a foreground command with a
   ten-minute limit;
5. replies `[perf-<n>] done:` (or `blocked:`) with the run's `summary.md`
   text, the conditions it recorded (adapter, backend, window, profile, the
   quiet stamp, settledness, clock, any `DISTURBED` or partial reason), the
   report directory's path and anything it saw go wrong, and keeps the
   report directory until the lead releases it.

A reading taken any other way carries no verdict. A run beyond a request (a
capture, a profiler trace, a counter read at a place) is proposed to the
lead, which sends it as a request.

**A finding** names the commit it was read at, cites `file:line` and the
report's figures, and says what was measured and what is inferred. The lead
checks each against the code before acting on it (AGENTS.md rule 7). Each
partner studies where its own hardware misses: the RTX 2060 for D3D12 on a
weaker NVIDIA GPU with tight device and host memory, the Steam Machine for
Vulkan on RADV under Linux.

## What this wave achieves

By its end:

1. **The ship path is green** (networking). `pair-integration` passes the Azure
   validation run, deploys, and goes to `main`, and a partner's clean player
   install of the official world runs both alone and joined to the hosted
   authority.
2. **A remote seat plays** (networking). A seat on the Steam Machine joins
   the lead machine's gallery authority and plays as a local seat does, its
   admission safe because the withdrawal reset is built.
3. **The moon is a world of its own** (cross-world composition). A moon
   package exists, and a world other than the gallery links it and shows it.
4. **Each machine lands a leap** (general health), a structural change on a
   fundamental with its figure read before and after in a quiet window
   ([orchestration](../../.claude/skills/orchestration/SKILL.md#work-as-one-team)):
   - **Lead machine: the cold bake.** The fresh debug world, moon included,
     baked from an empty store on the RTX 4070 in about a minute per backend,
     from roughly half an hour today, with the World's own memory inside its
     bar and no mesh released only to be restored. The minute is a forcing
     figure for the debug world, not a law for every scene. A bigger scene
     such as the gallery can earn its time (owner). A bake is judged by its
     cost per unit of content (seconds per group, per million fine samples,
     per triangle landed) and by its waste: time spent waiting on admission,
     an idle GPU, work done twice. Content justifies time; waiting never does.
   - **RTX 2060: a far world costs a far tier.** A world seen only in the sky
     or through a window holds no full residency; its far product builds from
     the coarsest bake levels.
   - **Steam Machine:** its own leap, chosen in its area (Linux, Vulkan on
     RADV, remote play), with its figure named in its row.

A finding that serves none of these is fixed at its cause if it is a flaw
(general health), or goes to [open items](open-items.md).

## Each machine's first moves

At the restart, every machine first takes a quiet reading on its own
hardware (owner): the same worlds, the same route, the same window, after
the defects that could skew a reading are fixed. Those readings are the
baseline every leap is judged against.

The baseline so far:
- **The benchmark legs** (official world, in-process authority, quiet lease):
  - **RTX 4070, 2560×1440.**
    - `gallery-quick` settled at both ends: the first verdict, a miss. Its p50 is 33.3 ms on D3D12 (avg 30.1, p99 50.0) and 27.9 ms on Vulkan. Frames lock to every other refresh because the GPU frame runs past 16.7 ms: views 8.5–13.8 ms, surface 1.8–3.5, views-filter 2.8–3.6, resolve 1.7–2.0.
    - The frame thread takes 6.4–12.3 ms an iteration (capture 1.8–4.6, record 1.5–3.7, pump 1.9–2.5), and the host working set is 10.8–11.1 GB against an 8 GB bar.
    - `gallery` is partial, with no verdict: a tier is still baking at the close, and on D3D12 an overlay read its frame before it committed. Its averages are 24.8 ms on D3D12 and 28.1 ms on Vulkan.
  - **Steam Machine, RADV, 1920×1080:** partial on both routes, the moved camera's geometry refill trailing its bound. p50 is 30–39 ms per chapter. The views pass takes 9–14 ms.
  - **RTX 2060, 1920×1080,** each leg in the foreground with nothing else open: partial on every leg, baking and relighting through the whole route, GPU-bound at 23–34 iterations a second.
    - `gallery-quick`, D3D12: 25.3/s, interval avg 39.6 ms, p99 59.8; chapter p50s 30.9–41.7 ms.
    - `gallery`, D3D12: 34.0/s, interval avg 29.4 ms, p99 58.5; chapter p50s 16.6–38.5 ms, worst 365 ms in the toybox.
    - `gallery-quick`, Vulkan: 23.1/s, interval avg 43.3 ms, p99 65.3. Vulkan settles in 236 s against D3D12's 71 s.
    - `gallery`, Vulkan: not taken; settling and the route exceed a ten-minute foreground command, so it is run by hand.
- **Gallery spawn, RTX 4070, 2560×1440, quiet:** GPU-bound at 15–17 ms busy at 100 % utilisation, so 38 (D3D12) and 59 (Vulkan) of 600 refreshes are missed; `host.frames` 17.7 / 18.3 ms average, p99 33.4 / 34.5; the frame thread's work 3.2 ms. Views 5.8 / 5.3, views-filter 2.3 / 1.9, surface 1.9 / 1.8, resolve 1.7 / 1.3, composite 0.6 / 1.6, sky 0.4 / 0.7 ms (D3D12 / Vulkan).
- **Cold bake of the fresh debug world from an empty store:**
  - RTX 4070, `puck bench startup --bake`, quiet: 70.9 s on D3D12 and 66.0 s on Vulkan;
  - Steam Machine, RADV: done at 132 s and every group landed at 134 s, of which 107 s is admission wait;
  - RTX 2060, D3D12: 319 s.

  The GPU is busy for 7–13 % of each bake.
- **Gallery spawn, GPU-bound on both bar devices:**
  - Steam Machine: 18.4 ms GPU and 20.8 ms frames (partial: the relight falls behind under the moving sun);
  - RTX 2060, settled: 19.5–20.4 ms GPU and 20.3 ms frames, at a 75 % grid.

  On both, the views pass (about 7 ms) and resolve (2–3 ms) lead.

The restart runs in this order (owner):
1. **Every machine takes the benchmark legs.** The instrument now warms up at
   the route's first pose, keeps one settledness test with the clock in it,
   holds owed work within its age bound under motion as steady, and runs a leg
   the device itself cannot settle stamped partial with the reason. The Steam
   Machine's legs are taken.
2. **Two tracks in parallel:**
   - the partners take the GPU frame leap (views and resolve, with lighting
     headroom for the relight), keeping headroom for construction's load;
   - the lead machine takes construction's research pass and then its lab on
     the stock path, measuring an edit's cost end to end.
3. **The cold bake, designed for edits** from what construction found:
   admission and its estimates, pacing, then the per-axis lattice and the
   sparse index. One early fix needs nothing from construction: while no
   gameplay frame is presented, background work takes the whole GPU.
4. **The RTX 2060's clean player install,** so its readings become bar
   verdicts.
5. **The sharing reshape:** the two disclosure defects, then the
   viewer-relative windows.

### How the work folds into leaps

The rows below are not separate projects. Most answer one of a few questions
that several systems now each answer for themselves, so each leap builds the
one answer and lets its rows fall out of it ([AGENTS.md](../../AGENTS.md#how-the-engine-is-built),
systems that answer the same question become one). [The system map](system-map.md)
and [its engine-wide duplicates](system-map/engine-duplicates.md) name the
confirmed overlaps and the order to merge them; its merges come first, so each
leap builds on the merged form. Its first action, pricing a bake job by what
its bounds counted, opens the admission leap; its scatter findings open the
level-of-detail row; its verification requests go to the machine whose leap
needs them.

- **What is this surface, and what changed? (the ground and edits leap, lead
  machine).** Construction, the cold bake and the height-function question are
  one design:
  - ground proven a height function takes a displacement grid, and the rest
    keeps the contoured mesh;
  - an edit writes a delta layer and the bake's one dirty set, which the bake,
    the lighting, shadows and the far product all read;
  - the levelling primitive and an edit's signed volume serve every
    construction tool.

  The moon's 50.8 million triangles are the opening evidence; the research
  pass decides the split before the lattice is rebuilt.

  Construction is built so that it makes the engine faster for worlds that
  never dig, because each mechanism it needs answers a question today's
  systems answer badly or several times. Each expectation is measured before
  it is claimed:
  - **Refusing tiles proven solid or empty** is needed so edits re-mesh only
    real surface; it also cuts the cold bake of every world.
  - **One change record** (a box, the dirty pages, the certificate change) is
    what an edit needs. It is also what the frame leap's per-draw moved bit
    answers each frame (`SdfMovedTransforms`), what an author's edit needs
    instead of a whole install (`WorldInstallKind.Full`), and what lighting
    (`ChangedBoxes`) and navigation (`TryDifference`) each answer for
    themselves today; the distant shadow map reads it
    ([the change record](change-record.md)). It is one
    "what changed" answer at two granularities, a draw per frame and a box per
    edit, built once for both leaps. Built for edits, it makes moving bodies,
    author edits and the relight cheaper too.
  - **Height grids** are needed so a dig shows in a frame. They also hold
    ground in a fraction of the contoured triangles' memory, morph exactly
    between levels, and give the far product and the lighting trace a cheaper
    floor.
  - **Interval derivatives** certify height tiles, and the same primitive gives
    field programs their safe steps.
- **What does work cost, and what memory is held? (the bake's admission,
  RTX 2060 then lead).** One measured answer replaces the guesses:
  - the allocator decommits what the bake frees, and the physical pool reads
    resident bytes;
  - admission prices jobs from measured timestamps, not estimates;
  - while no gameplay frame is presented, background work takes the whole GPU.

  The cold bake's admission wait, refusals and GPU occupancy are read before
  and after on every machine.
- **What does this screen tile need, and what does the viewer need at what
  detail? (the GPU frame leap, the partners).** Views (Steam Machine) and resolve (RTX 2060) lead on every device:
  - one per-tile survey, paid once, feeds the shading rate, the light lists,
    reflections and the filter;
  - level of detail conserves what it replaces (scatter coverage, an aggregate
    rung the far product holds, the crack and opacity laws);
  - the pop instrument judges every hand-over in motion.

  The relight that trails a moving sun is measured inside the same frame
  budget.
- **Is the state the same everywhere? (determinism and the language, RTX 2060
  and Steam Machine).** The route's per-run hash split, the `let` division
  meaning, generated identities for every stored format, labelled seeds,
  particles as events, and kind and frame in the language all keep one
  document and one input giving one state on every seat and machine.
- **Later, on the same answers:** the sharing reshape's viewer-relative
  windows read the frame leap's one viewer demand, and its shared products
  read the bake's content keys.

Only the lead merges into `pair-integration`; a partner pushes its branch and says
so.

## Landing

Whatever has reached `origin` at a landing time lands together in one batch
on `pair-integration`. Windows open every three hours on US Central time, starting at
03:00 (03:00, 06:00, 09:00 and so on).

## Items

Every row is open work, and the change that closes one deletes it. The table
has no status column ([documentation](../development/documentation.md#keep-documents-from-rotting)):
the owner column names the branch where work has begun.

| Goal | Item | Owner | Depends on |
|---|---|---|---|
| perf | The program path of the views pass still costs more than the same materials as layers. Fixed at the cause: `lane()` read the stamp at a computed index, which kept the stamp in local memory in every wetted unit; the fixed interpreter ran over every shaded bin, owning its unprogrammed pixels, and its launch alone cost 8 ms of D3D12 views (its stamp array is thread-private and indexed by an operand), so it now runs only while a program is pending and the plain kernel owns unprogrammed pixels in every bin (`sdfShadeOwnsBinned`). Waystation's standing pose on the RTX 4070: D3D12 views 35 → about 13 ms, Vulkan 10.5 → 5.5. The shaded bins also list their tiles by owner (`SdfWorldPackage.ShadeOwners`), so each unit, the plain kernel and the interpreter dispatch over their own tiles rather than walking the bin: highland views 4.3 → 3.2 ms at 1920x1080, gallery 5.1 → 3.1 ms at 2560x1440. Left: the stamp itself (85 `uint4` zeroed and filled for every shaded pixel) replaced by typed inputs bound at use, and the light fold's live state. Read time per unit with `pixtool save-event-list` and the `gpu__time_duration.sum` column, which attributes per dispatch where EOP-to-EOP does not | lead machine | nothing |
| perf | Lighting never settles while the frame misses its period: the background share falls to its 1 ms floor (`SdfGpuWorkBudget.LeastFrameSeconds`), probe jobs priced 3.7-9.8 ms are refused for want of room (`SdfMeshProbeGpuWork`'s allowance take), and single probe-trace jobs ran 55-165x past their estimate (197-225 ms against 1.2-4 ms) while the mean price matched the mean time, so one job held the queue for a dozen frames. Landed: a goal route's opening waits at its first pose for the instrument's reasons (up to `WorldBenchmarkCommandModule.OpeningHoldSeconds`), so routes play; each probe job kind keeps a rate per path (ray query, software walk), which took the worst underestimate from 61x to 12x; the probe rates are one set per device with priors past the slowest device's measurement; and a mean-following rate sizes its jobs for its costliest units lately while pricing them at the mean, which ended the RTX 2060's 65-75 ms relights. An exploring rate keeps that peak, and a job that outran its span and took longer than the smaller one before it grows no further (`SdfGpuWorkRate.LeastUnits`), where relights had doubled to 8192 origins running 60-170 ms. Left: the pace is the budget's, not the price's, while the frame is over its period (waystation's boot needs about 1 s of probe GPU time and takes 40 s at the floor), so lighting converges once the frames fit; re-cut a refused head to the live allowance rather than holding for it; price bottom-structure builds (23 ms against 3 ms estimated); and the highland boot on the Steam Machine still owes lighting at 601 s | lead machine | nothing |
| perf | Vulkan's composite pass costs 1.7 ms standing and 3.0-3.4 ms walking at the waystation on the RTX 4070 (Direct3D 12: 0.75 and 1.2-1.3), and 1.5-1.9 ms on the Steam Machine. `sdf-composite` holds 255 registers on NVIDIA Vulkan (`puck kernel-statistics`); without `sdfSkyCompose` it holds 128, and without the volumes too 72. The sky compose walks the stack's layers through one switch over all ten sky kinds (`sdf-sky-kind-table.hlsli`), so every composite pixel carries the heaviest kind's registers whatever the world's sky holds. SPIR-V `-O3` changes nothing (measured). Specialize the composite to the kinds the stack holds, as shade programs are, or compose the sky in its own kernel over the pixels it shows; the rain's particle kernel spills 1696 bytes a thread at its 128-register cap (0.25 ms) | lead machine | nothing |
| perf | Background-work buffers churn device heaps: each of `SdfGpuWork`'s four slots holds its own probe "hits" buffer, released after 2 s idle, sized exactly (`GpuFittedBuffer` Fit), and over half a 64 MB block, so it takes a heap of its own that the pool keeps 10 s; a size step or a release recreates it (11-26 ms `[d3d12.heap] long create` on the 2060) and defers the probe job 0.25 s. Keep a slot's buffers while its service owes work and size them with headroom; Vulkan logs no heap creation, so read its churn before judging it | lead machine | nothing |
| perf | The gallery's frame thread is 7-29 ms an iteration (RTX 4070 D3D12 8.7-19.1, Steam Machine 15-29), over the bar alone in the portals and board-game chapters. Landed: view snapshots shared by reference, collider girth once, a screen's source decided once, a screen footprint's sight asked once a consumer and the footprints decided in one walk, the ripples' bodies and clock read once a bind and rows found by index, emitter copies grouped by template once a frame, a footprint resolved once while it names the same instances, a baked colour's move found through the mirror's change log by cached slot, the camera's goal probe sharing the rest probe's sweep and the first-person room swept only when automatic pull-in reads it, the cadence ledger comparing only the rows the moved set owes. Remaining from the Steam Machine's sampled profile: the clearance sweeps a moving camera still marches every frame (rest, held, cutaway face), FinishCapture's long tail (dress struct copies, `WorldRenderSettings.NestedRows` copies, `WorldRowKey.Find`), the scheduler's `PlanDemand` run twice a frame, `WorldRigidAssets.FormBands` allocating every frame, and Record's per-dispatch descriptor writes (Record 7.5-9 ms in portals) | lead machine | nothing |
| perf | Host memory: the RTX 4070 holds 13-14 GB private in the gallery (working set 7.4-8.9 GB against the 8 GB bar) and 10-11 GB in the moon; the Steam Machine holds 10.9 GB private in the waystation (3.25 GB at perf-1) and 12.7 GB in the moon, and its gallery device peak reads 6.06 GB against its 6.14 GB bar; the 2060's highland working set climbs to 5.7 GB against its 6 GB bar. A second opinion read three duplicates: the software trace hierarchy built and uploaded on ray-query devices, whose kernels never read it; `SdfMesh` positions, indices and materials kept on the host after the GPU region and the store hold them; and pool workers' allocator heaps never purged. On the device, the moon's probe-trace bottom structures hold 2.64 GB of its 5.29 GB pool on the Steam Machine: 20.1 M traced triangles in 1334 geometries at about 130 B a triangle. Bottoms are already one per mesh and level, shared by every instance (the readout's `bottoms-shared` counts residencies, not instances); the triangles come from the traced level, the coarsest whose error is within `SdfMeshIrradianceProbe.NormalBias` (0.05, in the mesh's object units, blind to an instance's scale), and from floor tracing making every floor piece a bottom of its own. Bound the traced level by what the probe lattice resolves, as an authored lighting-tier parameter with a neutral default | lead machine | nothing |
| perf | The highland's frame thread spiked to 150-230 ms on the RTX 2060 every 30-60 ticks while the scatter streamed round the walker: each layer from the scatter to the draw records turned a stream step into a rewrite of every copy. Landed: streamed copies keep their positions (`WorldScatterView`), the composition's transform table keeps room past its copies, a group's placements stay dense in its run (`SdfMeshDresser`), the copy journal keeps its rows across a change of the copy count, so the bake's copy index (`SdfMeshPathBake.IndexCopies`) and the dress follow the copies a stream step changed and the groups whose copies moved, a copy joining a group takes the placement of one leaving it, and a program rebuild forces no whole transform cut; on the RTX 4070 the walk's p99 fell from 58-120 ms to 22-40 ms. A change of look writes a group's look entries and no row ([the decision](../decisions/rendering.md#a-draw-record-names-a-look-entry)), its stride grows only with a look of more pieces, and its placements lie in pages a growth adds to, so a floor crossing and a growth bind no placement that stayed; a retier's replacement takes its predecessor's entries and rows (`SdfMeshDresser.Adopt`). A copy keeps its index in the frame's copies for as long as its roster holds it (`SdfCompositionFrameSource.SeatCopies`), so a body coming or going no longer moves every static and scatter copy laid after it, and a scatter stream step lays out only the cells it showed and dropped (`WorldScatterView.LayOut`); a reseat compares a group's copies through marks rather than hashing, and a cut walks only the rows that read its slots. Left: the RTX 2060 route reading of the change (`[world.scatter] long update`'s `lay-out`, how often `[sdf.dress] long whole copies` appears, `reseated`, `[sdf.pack] long meshes`' `records-changed`, `prepare` and `finish`; `[sdf.dress] long`'s `relooked` counts entries, `restrided` and `relaid` the rows a stride change or a consolidation bound; `sdf.instances.entries.*`). Also left: a 102 MB allocation in one frame, and the step thread's TickMotion 4.5 ms | lead machine | nothing |
| 1 | A green Azure validation run on `pair-integration`, then a deploy and `main`. The lead produces the player channel's mesh cache sets before pushing `main` | lead | nothing |
| 1 | The official world's clean player install, run alone and against the hosted authority | RTX 2060 | a green deploy |
| 2 | Viewer-relative windows: a short design section, then the build ([the owner's ruling](disclosure/frame-provenance.md#the-owners-ruling), step 2) | a lane on the lead machine | nothing |
| 2 | The hosted world admits seats again once the withdrawal boundary is sound: frame provenance's steps 1–3, revised for both reviews, after the viewer-relative windows and the lead's readings; then static products shared by input digest and one wire stream per disclosure class; then a remote seat across a custody-keeping checkpoint restore | lead machine | the viewer-relative windows |
| 2 | A live fixture for a restricted sky: a session screen whose own session is handed less than the whole scene, while its world's sky asks for a far product. It must draw that world as the session delivers it (`[world.far: …]` reads "whole as its session delivers it"), and sky entries must stay apart per viewer (`InfinityContent` keyed by root access). The code holds both (`WorldDisclosureClass.Holds`, `RootAccessOf`, `ReplanInfinity`); no lab exercises them live | lead machine | nothing |
| 2 | Return custody for direct links: the 2060's direct-only design (its answers to K1–K10) reviewed by Codex before any code; the open question whether a remote client's seat is minted by the authority it joins | RTX 2060, [the decision](../decisions/worlds-and-federation.md#every-arrival-is-decided-by-custody-records-at-one-door) | Codex's review |
| 2 | Cross-family reviews of landed silent-invariant work: the blend algebra's new skips (`SegmentGuard`, `JoinLeavesAccumulator`, the generated interval reader), the far-disclosure door (`WorldScreenBinder.Availability.cs`, the far and infinity binders, `TransferResolution.cs`) and the admission stack. Also due:
  - the kept expansions' composed records (`DocumentKeptEvaluations`: a child door read and its re-entry in `Stands`, recorded heights judged by `HasRoomFor`, `DocumentBindings.Set`'s refusal during proof) | lead machine, Codex or Antigravity | nothing |
| health | Lane builds and corpus validations run outside host admission, so they can exhaust the lead machine together: the harness stopped three Codex lanes and the lead's landing check for low memory (31 GB machine). Each lane was running Release builds and `puck compile --validate --measure` over every root, listed twice in one process, and the lead's check added a third load. Admission prices Worlds and heavy verbs (`WorldAdmission`, `HeavyLease`). `dotnet build` and a whole-corpus `puck compile --validate` are unpriced holders. Price them: `compile --validate` over many roots takes the heavy admission with a measured profile, and the delegate skill's build step takes `puck lease heavy` for a solution or World build | unassigned | nothing |
| health | The browser engine links with native debug information it then strips: Mono's SDK defaults `WasmNativeDebugSymbols` to true, so Emscripten's link runs `-O2 -g`, and with DWARF requested it runs binaryen's post-link optimization limited (the runtime pack's link flags pass `-Wno-limited-postlink-optimizations`, which hides the warning); the SDK's own `wasm-opt --strip-dwarf` pass then rewrites the whole 108 MB module only to strip it. Publish once each way (`-p:WasmNativeDebugSymbols=false`) and compare `dotnet.native.wasm`'s size, the island compose time under Node (the project README's table) and the publish's peak (`puck official engine` prints it); keep the setting only if the shipped engine is no larger and no slower | lead machine | nothing |
| health | Memory pressure in the mesh region's landing worker still faults the shared job (`LandingJob.PackWords`, `TryTakePackedLanding`), so sustained pressure can renew residencies one after another. The job should wait and retry | unassigned | nothing |
| 3 | The moon's pole reads wrong from the pad: the neighbouring face (`moon-north-c`, 43 m off) rises as a dark wall around the arrival on `moon-north-d`, with a black gap between the faces where the sky shows through, on both backends. Find whether the faces fail to meet on the sphere or the pole's ground is not where the faces put it. The rest of the windowed check passes on both backends: the door's glass shows the moon, a walk through lands on `moon-north-d`, `day` and `moonBeacon` read, and the routed moon residency holds no groups until a view shows it. The world-link lab's return-route and standing-read checks remain | lead | nothing |
| 3 | A traveller returns to an origin on another host, proven across two hosts and then across machines | RTX 2060 | nothing |
| 3 | `world.load` cannot swap the waystation for the moon: the load refuses because the moon's population capacity (16) differs from the one the host allocated at boot (8), and asks for a restart (`WorldDocument.Apply.cs:662`). An in-process `world.transfer` to an ephemeral moon instance works. Reported by the RTX 2060; the cause past the refusal site is unread. Fix the capacity fixed at host boot at its cause | unassigned | nothing |
| health | The collapse chain's cost is its tries, which measure the mesh's own vertices and line points against triangles (no field is sampled), about 34 M samples on the official set. Cutting those measurements does not cut the stage: a branch that removed 13 % of measures and 46 % of stray-nearest searches left the collapse stage's worker wall unchanged on a quiet cold bake (242.9 → 244.8 s), so it was dropped. A CPU trace of a World's cold bake of the official world shows why: the collapse is about 17 % of bake work, spread across many steps, and measuring is a quarter of it (`TryCollapse` ≈ half of `TryPlace`; `ListSources`, `KindOf`, `FeatureDistances` and `Prices` the rest). The 54 % of tries that refuse at the cheap turn or facing tests still pay for listing and pricing their sources first. Next: fewer tries, by ordering or pricing candidates so a refused one never reaches a try. The offline CPU audit is no stand-in for this stage, since its own field evaluation dominates | lead machine | nothing |
| health | A step-up onto a riser met at an angle is refused for one step (`FixedStepUp.Attempt` carries only the step's planar move, so its first lowering lands on the riser's edge, normal y 0.417, and `TrySnap` reports NoLanding), and the body slides along the riser before climbing on the next step. Carry far enough to clear an edge landing; it moves hashes and changes feel, so it lands with a felt check on the tree walk | unassigned | nothing |
| health | The CPU audit's own memory (Steam Machine, now that the CLI bakes on the platform allocator): `MeshCommand.Run` keeps every group's `Outcome.Field` evaluator and mesh (about 1.3 GB unpriced) though only `--history`, `--images` and `--field-levels` read them; `MeshCpuBake.Bake` keeps every group's `SdfMeshCpuField` until the bake ends and builds every evaluator before filtering; the audit builds the whole scene before it filters `--prototype`; `HostMemory.LowMemorySignaled` is always false on Linux though `/proc/pressure/memory` exists; and the heavy lease admitted the audit at its 2.9 GB lone-start fallback against an 8 GB peak | lead machine | nothing |
| health | Display light: a screen's face light never bounces (`SdfLight.Face` sets `Bounce: 0`), and its visibility resolves only at probe spacing, which streaks the walls beside a screen (the session-cut lab). Both are steps of the illumination plan | unassigned | nothing |
| health | `pendantLamp` is assembled by hand in `worlds/debug/labs/light.puck` and `worlds/gallery/building/building.puck`: one standard fixture beside `hangingBulb` (`worlds/standard/architecture.puck`) that both compose, with no change to how either looks | unassigned | nothing |
| health | Confirm on the Steam Machine (Vulkan, RADV) that a still view stays planned. On the RTX 4070, D3D12 and Vulkan both hold `retiers-after-settle=[moved:0,bias:0,still-finer:0,still-coarser:0]` and `tiers-owed=0` through a still view in the gallery and the debug world. Run 600 ticks after `world.wait bakes` on the official world from a clean player install, reading `world.residency` before and after | Steam Machine | nothing |
| health | The seat's two input streams: a cross-family review confirmed twelve defects (a rejected kit step that keeps its producer, non-monotonic capture order in the shared history, `$script:` handle collisions, a non-owner's Release in the owner's history, scoped replay feeding the live script stream, an uncheckpointed accept flag, and six more). They are rebuilt around one written door rather than patched | lead machine | nothing |
| health | `rule-faults-tests` "implicit promotion preserves an unheld cell for coalesce" fails in the reproduce sweep: the values are right but no rule effect writes the row ("no firing stamp"). It fails on the tip's own sources | unassigned | nothing |
| health | Sun bleeds through a 0.3 m wall under a grazing sun: the cascade filter reaches past the wall in light space onto the sunlit ground outside. Closing it needs a per-tap exit layer, at home with the transmission plan's per-texel body identity | unassigned | nothing |
| leap | One change record ([change record](change-record.md)). Static caster changes now enter through one door with their boxes, and the distant shadow map follows them by rectangles instead of a whole redraw (`StaticDrawRevision` deleted). In the construction lab's `dig-front`, all 98 caster changes were bounded, 19 rectangles were drawn and there was no whole redraw, on D3D12 and Vulkan. Remaining, in the design's order: an edit still names about 16 caster changes, which reads like the whole install (`WorldInstallKind.Full`) handing the client fresh copies; `SdfMeshIrradiance.ChangedBoxes` once the trace scene builds incrementally; and on Vulkan the distant entry reports `tri0` where D3D12 reports its whole draw, to explain. The edit-cost factorial (before `8c53c7d2b7`, after this landing; distant map and indirect light as factors) picks the next step | lead machine, after the quiet window | the factorial |
| leap | One answer to "which views count, and how near" ([system map](system-map.md)): mesh demand, the lighting windows, scatter, body update rates, exposure, the far window switch and background weights, with construction's aim reading it from the start, and the tier keep (`SdfMeshPathBake.Retier`) as one of its readers. Owned by the residency redesign's demand snapshot (`SdfMeshDemand.Display`, documented in the [residency plan](residency.md)). The mesh tiers and probe lighting read it, and body update rates and exposure read one definition with it (`SdfViewSnapshot.HasDisplayDemand`, `DetailHeight`). Scatter, the far window switch, background weights and construction's aim still work it out themselves | lead machine | nothing |
| health | A refused session one window deep still shows an unbound slot without a reason. Pass the refusal through `WorldNestedScreens`. A remote mirror fallback also needs the refusal reason in its relay. | lead machine | nothing |
| health | The private draw key's review findings (Antigravity, confirmed): a JSON-fallback reload merge drops `DrawInstallCount` to 0 so spent private words can replay; a full `world.reload` resets the ordinal counter while `NameReloadEdit` restores old declarations with colliding ordinals; `WorldSiloHost` reuses one `WorldPrivateDrawKeys` at generation 0 for the recovery fill and the checkpoint restore; a restore missing `DrawPositions` allocates ordinals without a new generation; and four lesser ones. Latent today, since no world declares `privateStream`, but the generation must be advanced through one door before any world does | lead machine, after the quiet window | nothing |
| health | A refused Direct3D 12 checkpoint after a tile release leaves the backing held by `GpuBufferMappings` until device teardown. Recover it after a proven drain or a later covering signal | RTX 2060 | nothing |
| health | `GpuQueueBreadcrumbs` run only under `--debug-layers` or `--software-gpu`. Their cost on the RTX 4070's benchmark route, forced on against off, decides whether they are on by default, so a player's hang names its pass | lead machine, the next quiet window | nothing |
| health | Probe lighting's readings after its publication door, readiness verdict and lockstep drain landed ([probe lighting](probe-lighting.md)). Remaining:
- the quiet-window relight and arrival timing, base against head through `puck measure`;
- the readiness check under a small relight grant (the plan's step 2), which needs a quality table whose `indirectBudget` is small, since a device's table replaces the world's budget;
- the frame time and relight age on the benchmark route;
- on the Steam Machine (RADV), the settle time and a settled still after a `body.pose`. On the RTX 2060 a pose settles in about 20 s on both backends once no unwritten slot nobody reads holds the geometry term under a running day; both follow the frame with the background share at its floor (`gpu-share` 0.06, 1 ms a period), and Vulkan's gallery frame costs more GPU time (40 ms against 31 ms at 1920×1080), so its lighting settles slower | RTX 2060, Steam Machine | nothing |
| next | Landed work waiting on lead-machine readings:
- The resolve leap (the survey's unmoved bit, the bounded sample tile, the glass window's one barrier) on the Turing fix: on the RTX 2060 (D3D12, 1920×1080, light lab, quiet, one boot a side, no verdict) `resolve` 3.18–3.31 ms against 3.44–3.94; probes find both shortcuts exact. Needs the quiet ABAB pair on the RTX 4070 at the gallery spawn, the gallery-quick route in motion, and RADV statistics for `sdf-resolve`.
- One door for every device-object creation, which the memory provisioning thread's blocks hold too: needs the cost of the per-call hold on the RTX 4070 route (the door holds every descriptor write and creation on the frame thread) and a device-removal recovery on Vulkan with pipelines building (D3D12 recovered on its first attempt on the RTX 2060).
- The field walk restructure and per-dispatch steps. On the RTX 2060 under Vulkan (far-disclosure lab, cold, no verdict, two runs against one before): the value bake kernel costs about 15 to 20 % less per unit of work, the gradient kernel about 29 % more and the surface kernel about 60 % more, so the bake's GPU time rose from 2.4 s to about 3.0 s of an 80 s cold bake; NVIDIA Vulkan registers are unchanged but for the gradient kernel (128 and 32 bytes spilled before, 168 and none after). A cold D3D12 bake of the light lab on the RTX 2060 runs clean through it. The bake is not repeatable run to run (the world residency's triangles ranged 4.39 to 4.54 million across three boots), so mesh equality wants an exact comparison, not counts. Still needed: a quiet bake-time comparison on the RTX 4070, which decides whether the gradient and surface kernels keep the walk; RADV register counts; and the breadcrumb cost with per-dispatch steps on the benchmark route.
- The opt-in Agility SDK: needs the `direct3dAgility` boot check.
- The integration branch itself: a cold-bake wall-time pair for the bake-memory pool, base against head. It is blocked by the settle defect below | lead machine | a quiet window |
| health | Under `bench startup --bake` (paused lockstep), `world.wait bakes` never settles on the fresh debug world. Both residencies finish (the world at 123 s, the moon's routed residency at 117 s), but the moon's sky residency (`sky$moon`, `groups=0`) keeps reading "still baking: (no part holds now)", so every cold-bake sample runs to its timeout. It reproduces before and after the bake-memory merge, and it blocks every cold-bake timing. Fix it at its cause: an empty residency is settled | lead machine | nothing |
| next | A content census: rank every creation in the debug world, the moon and the gallery by bake time, peak memory, crossings, compiled program size and groups that bake to nothing (74 of the moon's 504; about 120 in the official world). Classify each outlier as content (fix the `.puck`), spelling (a compiler defect) or scale (an engine limit, such as contouring in chunks) | lead machine | nothing |
| first (owner) | [Residency](residency.md) uses one draw decision for replacement, empty results, and terminal outcomes. Remaining live readings are an edit to empty, a repeated bake failure, empty and hidden handoffs, a long still view, the debug portal walk, lowered placement budgets, and a disclosed sky sharing a transport mirror. | lead machine and partner devices | nothing |
| first (owner) | Bake memory, on every machine ([bake memory](bake-memory.md)): one budget from the OS's available memory, every byte the bake holds in the account, a job admitted once through to completion with no refusal after admission and no GPU work thrown away, and every admission reading the same answer. Diagnosis done; the one design has landed as the pool below, by one owner. Partner lanes change no memory admission code meanwhile.

The pool, now landed, meets the failure bars on the RTX 4070's cold D3D12 debug bake:
- no refused, forced, readmitted, discarded or failed work;
- 0 play refusals;
- the contour inside its estimate;
- the same `levels:` output as base on the light, humanoid and physics labs and on the moon.

It does not yet meet the accounting bar. At the private-resident peak, the native allocator holds about 2 GB that no owner names (`allocator-unnamed` 1.96–2.67 GB, against a baseline of 33 MB), so the slots can't bound what the bake really holds.

Next is the next round of [bake memory's open work](bake-memory.md#open-work), which the owner ruled scheduled: a diagnosis rather than a fourth design round, with the crossings stage's storage, the mesh store's write queue and contouring in chunks | lead machine, after the pause | nothing |
| health | One refused `vkQueueBindSparse` kills the Vulkan device's timeline: `VulkanQueueTimeline` sets `m_bindingFailed`, `GpuBufferMappings` holds uncertified releases until device teardown, and `RequireOrdered` throws on every later timeline signal or read. The bind and its signal are one call, so after a refusal the join's semaphore state is unknown. Needs a short design (prove completion by a drain, or rebuild the timeline) and a GPU check | RTX 2060 | nothing |
| health | `puck_world_start` builds a World with none of the caller's build properties, so a shader-compiler setting (such as the RTX 2060's `PuckDxilOptimization`, to test a kernel at -O0) can only be tried by editing `build/Shaders.targets`. The start takes named build properties from an allowed set and folds them into the build's identity. A whole build at DXIL -O0 hangs the RTX 4070 under Direct3D 12 (the frame fence never moves; no device removal), so the diagnostic level needs a per-kernel scope to be usable, and the hang itself names a kernel whose loop exits only under -O3 | unassigned | nothing |
| health | Portal plaques reach no live world: `portalPlaqueRuns` (`worlds/standard/portal.puck`) draws text only for `paintingPortals` (`worlds/gallery/painting-frames.puck`), which nothing calls, and the gallery's level-3 portals ask for a `post` plaque with no content. Wire a plaque into the portals lab so the capability is shown and checked by look; the owner held the gallery's portals without plaques for now ([for the owner](owner.md#deferred)) | unassigned | nothing |
| health | The session-cut lab is nearly black at spawn: the character is barely lit and the left wall shows streaky, blocky shading, short of the labs' "visually clean" bar | RTX 2060 | its resolve fix verified |
| health | `puck compile --validate` of the gallery takes about 21 s on the Steam Machine, most of the half-minute edit loop before any bake: find where the time goes (parse, lowering, imports compiled again) and cut it at its cause ([the iteration plan](iteration.md)) | unassigned | nothing |
| health | The views pass doubles at night: 18.8 ms mean (max 24.1) in the `gallery-quick` "arcade at night" chapter on the Steam Machine against 9.4–9.9 elsewhere, and about 12 ms against 2 at the RTX 2060's spawn by night. Find what night adds to the views pass (light count, lists or shadowed lights) and fix it at its cause | parked until a RADV machine returns to the wave (the Steam Machine is pairing with the owner) | nothing |
| health | A route's `go` point is reached by its whole distance (`WorldSeatDriver.Go`'s `IsWithin`) while every other measure the seat driver takes is planar in world X and Z (`WorldSeatDriver.Planar`). Over procedural ground an author cannot know the height under a point, so the highland's route reaches within 3 m; and on a round world the planar measures hold only near the pole, where the moon's route stays. Measure reach and steering in the body's own up frame, with the height along up bounded by the body's | unassigned | nothing |
| health | A physical device can still reach a seat the benchmark route drives, since `puck benchmark` boots with devices: a driven seat takes input only from the route | unassigned | nothing |
| health | A gamepad player in first person loses a held run whenever the reticle crosses a pointer surface: the seat's `pointer` context flips per frame, and each flip resets the seat's bindings (`WorldSeatBindings`), cancelling held actions. A context change keeps held actions that both contexts bind | unassigned | nothing |
| 4 | The cold-bake leap: the fresh debug world from an empty store in about a minute per backend on the RTX 4070. The latest quiet reading (D3D12, empty store, `puck measure`, three ABAB pairs): the fresh debug world at 66.6 s, the moon package at 74.5 s. The debug world is still above its minute. The bake's held host memory is the groups' own workspace, which [bake memory](bake-memory.md) now schedules, so shrinking that workspace is the next bake step, beside making the transition ring's fine walk proportional to the surface it crosses ([field programs](field-programs.md#the-sparse-final-lattice)). Steam Machine evidence still open: cost estimates off by 5,600× for bakes, 235× for probes and 154× for uploads; about 120 groups that bake to no crossed cell; and 24 GB of managed allocation per cold bake (`SdfInstruction[]` 4.8 GB, `RigidLeafPlan[]` 3.2 GB) | lead | nothing || 4 | The far-tier leap: a sky or window view of another world holds no full residency | RTX 2060, `p2060-sky-far-tier` | nothing |
| 4 | The Steam Machine's leap: the gallery's GPU frame on the Steam Machine (Vulkan on RADV, 1920×1080, highest quality, in-process authority) under 16.7 ms, aiming at 13. Before, at the gallery spawn, quiet, partial (the relight trails the moving sun), no verdict: `host.frames` 20.83 ms average and 24.76 ms p99, GPU-bound at 18.4 ms busy (100 %, 2431 MHz): views 6.80, surface 2.44, views-filter 2.35, resolve 2.21, views-probes 1.05, composite 0.78. The benchmark legs read 30–39 ms p50 in motion, views 9–14 ms. The plan was a coarse shading rate decided per tile in the filter pass, then motion in the sample record; it landed through the quarter gate, and the readings that follow are that mechanism's. Whole tiles held in time replace it ([frame budget](frame-budget.md#the-views-pass-holds-the-tiles-whose-inputs-stand)) and are unread on RADV. On the RTX 4070 (Direct3D 12, 2560×1440, gallery spawn, quiet), quarter rate against full: `views` 8.38 → 6.71 ms, `views-filter` flat, `surface` +0.31 ms, a net 1.36 ms. The survey restructure has landed (the rate survey starts before the occlusion phase on the existing barriers, one `WaveActiveBitOr` a tile and one tail barrier, and a `surface rate-survey` counter row). Its bar is a survey under 0.1 ms (+0.31 at frame-leap-4), read as the 4070's D3D12 surface timing at views-rate 1 and 2, the `rate-survey` counter, `puck kernel-statistics` for `sdf-world-surface` on RADV, and a Vulkan boot. The survey fails its bar on both machines: on the RTX 4070 (gallery spawn, quiet, views-rate 1 against 2) `surface` rises 0.31–0.33 ms on D3D12 and 0.27 on Vulkan while `views` falls 1.0–1.1 and 1.4, a net 0.7–1.1 ms; on RADV it costs 0.43–0.55 ms against a views saving of 0.85–1.21, with registers unchanged and no spills. The sub-tile light lists (16 lanes a tile, four tiles a filter group) are designed in [frame budget](frame-budget.md) and not built | parked until a RADV machine returns to the wave (the Steam Machine is pairing with the owner) | the lead's readings of frame-leap-5 |
| health | End-of-wave backstop sweep: deduplication and cleanup over the areas the wave touched. For each duplicate found, the lead fixes why its lane missed it (brief, skill or `puck scan`), so the sweeps can stop | a Codex or Claude lane on the lead machine | the wave's last landing |
| health | The tree-wide `puck format` sweep: thousands of C# files drift (member spacing, whitespace, named arguments). It runs once, after a Release build of the whole solution so no project goes unchecked, in a window when no lane on any machine is editing, and every machine merges it at once | lead | the wave's last landing |
| health | One rendered kernel host on Windows: the device kernel host Linux now uses replaces the D3D11 host for view and probe triggers, retiring the shared rings and the headless D3D12 export device | a lane on the lead machine | nothing |
| feature | Construction and terrain editing in play ([construction](construction.md)), started soon because it shapes the bake and renderer work (owner): the research pass across families first, then the lab on the stock path, measured. What remains is in the construction row below | lead machine | nothing |
| health | The benchmark's remaining instrument gaps: a camera that only turns never counts as moving (its windows stay put); a table with no age target never reports owed work as behind; the refill of a moved camera's windows is held to the finest level's lighting age bound, which may need its own authored bound; `partial(…)` is spelled in both `WorldMeasurementReasons.Spell` and `MeasurementState.Stamp`; a chapter with no starting pose that follows a failed one plays from where the failure left the body, and reads as a second failure | unassigned | nothing |
| health | A benchmark World follows saves in its checkout (`world.watch` is on), and a comment-only edit is not "nothing changed": it reinstalls the World (2.6 s) mid-run | unassigned | nothing |
| health | Lighting motion edge cases: an exposure keyed on the day or altitude enters the capture key (`BrightestGain`), so each capture may relight the whole window; and a light placed at a body takes its direction from the viewer, so camera parallax near a close body reads as moving lighting | unassigned | nothing |
| health | `WorldGpuTiming`'s summary comment says the adapter reader starts only for readings; `UpdateClock` starts it for the allowance too | unassigned | nothing |
| health | Two detail-transition laws from the terrain-to-trail proof, checked against the engine (unverified there): a finer level's vertices morph toward the coarser level's actual triangle, never a bilinear guess, so a tier change opens no crack; and a semi-transparent aggregate (foliage, glass, thinned scatter) keeps its optical depth across a level change, which cross-fading two opacities does not. Read whether the mesh tiers, the far products and scatter thinning hold each, and fix the one that does not | unassigned | nothing |
| health | Level of detail conserves what it replaces (after Moppe's ensemble continuity): scatter thinning (`sdfMeshThinScale`) drops copies by metres and nothing carries their coverage; gate it by projected pixels, widen survivors to carry the coverage, and give a scatter placement an aggregate rung (its density program, the variants' mean colour and cover) that the far product can hold, since the far product leaves scatter out and a distant forest vanishes. A design section first, then built on the placements' rate holds (`SdfUpdateRateTiers`) | unassigned | nothing |
| health | A distance-banded temporal instrument: the resolve's motion-compensated residual binned by depth along the benchmark route, so pop at a tier hand-over, the `farProductBelow` switch or a far-product swap is measured in motion rather than judged from stills | unassigned | nothing |
| health | The language types quantity kind and frame beside dimension (after Moppe's typed quantities): point, difference or direction, in the world, creation-local `u`, body or seam-face frame, so a cross-world offset in the wrong frame is a diagnostic, starting with the creation-local `u` open item | unassigned | nothing |
| health | Labelled seed derivation: the leaf salts (`WorldScatter` XOR constants, `shade-flow.hlsli`, `shade-weathering.hlsli`) become one `Puck.Maths` derive step with its law and its generated HLSL twin | unassigned | nothing |
| health | The cold bake is no longer held by admission; it is bound by host CPU in its own stages. On the Steam Machine (official world, Vulkan on RADV, cold), idle workers giving back their pages (`MemoryAccount.WaitIdle`) and the host pool reading resident bytes took admission wait from 17.8 s to 0, refusals from 442 to 85 and forced jobs from 222 to 37. The GPU is never held (every budget, deadline and turn hold 0) and is 35 % busy, while the workers run about twelve stages at once on twelve threads: land 362 s, crossings 242, contour 162, prepare 143 and answer 142 of worker wall in a 97 s bake. So the bake's seconds move with the CPU cost of landing, crossings and contouring per group: construction's tile refusal and height grids, and the bake leap's per-axis lattice and sparse index, are where the time is; the cost estimator is right on its merits but moves no bake seconds here. `land` is simplification: the planar merge (`SdfMeshPlanarMerge.Merge`, linear in the contour's triangles, about 43 million on the official world) and the level chain (`SdfMeshCollapse.Levels`, up to eight levels of up to 48 passes each, from the 18.9 million triangles the merge leaves); uploads and the store write are outside it. So `land` falls at least in proportion to the triangles tile refusal and height grids remove. Later levels keep 1.40, 1.38 and 1.38 million triangles summed over every mesh, and a level that keeps more than 75 % of the one before is dropped only after paying its passes (`KeptShare`), so stopping the chain before such a level may cut `land` without waiting on construction. The bake report now times `merge` and `collapse` as separate stages and prints the `sdf.collapse.*` totals in its done line, `dropped-passes` among them (the passes paid by levels then dropped). A dropped level's collapses stand, since the next level continues from them, so stopping early changes every later level and is judged on those totals and the mesh, not on time alone. A level stops after the pass whose projection of its remaining passes shows it will end above `KeptShare` (`Collapser.Short`, counted as `stopped`); on CPU bakes of official-world creations that halved `dropped-passes` and moved the kept levels by a few triangles either way. Remaining: read `collapse`, `dropped-passes` and `stopped` at the next cold bake, and the census of owners at the bake's peak | lead machine | nothing |
| health | Two instruments disagree on quiet: `bench startup`'s lease stamp read quiet while the World's own bake line read no verdict (a file indexer used 44.8 s of CPU during the bake). The bench's provenance takes the World's own verdict when the two differ, and the lease watches the whole run, not only its opening | unassigned | nothing |
| health | The `let` division's readings: re-record the hashes the one-arithmetic change and its follow-ups (deferred no-value lets, collection elements carried into kinded places, the inferred kind that holds its value) moved (`puck test --reproduce`: chess, the board-games labs, the gallery, the game station, the learn panel, `rising`) and measure compile time on arithmetic-heavy documents, since a let now folds at each use | lead machine | nothing |
| health | One multivariate cost estimator (owner: multivariate statistics should pay off heavily): `RobustDecayedRegression` in `Puck.Maths` prices the bake through `SdfGpuWorkRate` ([the bake's price](system-map.md#the-bakes-price-and-what-the-gpu-measures)). Remaining: a cold bake before and after on the Steam Machine judges it by the bench's estimate percentiles, admission wait and refusals; then probes, uploads and host admission move onto the fit, each with its own features | lead machine | nothing |
| health | The Linux memory walk classifies no mapped views (`regions=0`), so `host.memory` prints no `walk-mapped-by` or `walk-mapped-largest` there, and memory outside the account (tmpfs, the runtime's double-mapped code) can only be read by hand from `/proc/<pid>/smaps`. The walk should read `smaps` as the Windows walk reads `VirtualQueryEx` | lead machine | nothing |
| feature | Construction's surface-edit door (order step 5) built as one mechanism with the frame leap's change record (`GpuChangedRows`): an edit's padded box is one more kind in that journal, with a cursor for each reader (lighting, the distant shadows, navigation's `TryDifference`, the bake's dirty set), replacing the whole install an edit takes today (`WorldInstallKind.Full`) | lead machine with the Steam Machine | `resolve-leap` landing |
| health | An author edit rebuilds whole categories: one prototype change rebuilt the world's solids, add-ons, population and input (`WorldDocument.Products`). An edit rebuilds only what it changes, measured as an edit's time to show | unassigned | nothing |
| health | The upstream reports are the lead's (owner): every page under [upstream bugs](../upstream/README.md) made ready to file, with its version, hardware and the smallest reproduction (the NVIDIA Vulkan page has none of the three yet), each checked again on current drivers. Filing stays the owner's | lead | nothing |
| feature | The construction lab stands (`worlds/debug/labs/construction.puck`): placing on sockets, cutting and filling, undo and redo through the authority, and per-product install timings on `[world.products]`. Modules on different sockets refuse an overlap when their socket asks for clearance. Remaining: a held module's ghost needs a seat-local presentation placement the engine lacks (the lab shows the target lattice instead); the edit-cost readings split by consumer, taken by the lead in a quiet window; a remote seat placing and digging through the lab's visitor grants, and `world.undo` from a peer (Steam Machine) | lead machine | nothing |
| health | A channel argument takes only a literal or a name (`ExpressionSpelling.ArgumentWord`), so a closed integer expression refuses: `board(mask, row, 6 * check.sign, 6 * check.sign)` under a `for` that binds `check` says "a channel takes names and numbers here". Fold a closed integer expression to its literal before the channel spells it; chess's check rules list each side's codes until then | unassigned | nothing |
| perf | A compile that records kept evaluations costs about four times one that does not: ten thousand `celMaterial` rows compiled in 17.7 s with 2.1 GB allocated while recording, against 4.2 s and 345 MB with `--profile` (no kept evaluations), on the RTX 2060 machine. Every edit re-records what it reaches, so the recording's cost is the edit loop's. Find what recording allocates (the binding notes, the digests, the record encoding) and cut it at its cause | unassigned | nothing |
| perf | `puck compile --profile` on the official world puts 23 % of its 30.4 M evaluation work in the cel look: 2,875 `celMaterial` calls from `galleryCel`, each about 2,450 units in `celPaint` and `inked` themselves, though their two shade templates expand only once and the row stores only a program key. Read what each call pays (the shade lowering's cache key, `WorldShadeLowering.CacheKeyOf`, evaluates every argument of each program call) and make a repeated material cost what it means | unassigned | nothing |
| perf | A template's `let` read from a scope that binds loop locals is memoized in that reading scope (`DocumentScope.MemoFor`), so reads from two such scopes evaluate it twice: `gameStationPanels` still runs 24 times for 12 stations in the official world (2.4 M of its work), each station's `let panels` read from the station loop's scopes. Keep a template invocation's lets in one memo for the invocation, whatever scope reads them. `puck compile --profile` lists only functions: templates should enter the profile too | unassigned | nothing |
| perf | Field state travels as runs by field ordinal (`WorldFieldChanges`, a per-stream `WorldFieldCatalog`), the authority's own runs apply once in a process (`WorldFieldImage`), and the scatter restores and restamps only the cells a delivery moved. Owed: the readings that judge it at the waystation's 8,000-cell runoff grid against the build before it (encoded snapshot bytes per tick, `WorldBootWork.SessionCellsDelivered`, the `fields` and `stream` steps of `[world.scatter] long update`, frame-thread delivery cost; the grid cost about 0.65 ms apply and 0.37 ms copying a tick on the 2060 before), and `WorldFieldEmitter.PrepareFrame` still re-sums every column of a height field whose row moved where its journal names the moved cells. | 2060 machine | nothing |
| perf | The bake's band (`SdfLatticeBand`) still leaves two tables spanning the volume: the fine sign cache (`SdfSampledLattice.FineInside`, two bits a place of the whole virtual fine lattice, 16 bytes a coarse cell at a split of four and 128 at eight, priced in the refinement's peak as `VolumeBytes`) and the crossing marks. Key the sign cache by the band's kept blocks, as the per-cell tables are, once a reading shows the extra index arithmetic on `FineInside` does not cost more than it saves. A stage counts a stage nested in it once (`SdfMeshBakeReport.StageTotals`), so the final lattice's plan (`PlanRefinement`), which the last slab's answer runs, is counted in `prepare` alone; readings taken without that count the plan in both `answer` and `prepare`. The band reads a sample through one address a block with no branch (`SdfLatticeSamples.Reader`), and the plan reads a line at a time and tests its cheapest conditions first. Offline (`puck mesh audit --cpu` of waystation's ground, crest and ridges) the plan and `prepare` now take about half the dense lattice's CPU with every product unchanged. Owed: the quiet cold waystation bake on the 2060 against the dense build before the band, read with the nesting fix on both sides. A stage's CPU counts only the thread that ran it, so a forked stage's helpers (`PrimeSigns`, the contour's placement) go uncounted and `crossings` moves with how much of its fork the helpers took: count the helpers' CPU into the stage that forked them | 2060 machine | nothing |
| perf | `FieldLattice.StepDiffuse`, decay, flow and transform sweep every cell every tick (six bounds-checked reads into an `Int128` and a software half-even division a cell, about 80 ns a cell on the 2060), and `DivideRoundHalfEven` duplicates `Puck.Maths` rounding. Skip quiescent blocks exactly (a block whose stencil saw no write last step at an unchanged rate writes nothing), take the interior's count-six case in `long` under a proved bound, and round through `Puck.Maths`; hashes stay bit-identical | unassigned | nothing |
| perf | Step a field a recipient sees whole on the recipient from its inputs, under the rules in [the decision](../decisions/state-and-language.md#a-field-a-recipient-sees-whole-steps-on-the-recipient): explicit closed per-tick input records (cell writes, coupled cells and amounts) in authority order, the mode chosen by disclosure and gated on equal step identity, block hashes and block corrections, no stepping ahead, tick jobs only, resident regions only | unassigned | the field-run delivery and quiescent-block stepping rows |
| perf | The probe trace's runtime path still walks the CPU triangle hierarchy: the coarse levels' sheet test asks `SdfMeshIrradianceScene.TryNearestSurface` once per hit texel of every traced probe (`SdfMeshProbeDepth.Surfaces`, called from `SdfMeshIrradiance.Process`), and placement asks it once for each probe whose centre is not clear, for its pushed trial (`PlaceBatch.Place`). Answer both on the GPU beside the trace (a nearest-surface walk of the scene words the trace already binds, its distance and wound normal written beside the hit words), then release the CPU scene's retained geometry (`Geometry` mesh holds) from the runtime path and keep it only for the CPU reference trace and the collider correspondence diagnostics (`WorldDiagnosticMeshQuery`). The field cannot answer these: the trace scene holds authored-mesh draws no field entry covers (`SdfFieldEntries`), and its coarsest tiers stand up to `SdfMeshIrradiance.TraceError` off the field. A thread-time sample at the waystation puts the probe worker's `SdfMeshIrradiance.BatchTraced` at about 18 of 25 sampled seconds, a core continuously, beside the bake | unassigned | nothing |
| perf | A new shading program takes about 30 s of out-of-process `dxc` plus 4-8 s of pipeline creation while the interpreted fallback costs about 290 ms a frame on the 2060, and `SdfShadeKernels.Plan` splices each program into whole views, glass, binned and particle kernels. Compile through the `dxcompiler` already loaded in process (`DxilInterfaceReader`), tier a new program's kernel (`-O0` first, `-O3` swapped in behind it, as a JIT tiers), and separate the stable reconstruction and lighting preparation from the program's own evaluation so a program compiles only its part | unassigned | nothing |
| perf | Views records every bin's jobs for the worst case and every owner's jobs, writing zero group counts for unused ones (`SdfShadeDispatch.BuildBins`, `RecordIndirect`), 58 indirect dispatches over 8 pipelines with about 1.9 ms that does not scale with render scale, and tile owners are a 30-bit hash whose collisions keep extra groups alive. Issue only the jobs that exist (D3D12 `ExecuteIndirect` with a count buffer; on Vulkan a persistent dispatch per pipeline pulling tiles) and give programs exact dense handles. Reflections now trace and answer only the render tiles their survey lists (`sdf-world-views-reflections-tiles.comp.hlsl`), and the answer runs at 96 registers in a kernel of its own (`sdf-views-reflections-stage.hlsli`); what is left is the tracing kernel's march, which holds 128 registers on RADV whatever the footprint read or the entered-face test costs, so its steps run at 8 waves. The resolve (2.2-2.8 ms at full 1080p) has no cheaper identity path: a complete stationary window shows its history exactly only where this frame's phase gather equals the stored phase, which the tile fill and the 3x3 gather must compute first, and no pixel is stationary while the camera moves (`SdfResolveStillTravel`), so its cost is the fill and the reprojection. Fusing the reflection answer into views would save one 8-byte-a-pixel write and read but carry the answer's 96 registers into views kernels already at 168 to 256 | Steam Machine (its kernels) | nothing |
| perf | Disclosure filters and encodes every changed cell per recipient (`WorldDeliveryRows.Advance` asks `Discloses` per cell; `EncodeSnapshot` per sink): recipients whose views answer alike should share one filtered, encoded payload, decided per field run, so the authority's cost follows disclosure classes, not sessions | unassigned | the field-run delivery above |
| perf | The bake's collapse walks every place and sorts candidates each pass (`SdfMeshCollapse.Collapser.Pass`) and `Partition` sorts three times per split: keep an ordered frontier updated only by the candidates a collapse invalidates, and select the median with a total tie order and stable-partition once | unassigned | nothing |
| health | A group camera reads each member's `bodies.scale` through its own `WorldStateLease` (`WorldGroupAnchors`) and never releases a lease when a body leaves the group; the stamp census binds the same leases for the same read (`WorldBodyStampCensus`). One per-body scale reader should serve both, released with the body. `fitGroup` on a camera whose anchor is not a group does nothing, unrefused: the rig compiler, which knows the camera's anchor, should refuse it | unassigned | nothing |
| health | `seat1: player.join 2` is refused in a `puck test` world ("cannot join slot 2", `PlayerCommandModule.Admission`), so the strikes lab seats its second walker with `seatActivation [Eager, Eager]` instead. Unconfirmed whether the refusal is right: read the admission's rule for a test world's second seat and fix whichever side is wrong | unassigned | nothing |
| health | The browser engine published without ahead-of-time compilation cannot host the language engine: the Mono interpreter stops at "NIY encountered in method Parlot.Scanner:.ctor (string)" (an assertion in `interp.c`), so the portal's three source-workspace and language-server tests fail on such an engine, while the shipped AOT engine compiles that method. With the interface runtime's tables it dies while loading as well, at "NIY" in `Puck.Assets.CompileInputs`'s static constructor (reached from the browser workspace's module initializer through `WorldCompileSession.Shared`), so a non-AOT engine runs no table at all. Minimize it to the construct the interpreter lacks, record it in [upstream bugs](../upstream/README.md), and decide whether any Puck path still needs a non-AOT browser build; if one does, avoid the construct at its cause | unassigned | nothing |
| later | Portals from the gallery to the labs (the owner's ruling) | the owner, pairing with agents | world linking |
