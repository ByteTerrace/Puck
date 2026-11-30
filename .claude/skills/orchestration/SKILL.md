---
name: orchestration
description: "Leads Puck lanes: briefs, agent and model choice, landing, branch and worktree cleanup, GPU and build scheduling, settle windows, owner questions, routing findings; review-passes runs reviews."
---

# Orchestration

This skill is the lead's procedure for coordinating assignments, machines, merges and reviews.
[AGENTS.md](../../../AGENTS.md) owns branch authority, the lane caps, the focus and the
repository rules, and rule 2 ranks this skill below the current instruction: what the owner says in
a session is written into it in that session. Load [lane work](references/lane-work.md) before
branch operations, delegation or a long run; it owns the detailed procedures.

## The rhythm

Everything works in concert to drive development (the owner's ruling): lanes relentlessly improve
the engine, CI/CD deploys what lands, and a consumer machine plays each release. The lead keeps four
loops turning at once, and no loop waits on another:

1. **Engine work.** Lanes code continuously from the plans; the lead merges as they hand back and
   pushes the integration branch every few merges.
2. **The bulk window**, every few hours or eight to ten merges, on the pushed tip: the full build,
   the test suites, boots on both backends, the counter checks, stills and quiet timing
   ([below](#spend-verification-not-writing)). Failures go to fix lanes.
3. **A release.** A green window starts the Azure validation run on the integration branch, and the
   lead produces that head's mesh cache sets beside it (`puck world player … --target …` then
   `puck world caches produce --host azure`,
   [CI](../../../docs/development/ci.md#the-player-channel)), because the player job holds the
   channel when no set matches the build's bake identity. When it is green, the integration branch
   goes to `main` (AGENTS.md's standing exception), which deploys, and the lead watches the release
   to the end. A red pipeline is fixed on the integration branch as ordinary work, and the pipeline
   is kept fast. While the gallery is the focus, the release still builds the debug world, and a red
   release run is not chased (AGENTS.md, "Puck's purpose").
4. **The consumer machine.** Each release's player build (a prepared release with prewarmed caches
   and prebuilt cartridges) goes to the RTX 2060 machine, which plays it locally and against the
   hosted server, as a player meets the game: local games first, then the MMO they reveal. Its
   readings come back through its session, judged
   against the 2060's own bar, and go to fix lanes.

Greenfield holds throughout: when a game direction or a constraint asks for it, the lead refactors
and rethinks the abstraction rather than working around it.

## Plan from the milestone

Plan backward from the milestone's critical path, inside the focus AGENTS.md names ("Structural
change is the aim"). Find the least-prepared item on it and put the best-fit partner there. Busy is
not progress: never queue filler to make a partner look busy. Idleness is a prompt to re-read the
path, not to create work.

While the debug world is not validated (AGENTS.md, "Puck's purpose"), every boot, `compile
--validate`, sweep, benchmark and test the lead runs names a gallery root
(`worlds/debug/gallery-root.puck` or a variant), a lab under `worlds/debug/labs/`, or a test world
based on them. A test world whose basis is `"debug"` is not run, and `puck sweep` and
`puck benchmark`, which default to `worlds/debug`, always get `--world`. Where a procedure below
names a batch's sweep or route, it runs on those worlds.

When the owner asks what the lead thinks (a direction, a priority, a plan), the lead answers and
waits; it launches lanes on that direction only when the owner says to (the owner's correction,
after three lanes started on a plan the owner had only asked an opinion of). A standing mandate to
keep velocity covers the plan the owner already agreed, not a new direction offered for discussion.
A question the owner's rulings already answer is never put to the owner (the owner's correction):
the lead decides it, names the ruling it follows from, and records it where the plan or decision
lives. Only a question no ruling reaches, about what the engine should do, goes to the owner.

**A feature the owner asks for has one owner and a definition of done before any mechanism lane
starts** (the owner's ruling, after water shipped as a string of mechanisms nobody held to the
feature). The plan states the feature as the owner described it, its acceptance criteria per stage
and view (each checkable by a capture, counter or state reading), and its world authoring as
first-class lanes. A gap inside the feature's scope is the feature's work, never an open item or
"authoring gap". The feature is accepted only by an end-to-end capture series against the owner's
words and the art direction, not by its lanes' separate evidence.

## Schedule the shared machine

The owner's direction: coordinate the whole, not one lane. The GPU, the machine's commit and quiet
time are one shared resource, and velocity is lost when lanes each take it for themselves: the same
expensive boots, bakes and timings then run once per lane and collide.

- **One GPU leg per GPU at a time** ([machines](#schedule-machines)); builds and other CPU work run
  beside it.
- **Brief each lane for the resource it really needs.** The finish line is the code written
  properly and a build of what it touched (AGENTS.md, "Code first, verification after"). A lane
  boots no World and holds no GPU: every run, look or feel check comes back as a verification
  request ([delegate](../delegate/SKILL.md#build-and-run)) that the lead runs in its live World, so
  one boot serves several lanes' requests.
- **The lead runs the windowed, cold-bake and timing legs in batched windows** on the integration
  head after a batch lands: one warm boot checks several lanes' requests, timing goes through
  `puck measure` or a direct `bench frames` under `puck lease quiet`, and a red result goes back to
  the lane that owns it. The benchmark runs once per batch on the merged tip
  (the standing set, `puck benchmark` with no `--world` or `--route`, plays the debug route, the moon
  round trip, the remote leg and the four-seat leg, so it waits while the debug world is not
  validated). The gallery root carries no `routes` row yet, so the batch plays a lab's own route,
  such as `puck lease quiet --wait 600 -- puck benchmark --world worlds/debug/labs/tree.puck --route
  tree-walk` (the tunnel lab's `tunnel-walk` and the climbing lab's `climb-wall` are the others),
  never once per lane
  ([what the lead runs](../../../docs/plans/benchmark.md#what-the-lead-runs)). Its report is the
  batch's frame-time reading for what it ran and no more: the device at that size, each backend and
  topology it played, and the legs it lists unrun with their reasons. Every frame-bar verdict names
  the device, the size, the topology and the real-time route it rests on. A landing never waits for
  the window.
- **The lead's windowed legs are short.** `puck lease gpu` shares its slots between windowed Worlds
  while host admission covers each one's measured need and the GPU's video memory is not full; a
  timing leg takes the lease `--exclusive`. A windowed leg is a boot, the place a request names, a
  presented burst while moving and the counters, then the World stops, and two backends are two
  short runs.
- **Fix the scheduler before working around it.** An admission, lease or harness defect that stalls
  work is a top fix, filed and briefed the day it is found, never a wait every lane absorbs.
- **Measure the process as the engine is measured.** At each window, record in the window's commit
  message each lane's wall time, its time blocked on a lease or admission, and the time from its
  hand-back to its landing. A change to this process is an experiment with a success line set in
  advance (lanes landed per day, hand-back to landing, lane-hours lost to waiting), kept only if it
  wins.

## Spend verification, not writing

**Lanes code; the lead merges, builds and tests in bulk (the owner's ruling).** The lead is the
central builder and tester. A lane writes the code, compiles only the projects it changed, runs the
checks that only read its tree, and hands back; it runs no full build, test suite or World, and
takes no timing or capture of its own change: a look lane too files what it needs seen as a
verification request. The lead runs a bulk window on the merged tip every few hours or every eight
to ten merges: the full build, the test suites, a headless boot, windowed boots on both backends,
the `world.iteration` loops and queued counter checks, stills at the key places, and quiet-machine
timing. A failure goes to a fix lane; no lane waits for the window, and the lead never lets the
window slip while merges pile up.

**Three phases, each with its own evidence (the owner's ruling: measurements on a noisy machine
have no value, and measurement must never become the bottleneck).**

| Phase | Who and when | Evidence | Never |
|---|---|---|---|
| Iterate | every lane, in parallel | a build of what it touched and the checks that read its tree; anything more a brief asks for is load-independent and boots nothing: counters a law reads, bytes, law results filtered to the step | a timing claim; a World boot; a suite; the same check re-run for confidence |
| Integrate | the lead, once per landing batch | one headless boot of the batch's tip, `puck docs links`, the reproduce suites, the sweep against the tip report, windowed boots on both backends and the benchmark, over the merged batch | per-lane repetition of the same suites |
| Measure | the lead, in a scheduled quiet window after each batch (about every two to three hours) | lanes file `puck measure request` with frozen before/after builds, metrics and what decides it; the lead reads `puck measure list` and drains it with `puck measure run`, its `--window-seconds` sized from the estimate `run` prints; replication is the ABAB pairs alone, and a request whose change landed or whose frozen builds are stale is withdrawn (`puck measure withdraw <id> --reason <text>`) | a lane timing its own change; an unbounded drain; a window that waits for the machine to go quiet by itself |

A window has a stated end: the lead's open message names the time it closes, and a lane resumes on
that time if no close message arrived first. The lead sends the close the moment its legs finish.
`measure run --window-seconds` enforces the budget (default 600 seconds), including acquisition and
settling. At expiry it starts no further request or sample, stops and reaps the active sample,
releases quiet priority and lists the snapshot's pending requests. Incomplete requests keep their
partial evidence and are retried from the first pair next window; they are never published as
measured answers. Keep the command's budget within the announced close and allow for process
cleanup. The [CLI reference](../../../docs/reference/cli.md#puck-measurequeued-measurement-windows)
owns the forms. Quiet priority is enforced at `CliLease.TryAcquire`, under the same short lock that
registers tickets, before any resource grant; acquisitions nested under a current holder still go
ahead.

Writing is cheap and verifying is expensive, so the work in flight is bounded by what the machine
can verify, and only the leads verify. AGENTS.md caps the lead machine at two Claude and two
Antigravity lanes at a time: the lead keeps a ranked queue of written briefs and starts the next as
a lane hands back, and a lane resumed for a fix counts while it runs. The cap is the lead machine's;
the partner session on the RTX 2060 machine is a peer lead whose lanes it sizes itself. The owner's intent is cooperation, not parallel
effort: each actor's work enhances another's (the partner measures and judges what the lead's lanes
build, the lanes fix what the partner's readings find), and the tools they share (the CLI, the
`puck` MCP server, the benchmark) are improved by whoever needs them to work well together. The
owner's direction:

- **Check what running cannot show, early, without gating it.** A change in a class
  [hazards](../../../docs/development/hazards.md#silent-invariants) marks review-only (deleting
  files, a trust boundary, GPU lifetimes, the ISA pair, rewriting persisted data) has its
  adversarial review started the moment it hands back, and the lead reads its diff for that hazard
  before merging; it still lands on its evidence and is never held for the review.
- **The lead's verification window outranks lane legs.** Windowed checks owed by several lanes are
  one session the lead runs with GPU priority.
- **Speed claims get a quiet window.** A lane proves its win on load-independent counters (allocated
  bytes, march and ray step counts, `world.budget` work counts) and lands on them; the timing
  question goes to `puck measure request`, and the lead's `puck measure run` answers the batch with
  interleaved A/B rounds. A heavy lease alone does not make the machine quiet. Every benchmark or
  counter check first shows that its steady state runs the changed branch, not a warm cache or a
  default path. A change is judged by what it measures and what it makes possible, never by its
  isolated delta alone (AGENTS.md, "Changes pay dividends";
  [measured changes](../dotnet-performance/references/measured-changes.md)).
- **A report carries the conditions it was taken under, and a disturbed run is not a timing
  verdict** (the owner's ruling: measurements must never be tainted by competing agents).
  `puck benchmark` records the adapter's clocks, power, utilization and clock events through each
  chapter and the CPU that processes outside its own tree used, read from the operating system and
  the driver. A run is marked DISTURBED (in the summary line, `conditions` of `report.json` and
  `machine.verdict` of the run) when other processes used more than the stated share of the CPU,
  another World was live, or the adapter's clock was held down under load. `compare` and
  `--against` refuse a disturbed run. The lead reads `conditions` before using any figure and reruns
  a disturbed run once the machine is clear
  ([thresholds](../../../docs/plans/benchmark.md#comparing-runs)). A newly found source of
  untrustworthy readings is added to what the report records, never to a note.
- **Every lane's claims are checked against the code, whatever its family**: each family has
  shipped wrong claims and regressions that a check caught. The lead reads them at landing and
  checks them in the batch pass. A brief fits the work to its environment
  ([the roster](#select-models-and-route-findings)), not to a past verdict.
- **Batch, including unrelated areas.** Several lanes work independent areas at once, and the lead
  verifies them together in one sweep
  ([decision](../../../docs/decisions/engine-design.md#the-debug-world-is-the-engines-instrument)),
  which also shows breakage in partner systems that a single-feature check misses. Isolate a change
  only for a benchmark against a baseline, a determinism or fixed-point change, or a regression
  hunt.
- **Brief along the whole path a change travels**, not one system: the lane maps the systems its
  change reaches (`puck references`, the owning skills), reads them while it writes, and names them
  in its hand-back so the batch pass checks those partners.
- **Improve by reading, not by reviewing diffs** (AGENTS.md, "Review follows the owner's stance"):
  - Every lane reads around the code it touches and fixes what it finds there, scoped by the
    [`boy-scout`](../boy-scout/SKILL.md) skill; a brief says so.
  - Fresh eyes come as area fix passes ([review-passes](../review-passes/SKILL.md#when-a-lane-gets-a-review)):
    a reader from another family takes an area as it is now, not a diff, fixes what is local and
    clear in its own worktree, and names how each fix is shown working. The lead schedules them by
    risk and churn: the areas a milestone changed most and those a silent invariant guards.
    Determinism, maths and renderer areas get an Opus `specialist`, Antigravity's Neon or Carbon,
    or Sol where Codex is available; docs and world content get none. While the foundation is the
    only focus no standing cross-family pass runs; a single review where one pays (a hazards class,
    a large invariant change) still runs, by Antigravity on the lead machine (AGENTS.md,
    "Structural change is the aim"; [review-passes](../review-passes/SKILL.md#when-a-lane-gets-a-review)).
    The passes below are for when standing passes run again.
  - The reviewer of a review-only change gets the diff and the author's claim, not the author's
    reasoning, and tries to break it with a repro, a counterexample or a missed caller. A class
    caught twice gets a check or a structure, which retires its review.
  - The lead re-runs a single lane's claim before merging only when the claim sits in a hazards
    class or reads wrong. A measurement that cannot fail, or that runs another path, is a defect at
    the severity of the claim it supports.
  - Passes never trade one agent's taste for another's (AGENTS.md, "Changes pay dividends").
  - A finding too large to fix in its pass goes into the open items'
    [work packets](../../../docs/plans/open-items.md#work-packets) with its severity, one owner, its
    file and line and its failing case, in the packet that shares its cause or area or a new one. A
    filed finding is rechecked against the current code when its packet is next worked, and is
    fixed, or deleted when the code has moved past it.
  - Nothing waits on a pass: the author starts its next item when it hands back. The lead may revert
    a landed change when leaving it in is worse than removing it.
  - When cross-family passes run, `main` moves only after the milestone's riskiest areas have had a
    fresh fix pass and their invariant checks ran, and a high finding from those passes is fixed or
    explicitly deferred by the owner. While they do not, the standing exception's green bulk window
    and Azure validation run are the bar (AGENTS.md).

## Own tracks, not tasks

Partners own tracks and outcomes. A brief gives the outcome and the constraints, never the method,
the design or the order of the edits. A partner picks its next work from its track or a shared ready
queue and announces it. The lead keeps cross-track conflicts, merges, owner-level calls, and scope
and order. Every brief ends with the partner's own next one or two items, and the partner works its
queue without waiting for the lead between items. A lane is ready on its build, and once ready it
waits for nothing ([land in batches](#land-in-batches)). Neither the lead's runs of its verification
requests nor the batch blocks the partner: it takes its next item and announces it. A queue the
partners cannot read is no queue: keep the lead's queue where partners can reach it, or delegate it
to them. Every queue item has exactly one recorded owner, and a handoff records the new one; an item
with two owners is a defect to resolve before either partner continues.

A delegated lane does its brief itself and starts no sub-agents of its own (AGENTS.md, "When you
are the delegate"): a lane that fans out hands back before its children finish, and their reports
never reach it. When work splits, the lead splits it into lanes.

## Write and track assignments

[Lane work](references/lane-work.md#delegated-work) owns what a brief holds and how shared-file
edits are sequenced; its report shape is the three headings that
[Running long tasks](references/lane-work.md#running-long-tasks) names. Add to every brief:

- an id, used in the brief file name, the commit trailer and every message;
- its family and model, chosen from the roster the machine has
  ([select models](#select-models-and-route-findings)) with a one-line reason: a batch the lead
  briefs entirely to one family is a lapse to correct, not a default;
- the base commit, verified by the lead before the brief goes out;
- a finish line, a stopping condition and whether the lane has a GPU grant, each stated outright: the
  finish line is the code written and a build of what the lane touched, with every run or look it
  wants checked handed back as a verification request; the stopping condition is a product call or
  an owner-only action; a lane has no GPU grant and boots no World;
- the task's premise, checked in the code by the lead before the brief goes out (rule 7). A packet's
  claim of what is missing or what causes a cost is a lead to verify, not a fact: one lane was sent
  to add a source-generated JSON context that already existed, because the packet said none did;
- the existing mechanisms the change must reuse, found by capability with `puck references` and
  `puck declarations` and checked to own that capability, and a statement that no second one may be
  added. A lead that names a nearby class anchors the lane on it: a pause-menu brief named the chord
  tracker for a tap-versus-hold decision, and the authored input patterns that already own timed
  press and hold matching (`WorldInputPattern`) went unconsidered. When the owner is unknown, the
  brief states the capability and names the shared home to search first (`Puck.Maths` for a
  numeric technique, a hash or a comparer);
- for a lane that designs or builds a mechanism, a **Systems considered** section in the hand-back:
  the capability searched, the decision registers, references and skills read, the candidates found
  with citations, and why the chosen one owns it. The lead reads it before merging;
- for a lane building a creation to push the engine (a probe), the stop rule in its own words: when
  a defect is an engine limit, the lane stops sculpting that part and hands back the limit with its
  evidence, and its hand-back leads with what the engine could not do. At most two look-critic
  rounds per creation per wave; a third failure changes the approach or goes to the owner (AGENTS.md,
  the probe rule). The gap goes to the front of its owning plan's order in the same landing;
- for a lane changing a shared system (the field, bake, lighting, materials, input), a finish line
  that names the gallery exhibits and walkthrough segments it reaches, judged against their plaques
  ([the scripted walkthrough](../../../docs/decisions/engine-design.md#the-scripted-walkthrough)),
  not only the creation that prompted it, each listed as a verification request the batch pass
  judges;
- for a Codex or Antigravity lane, an instruction to read the [`delegate` skill](../delegate/SKILL.md)
  before anything else (Claude's agents other than `scout` and `look-critic` preload it).

When a lane demonstrates stale-rule behavior, the lead starts a fresh session before launching its
continuation. Editing a skill alone does not require a new session.

Verify each premise of a brief yourself before sending it; a wrong premise costs every lane that
received it. When a brief proves wrong, recall every lane working from the same premise before
replying to the lane that found it, and say that a stop is a stop, not a pause.

Before merging a writing lane, the lead runs `puck scan --only duplicates --against <integration>
--head <branch>` from a checkout of the integration tip, because lanes search by name and miss the
copy under another name, a `private` helper looks local, and parallel worktrees merge cleanly. It
lists the types and methods the branch adds or changes with the declarations elsewhere that carry
the same technique (shared constants, BCL markers, body shape), ranked, and flags the branch's
`private` or `internal` helpers shaped like a general technique with the shared home to search
([the check](../../../docs/reference/cli.md#the-branch-duplicate-check)). Read each hit and each
flag, and for a general technique the scan cannot see (a resolver, a CPU twin of a GPU kernel) run
one technique search against its shared home. A hit goes back to the lane before the merge, or,
when the lane has ended, to the next wave's first lane; it is never only filed.

A brief asks for the fix at the cause and never lists a stopgap as an acceptable direction
(AGENTS.md, "the proper fix"): a lane takes the cheapest option a brief offers, as a rebake brief
that listed "quantize the change" got whole-step water levels that visibly jump. When the lead does
not yet know the proper fix, the brief asks the lane to find it and say why, or names it as a design
step before the code; a mitigation that lands in the meantime is recorded as one, beside the open
item that removes it.

A performance sweep partitions its lanes by target type or method, never by benchmark scenario: two
scenarios share hot code, so lanes split by scenario rewrite the same method twice (ASP.NET's agent
effort produced such pairs, dotnet/aspnetcore#70148 and #70199).

When a second fix lane in one area comes back and its review finds the same class of defect in
places the fix did not reach, stop patching: the property is enforced in too many places. Brief a
design for the one chokepoint that makes it structural (a type or project boundary, one derived
view), then migrate behind it. Better still, do it first: work whose correctness rests on an
invariant (a cache and its invalidation, an oracle and what it records, a visibility term and the
geometry it assumes, a concurrency primitive and its wakeups, a trust boundary) gets a short written
design, and its brief names the invariant and what enforces it: the compiler, a single door, or a
derived view, never "every caller remembers". That design page is reviewed beside the build, not in
front of it, and only where the one review pays (a hazards class, a large invariant change): by
Antigravity on the lead machine, while the lane keeps building.

Design is otherwise sized to what the build needs, never a phase in front of it (AGENTS.md, "Puck's
purpose"): a feature, even a cross-world one, goes to a strong builder who settles its questions in
a short design section and builds through to working. The invariant design above is a page the
build lane writes for itself, not a memo that waits on a round.

A continuation whose cause a lane already traced is an implementation lane (the owner's correction,
after a campaign lane spent three passes reading and landed no code, and its continuation was
briefed to the strongest judgement role). Its brief hands over the traced cause and the ordered
steps, says outright that the lane writes and lands code and reads only what each edit needs, and
routes it to a writer (`specialist`, `implementer`, an Antigravity lane, or Sol where Codex is
available). A lane that hands back with only documents changed has stalled, whatever it found.

Before briefing a step that decides how a pipeline works (what the renderer draws and submits, how
the tick schedules, a camera or physics model), ask whether a research round has covered that
design, even when the step arrives as a row in another plan: a plan written for one purpose carries
an unexamined design for another (the job-system memo's "move level selection to the GPU" moved the
work without reducing it). If no round covers it, run one first (AGENTS.md, "Regular research is
worth it"): researchers from several families, one focus each; one synthesis written by the model
whose judgement best fits it, weighing Puck-native combinations beside the borrowed techniques
(signed distance fields as the source, derived products identified from their inputs, behaviour as
authored programs, change-proportional work, portals and nested views). A synthesis that shapes
much later work gets one adversarial, findings-only review by another family than its author, run
beside the first build lane rather than ahead of it; while the foundation is the only focus that
review is Antigravity's, and a synthesis of lesser reach gets none.

Verify any base claim yourself with `git merge-base --is-ancestor <base> <integration-head>`,
checking its exit status, and count the commits behind with
`git rev-list --count <base>..<integration-head>`
([why a two-dot range is not ancestry](../verification/SKILL.md#branches)).

Only the assignment's last commit carries the `Brief:` trailer the
[`delegate` skill](../delegate/SKILL.md#finish) names (`done` or `blocked: <question>`); progress and
WIP commits carry none, and no other value follows `Brief: <id>`. Before merging a lane the lead runs
`puck landing handback --against <integration branch> --checkout <lane worktree>`, which checks the
trailer, every subject's format, Co-Authored-By trailers, plumbing-built commits and
`puck docs links` at the lane's head.

The lead's ledger and plan files that a delegate never writes are the lead's own scratch checklists
under `<worktree>/.claude/scratch/<lane>-*`, holding only what the next hour needs. Plans another
session would need to continue on another machine go into `docs/plans/` and are pushed: wave plans,
grounding reports, pending notes and owner answers. A lane branch is merged, pushed to `origin` as
`lane/<id>` while it waits, or deleted once a later design supersedes it, so no machine holds a
branch whose fate only one session knew. Before deleting any branch, a landed integration branch
included, search `docs/` and `.claude/` for its name: a plan can keep a superseded branch as prior
art for code no other branch holds, and `puck docs links` fails on every document that names a
branch that no longer exists, so the deletion retargets those citations in the same change. A
remote branch whose work never landed is the owner's to delete (AGENTS.md), so the lead brings the
search's result to the owner. The repository's documents, `docs/plans/open-items.md` among them,
belong to no one lane: a delegate edits them for what its change delivers, deleting an item it
closed (after moving the durable fact it carries to its owning home), placing what it found and left
into a work packet, and correcting text its change made stale, and the brief says so.

The message is the notification; git is the record. Inspect the reported changes and what the lane
ran to show them working before merging ([landing bar](../verification/SKILL.md#the-landing-bar)).

## Land in batches

A lane is ready when its code is written, it has merged the integration tip, and on that merged head
it builds what it touched and has run the checks that read its tree, with its commit body saying
what it ran (AGENTS.md, "Code first, verification after"); evidence taken before that merge does not
count. A ready lane has also searched before it built, removed the duplicates it read or wrote, and
run `puck scan --only duplicates` and `puck docs links` ([delegate](../delegate/SKILL.md#finish)).
A ready lane joins the next batch and is held for nothing else: not another lane, not its review,
not a window. A test or sweep that failed or went unrun does not by itself block integration while
the campaign lifts test requirements. The lead (or an integration lane acting for it) merges the
batch, builds what the merge touched, runs what the batch changed and looks into a red result.
"What the merge touched" includes what consumes it:

- a change to a shader, interface or generated header builds `Puck.slnx`, test projects included;
- a change that adds a project reference to a packable project (`IsPackable` in its project file)
  runs `puck nuget pack --output <scratch> --no-build` after a solution build, as CI's artifact job
  does: a reference to a non-packable project builds cleanly and fails only at packing;
- a change to a world document is shown by booting the world; the shipped-source suites
  (`Puck.World.Transpiler.Tests`, `Puck.Cli.Worlds.Tests`) are an optional technique for it;
- a change to simulation state, maths or determinism can run the gallery-based test worlds it
  touches with `--reproduce`, which shows two runs agree;
- a change that adds teaching to a skill or agent lands with its eval results in the commit
  message: the capability case for that teaching, plus a regression run of the skill's suite, with
  arms, runs, models and the delta. Otherwise the commit says plainly that the teaching is unproven,
  and the lead queues the eval
  ([evaluate an agent skill](../../../docs/development/documentation.md#evaluate-an-agent-skill));
- every batch runs `puck docs links`, because two lanes that each pass can still break each other's
  citations, and CI checks only `main`; a failure the batch caused is fixed before the fast-forward;
- before acting on a lane's report, review or research citations, the lead runs
  `puck docs links <file>` on that file;
- after each batch lands, the lead runs `puck compile worlds/debug/gallery-root.puck --validate` on
  the merged head: two lanes that each fit a shared budget (the rule-work ceiling) can exceed it
  together;
- every check runs from a CLI and test binaries rebuilt after the merge, never stale copies;
- never merge into a tree while checks are running against it: `puck test` reads the tree's `.puck`
  sources live, so a mid-run merge pairs new sources with old binaries and fails for no reason in
  the code. Wait, or run checks from a frozen worktree.

The lead also lists each branch's deleted files (`git diff --diff-filter=D` against the integration
tip) and compares them with what the brief allowed; a deletion the brief did not name is decided
before landing, never merged silently.

A merge is not finished until every line of the lane's **Found** section, and every **Needs you**
item it hands the lead, is routed: filed in its owning packet, sent to a running lane, or dismissed
with a reason in the merge report. A finding read and left in the hand-back is lost.

Keep a merged lane's worktree until its invariant review, if it has one, is back. Most review highs
go back to the lane that wrote the code, which keeps its context and resumes in place
(`SendMessage`); once its worktree is removed, a fresh lane must rebuild that context from the brief
and the findings. Prune after the review's findings are routed, and delete the lane branch once its
fix round is merged too. `puck worktree-report --into <integration branch>`
([reference](../../../docs/reference/cli.md#puck-worktree-reportremoval-report)) lists each local
branch and worktree with whether its work has landed and what blocks its removal; it changes
nothing, so the lead removes what it marks removable. Never remove a worktree that a running review
or lane still reads, and never chain a removal after its merge in one command: a merge that stops on
a conflict still lets the removal run. Remove a worktree only after its merge commit exists.

The sweep is the batch's proof: the whole world it boots, every signal compared with the previous
sweep ([decision](../../../docs/decisions/engine-design.md#the-debug-world-is-the-engines-instrument)).
`puck sweep --tour --baseline <previous report.json>` runs it under the GPU lease (or `--attach`
names a World `puck_world_start` started) and writes the report and contact sheets
([CLI reference](../../../docs/reference/cli.md#puck-sweepthe-debug-worlds-sweep)). Its only plan,
`worlds/debug/sweep.json` (the `--plan` default), runs the debug world's tools and its
`worlds/debug/*-tests.puck` scenarios, many with basis `"debug"`, so passing `--world <gallery
root>` does not make it a gallery sweep: while the debug world is not validated the sweep does not
run, and until a gallery plan exists the batch's proof is the headless boot, the windowed boots and
the gallery-based test worlds below. The full
replay of the gallery-based test worlds is the next heavy job after a batch lands, never beside
another heavy job and never a condition of a landing (the owner's ruling: "The whole idea was to be
EFFICIENT"); what it finds is ordinary work for the next lane. A red check on the integration branch
is the next piece of work, not a reason to stop landing.

The open items are the batches' queue ([work packets](../../../docs/plans/open-items.md#work-packets)):

- each batch's lanes take the top packets of its [Next](../../../docs/plans/open-items.md#next)
  list, one packet a lane, with any high finding first;
- the lead re-ranks Next at each batch by payoff, folding in what the batch landed and what its
  sweep and reviews found, and checks at each landing that the top of Next has lanes on it;
- a finished packet is deleted, not ticked, and so is a closed sub-point, once the durable fact it
  carries is in its owning home (AGENTS.md rule 9);
- a programme's phase-scale work stays in its plan's open items, and a packet points at it.

Before `main` moves, rehearse the release on the hosted runners, not only locally: push the
integration branch and dispatch Release Azure on it without deploying
(`gh workflow run azure.yml --ref <branch> -f deploy=false`), then read every job's result. A local
rehearsal misses steps only the published World's startup runs.

### A look change at landing

The visual bar, the probe rule and when a creation that misses the bar may land are AGENTS.md's
("The bars" and "Puck's purpose"); [verification](../verification/SKILL.md#a-look-change) holds how
a look is read from the world. At landing:

- The lead reads a lane's captures and sends a milestone or a doubtful case to the `look-critic`
  agent when fresh eyes pay for themselves, at most twice per creation per wave. While the owner
  pairs on a place's looks, the owner is its critic and no `look-critic` round is run for it (the
  owner's ruling during the gallery overhaul); the pair loop is
  [gallery pair sessions](../../../docs/plans/iteration/gallery-pair.md).
- A change is judged on what it owns: a failure the critic attributes to a filed world-wide item (the
  night lighting, a backend colour defect, another creation's defect) holds that item, not the
  change, once the lead has checked the attribution and the item is filed or has a lane. An engine
  gap is never only filed: it has a lane or sits at the front of its owning plan's order.
- The lead never shows the owner a result it knows fails, and never frames one as progress with
  caveats.
- At the close of every session that touched a place, and at least once per milestone across the
  places, the lead publishes current captures beside their reference panels with the critic's
  verdicts, and queues a look lane for the worst place. Every batch window also takes a few captures
  focused on something chosen at random, because any such capture shows flaws at once; each flaw is
  filed in the visual bar packet or sent to a running look lane.
- A look lane gets geometry right on `puck mesh preview` (seconds, no GPU) before the lead's
  windowed slot, which then serves lamps, palette, motion and lighting only. A creation whose parts
  live in separate documents is split into lanes by document. A creation with no reference sheet
  gets one first, as a durable doc with its proportions, per-view silhouette targets and cited
  sources: lanes and critics that each judge against their own idea of the subject never converge.

Visual flaws are engine flaws in this campaign (AGENTS.md, "Structural change is the aim"): the
small labs are made clean first, the Moth lab's close views included, before the heavier gallery is
judged. These rules govern that look work.

### The main checkout

The main checkout tracks the integration branch (the owner's ruling). Claude Code loads
`.claude/agents/`, hooks and unscoped skills from the project root, the main checkout, not from the
lead's worktree, so a lane runs whatever agent definitions and skills the main checkout holds. After
each push of the integration branch the lead fast-forwards the main checkout's branch to it: leave
the worktree with `ExitWorktree` (`keep`), confirm the main checkout is clean, run
`git merge --ff-only <integration branch>` there, and return with `EnterWorktree` (`path`). The
main checkout keeps its own branch name, because the integration branch is checked out in the
lead's worktree; it never carries work of its own.

Before each fan-out, and after each fast-forward of the main checkout, the lead runs
`puck agents provenance --project-root <the session's project root>` from its own checkout
([CLI reference](../../../docs/reference/cli.md#puck-agents-linknative-skill-discovery)). It
compares `.claude/agents`, `.claude/skills`, `.claude/hooks`, `.claude/settings.json` and
`AGENTS.md` across the lead's checkout, the project root and the main checkout, records nothing, and
exits 1 naming each differing path. On a mismatch the lead dispatches nothing until the main
checkout is fast-forwarded or the session is restarted from the integration checkout. The
SessionStart hook runs the same check on startup, resume and compact. A session rooted at the main
checkout lists a worktree's skills only as directory-scoped variants
(`.claude/worktrees/lead-next:orchestration`), and the bare skill name loads the main checkout's
copy.

### Coding lanes and the integration lane

Heavy verification runs in one place, one job at a time: concurrent whole-solution builds exhaust a
machine's memory (the owner's direction).

- **Coding lanes** keep to the [`delegate` skill's](../delegate/SKILL.md#build-and-run) build
  bounds: no solution build, no suite, no World. Their number is AGENTS.md's cap, and within it the
  lead watches measured load (available memory, commit charge, CPU, live compilers and Worlds) and
  holds the next start when memory runs low. Admission holds every heavy and World start to commit
  headroom by itself ([verification](../verification/SKILL.md#what-uses-the-gpu),
  [admission](../../../docs/reference/cli.md#puck-host-loadadmission-lines-for-the-machine)), so
  nobody polices memory by hand; `puck host load` explains a refusal numerically.
- **Reaping.** Claude Code reaps background jobs when memory runs critically low. A reaped lane is
  handled once: the lead saves its tree as a WIP commit, removes the cause, and restarts it with a
  continuation note. A second reap of the same lane stops it; it goes into its work packet with what
  was running, and the owner decides.
- **The integration lane** (or the lead acting as it) takes ready branches in the order the lead
  names, batches unrelated changes together on purpose, merges each batch onto its own staging
  branch, and resolves generated-file conflicts by running their generators. It builds `Puck.slnx`
  when the merge reaches shared projects, then runs, once on the merged result, the builds and
  suites [the merge touched](#land-in-batches) and the batch's sweep, plus the workloads the batch's
  changes declare. The lead clears the machine of other builds, suites and World runs for a quiet
  frame-time reading. It reports green or red per batch and splits a red batch to find the culprit;
  the lead fast-forwards the integration branch to each green staging head and decides any merge
  conflict that needs judgement.
- **Counters per batch.** Busy timings hide regressions and inflate gains (a feature lane once
  reported "no measurable difference" from a loaded machine while adding a twentyfold tick
  regression), so every batch that touches the World compares load-independent per-tick counters
  (body advances, contact queries, rules evaluations, draw records changed) on a headless boot
  against the previous tip's. `puck sweep --no-scenarios --baseline <tip report.json>` reads
  `world.counters physics` and `world.counters state` and turns a counter red when it moves more
  than the plan's `relative` rule allows, but its headless leg still runs the debug world's tools,
  so while the debug world is not validated the lead reads those two counter lines from a headless
  boot of a gallery root at this tip and at the previous one instead. The lead reports every counter that
  moved more than 10%, not only the red ones, naming the lane that owns each move, and bisects a
  jump over the batch. It also compares per-tick allocation, which the sweep does not: `host.frames`'
  frame thread allocated line (bytes per iteration) on a headless boot of this tip and the previous
  one. While the sweep runs, the lead regenerates the tip's report under the main checkout's ignored
  scratch directory (a `tip-sweep` folder) whenever the tip moves. A report stores each signal's rule colour (`status`)
  apart from its baseline comparison (`comparison`), so a tip report recorded with or without
  `--baseline` serves equally.
- **A lease protocol change is a fleet event.** Lease, admission and GPU-classification files are
  shared by every CLI copy on the machine, so a change to their meaning raises `CliLease.Protocol`;
  the lead lands it promptly, then tells every lane to merge the tip and rebuild its CLI copy. A copy
  below the lease root's recorded protocol refuses to queue by name. The lane that raises the
  protocol never runs its own CLI's leased verbs on the shared lease root before it lands (the first
  such run stamps the root and refuses every other copy); its brief says so, and it proves the
  change with laws over a private lease directory.
- **The lead's own binaries.** The lead runs every lead verb from a CLI built at the tip, and
  reinstalls the global `puck` tool ([publishing](../../../docs/reference/cli.md#publishing)) once
  `puck --version` warns that it is stale. A single-project `Puck.World` build carries no SPIR-V, so a
  Vulkan boot follows a solution build or `-p:PuckShaderSpirvEnabled=true`, and the Direct3D 12
  backend is named `directx`.
- **Boot before pushing.** Before pushing a batch whose merges change code a World runs (the
  authority, the schema, rules, state, search, input), the lead boots the batch's tip headless once
  from its own shell and asks it `body.where`; ready lanes are merged together so one boot covers
  them, and a boot that fails is bisected over the batch's merges. A compile or `compile --validate`
  proves the document, not the boot, and a lane's environment can hide a dependency the machine
  lacks. A headless World composes no renderer, so a batch whose merges touch GPU or rendering code
  also gets a short windowed boot on Direct3D 12 (with `--debug-layers`) and on Vulkan. That boot
  never holds a push back (the owner's ruling, after about forty merges sat unpushed while the boot
  waited for the GPU): the lead pushes after every few merges as its backup, and the boot runs on the
  pushed tip. A clean stderr is not a clean boot: the boot also waits for bakes, searches the bake
  log for `empty=` groups, and takes a still in the gallery.
- **Mesh equality is a narrow tool.** The mesh bake is reproducible run to run at a fixed code
  version, so a store-by-hash comparison across two builds is evidence only for a change meant to
  change nothing (AGENTS.md rule 4).
- **The hard limits** are one heavy integration job and one GPU leg at a time, and the GPU legs are
  the lead's. A windowed World holds a large share of the machine's memory within a minute of boot
  (`host.memory` reads it): keep windowed capture batches short (boot, capture, stop), and tune on a
  headless World.
- **Workflows are a standing permission (the owner's ruling)** within AGENTS.md's lane cap: the
  lead runs the Workflow tool whenever one pays for itself (a pipeline of write then verify),
  without asking first. A workflow's agents count toward the cap, and nothing launches beyond it. A
  wider fan-out (a wave, parallel reviews or research) waits for the owner to ask for one. A workflow agent does not take its agent
  type's `isolation`: a writer without `isolation: 'worktree'` in its `agent()` options edits the
  lead's main checkout, and once switched branches there to commit. Every writing agent in a workflow
  passes `isolation: 'worktree'`, and its prompt asks for the full deliverable in its return value.
- **A wave** fans many small fixes out as writers and one integrator: a scout pass inventories, the
  lead triages into file-disjoint batches (each names its items, the files it may touch, and which
  batch alone owns the shared generated files), the writers build only what they touched, and one
  integration agent merges every writer branch and validates once. Write the triage to a file under
  `.claude/scratch/` before launching writers: a Workflow resumes only within its session, so a
  restart otherwise loses the triage. A scout that runs `puck` verbs uses a CLI built from the head
  it inventories; an older copy reports stale verbs and refusals as findings.
- **Briefs** that allow deletion say what may be deleted. A finding capture names its settle state:
  bakes settled and irradiance settled, or marked partial. A capture taken before settling cannot
  support a lighting finding.

A ready branch is never held back for others to arrive. A lane that cannot land alone is a
dependency to name in the brief. Gates, parity, canaries and counters checks run when the owner asks
for a qualification, on the head the owner names. Use [verification](../verification/SKILL.md#what-uses-the-gpu)
for GPU grants, lease acquisition, time boxes and failure handling; load it before a GPU leg or
classifying a flake. Investigation of a failure is a lane of its own.

### Launch capabilities

This table describes configured capabilities and known launch behavior; a grant is not proof a
command succeeded. Record runtime probes in the landing commit. Codex is unavailable on the lead
machine and the partner machines have only Claude (AGENTS.md), so the Codex rows apply where it is
available again.

| Launch | Network | Git writes | Push | GPU | MCP | Hooks | Skills |
|---|---|---|---|---|---|---|---|
| Claude worktree agent | Harness permissions | Own-branch commits; own-tree isolation | Refused | None for a lane | Shared `puck` server | Project registration | `.claude/skills` |
| Antigravity `agy -p` | Web search (summaries) only; no page reader, no terminal network | Own-branch commits | Refused by git-safety | None for a lane; `puck_operator` runs outside the sandbox and could take the GPU lease, but no brief grants a World now | Workspace plugin registration (server `puck_operator`) | `.agents/hooks.json`; hooks start in `.agents/` | `.agents/skills.json` |
| Native `codex exec` | Configured on | Own-branch commits; checkout and common Git directory granted by profile | Refused for a lane | None for a lane | Project `puck` registration | Current definitions trusted through `/hooks` | `.agents/skills` link |
| Codex companion `task --write` | Sandbox has no network | `workspace-write` excludes Git; lead commits | Refused | No sandbox GPU | Project `puck` registration | Same per-user trust, on supported tool paths | Same link |

Codex and Antigravity resolve their hooks from the worktree they run in, so a branch older than the
current `.claude/hooks/` has none. Claude Code runs the main session's
`${CLAUDE_PROJECT_DIR}/.claude/hooks` for every worktree agent, whatever the agent's branch holds.
Before handing an old branch to any lane (its skills and rules come from the branch too), the lead
merges the integration tip into it, leaving any conflicts for the lane to resolve.

The lead drives Worlds through the `puck` MCP tools (`puck_world_start`, `puck_exec`,
`puck_world_stop`) by default: they take the GPU lease for a windowed World, keep its lifetime with
the session, and need no stdin script; hand-written stdin scripts run into the isolation guard. A
lane starts no World; it may read and capture the live World through the same server.

The lead's local agents can build on an unpushed lane head, so a lane that depends on another starts
there before it lands; merge the landed head into it afterwards. Partners cannot see unpushed lanes:
when a partner designs against code that exists only on the lead's machine, send it those lanes'
contracts and answer its contract questions from the local code; a stale remote makes false
"failing" claims.

The lead runs any merge an agent is denied. Agents resolve conflicts in generated files by running
their generators, never by hand-merging: the world schemas, the portal's TypeScript, the model table
and the name registry (`puck schema --bootstrap`, one run for all four), the vocabulary page
(`puck vocabulary`), the console verb catalog (`puck verbs`, which boots a headless and a windowed
World over `worlds/debug/gallery-root.puck`, a GPU leg only the lead runs, so a lane merging a
conflicted catalog asks the lead for the regeneration) and `packages.lock.json` (`puck locks`).

The integration branch is where the lead lands work. Work reaches `main` in complete milestones, by
AGENTS.md's standing exception (a green bulk window and Azure validation run) or when the owner
asks, and never on a lane's request, because a push to `main` deploys to Azure
([lane branch procedures](references/lane-work.md#branches-commits-and-pushes)).

### Antigravity lanes

On the lead machine Antigravity is a partner beside Claude's agents (AGENTS.md): its coding lanes are
used liberally, and it takes the single review where one pays (a hazards class, a large invariant
change), never a standing review of every change (AGENTS.md, "Structural change is the aim";
[above](#spend-verification-not-writing)).

- **Launch.** `agy -p "$(cat <brief>)" --model <slug> --effort <level> --settings
  '{"enableTerminalSandbox":false}' --output-format stream-json`, from a worktree outside `.claude/`
  that the lead creates (`.tmp/wt/<lane>`; `git worktree move` refused while a session held the old
  path), writing to the lane log. With the terminal sandbox on no lane can build
  ([contributing](../../../docs/development/contributing.md#antigravity-user-settings)). Pass no
  `--mode`: headless flag validation rejects `--mode auto` before sign-in, while the user-level
  `agentMode: "auto"` applies afterwards. The launch sets `DOTNET_CLI_TELEMETRY_OPTOUT=1`, since
  `dotnet` otherwise died reading its telemetry device id from the registry. A launch whose program
  or input the worktree guard cannot read statically (a `"$(cat <brief>)"` argument) goes in a
  reviewed script file that takes the lane, worktree, model and effort as arguments.
- **The log.** `stream-json` writes one NDJSON line per step, so `puck lanes` sees progress through a
  long read phase (with `text` the log stays empty until the end and a working lane reads as a
  stall). The final `result` event's `response` is the hand-back (in PowerShell,
  `Get-Content <log> | Where-Object { $_ -match '"event":"result"' } | ConvertFrom-Json |
  ForEach-Object { $_.result.response }`). The lead counts edit tool calls in the log and treats a
  long run with none as a stall; a coding brief asks for a short edit plan written to the worktree
  within its first steps, then edits.
- **Commands.** Auto mode ignores the ask list; git-safety refuses pushes and shared-state Git
  operations. A headless run executes only commands its user-level allow list names; the
  owner-approved list allows every command
  ([contributing](../../../docs/development/contributing.md#antigravity-user-settings)), and a
  machine whose list is narrower auto-denies the rest and ends the run with no output, so a brief
  that deletes files there says to use `git rm`. A headless run also ends when the agent goes idle
  waiting on a background task of its own, leaving its edits uncommitted, so a brief tells it to
  build in the foreground. A run can also stall with its process alive and its log empty, so the lead
  watches the worktree for writes and applies [no bad loops](#no-bad-loops).
- **Files.** Reading a file outside the workspace is auto-denied ("a tool required the read_file
  permission that headless mode cannot prompt for"), so the lead copies any shared brief, findings
  or facts into the lane's worktree and the brief names workspace-relative paths only. The lead
  pre-builds the lane's CLI and copies it to `<worktree>/.tmp/puck-cli/` before launch, and the brief
  names that path. A findings-only lane writes its file under its worktree's `.claude/scratch/` and
  leaves it uncommitted: a brief that says to commit it gets a force-add that the next merge carries
  into the tree. The lead copies the file out before removing the worktree, because
  `git worktree remove` deletes ignored files without asking. Shared inputs that live only in
  ignored scratch are lost to another machine, so while lanes consume them the lead pushes them to a
  temporary `backup/` branch, deleted once the work lands.
- **Worlds.** Antigravity lists the `puck_operator` tool names in its context and loads their input
  schemas lazily, from `<appDataDir>/mcp/puck_operator/<toolName>.json`, calling them through
  `call_mcp_tool`. The owner once agreed that a renderer or GPU lane's brief may grant it a World,
  so it measures and sees its own change. That agreement is suspended while AGENTS.md holds that a
  lane boots no World and only the lead uses the GPU: no brief grants a World now, and whether the
  agreement returns is the owner's call. Should it return, a brief that grants one says to read the
  schema file of each `puck_operator` tool before its first call, to pass the `world` argument on
  every call, and to wait for a start with `puck_world_start_wait` `timeoutMs` 60000 or more.
- The home policy is the block contributing records; login and trust material stay local. The
  workspace plugin exposes the MCP configuration because a bare `.agents/mcp_config.json` is not a
  discovery root.

### Codex lanes

Where Codex is available, a Codex coding lane is native `codex exec`, never the companion's `task`
helper, whose sandbox cannot write Git ([review-passes](../review-passes/SKILL.md#before-launching)
holds the companion's use for a review-and-fix pass).

- Before launching Codex in a main checkout or fresh worktree, build and copy its CLI as
  [verification](../verification/SKILL.md#run-verbs-from-your-own-cli-copy) describes and run
  `dotnet <lane>-cli/Puck.Cli.dll agents link` there. Then launch
  `codex exec --cd <worktree> -m <model> -c model_reasoning_effort='"<effort>"' "$(cat <brief>)" < /dev/null`
  from a reviewed script file (the owner's approval), keeping the output in a lane-named log. Without
  `< /dev/null` a background launch can stop at "Reading additional input from stdin..." and never
  start.
- A native lane commits directly; git-safety and git.rules guard shared state. Linked worktrees need
  a grant to their separate common Git directory and the main checkout's shared lease directory;
  discover them rather than requiring one machine's checkout path. An untrusted Codex hook is
  skipped: review and trust each current definition, and re-review changed ones. Hooks cover the
  supported tool paths, not every possible execution path
  ([machine setup](../../../docs/development/contributing.md#setting-up-a-machine)). A worktree another
  agent created can deny a Codex lane its `.git/worktrees/<name>` writes; give the lane a worktree
  the lead creates. A resumed Codex session retains its launch sandbox; after changing permissions,
  start a fresh continuation instead of `--resume-last`.
- A Codex lane that needs the `puck` World tools launches without `--sandbox` or with
  `--sandbox workspace-write`; under `--sandbox read-only` it lists none of the `mcp__puck__*` tools,
  so a read-only review lane reads sources and cannot drive a World. The repository's
  `.codex/config.toml` starts the same `puck` MCP launcher.
- **Decide open design questions in the brief.** Codex lanes have stopped with
  `Brief: … blocked: how should …` on design questions after a partial checkpoint. When a step's next
  move is an invariant-bearing design, the lead decides it in the brief (the rule, the invariant and
  its one door), or routes the design step to a Claude judgement lane told to decide and record
  further questions itself; a second design-question stop in the same area changes the family.
- **Word a review brief for what it is.** Codex's safety filter refused a brief titled an
  "adversarial security review" that asked it to "attack" a disclosure change, and it can end a
  session that builds its own attack probes. A review of Puck's own access-control or disclosure
  code is a correctness review: say what the code intends, ask whether it does it, keep "attack"
  and "exploit" out of the brief, and ask for the findings file to be written as it goes. A session
  the filter ends hands its probes and log to a Claude lane rather than a rerun.
- A run that ends `Selected model is at capacity` is retried once on Sol a few minutes later, then
  goes to Antigravity, since Astra is not routed for now (AGENTS.md). Stopping a Codex lane means stopping its `codex.exe` process tree and the builds it
  started; stopping the background task that launched it leaves them running.
- The owner's own Codex Desktop thread holds a writer lock while it is open, so the lead never
  resumes it with `codex exec resume`; the lead and that thread talk through the owner, or through a
  file both read.

## Schedule machines

**Allocate one GPU leg per GPU at a time.** A second GPU leg on the same GPU waits or goes to
another GPU. CPU work, builds included, runs beside a GPU leg: a correctness leg's verdict does not
depend on load, and a leg that times out under load is re-run once alone and reported as a flake.

Allocate by each machine's fixed capability (CPU class, GPU, RAM, OS, network), mapped once and
checked every turn. Free-memory and free-disk snapshots fluctuate with what else is open and do not
define a machine's capability, so a machine with more free RAM at this instant is not the better
home for a GPU leg. Only wall-clock work needs a quiet
machine, and the lead takes it in a window it has cleared of every other build, suite, eval and
World run. A brief that measures boot, compile or frame time takes no timing while other work runs;
it files a measurement request.

`puck lease list` is how the lead sees lease pressure: each of build, gpu and heavy with its holder,
lane and how long it has held, then its queue in admission order with each waiter's wait. Read it
before starting a GPU or heavy leg and while draining for a settle window, to see which holder a
window waits on, and `puck lanes` for the same queues per lane. The lease's holder is the one record
of who owns the GPU; a GPU that looks idle is not a grant.

Settle windows are how the lead clears the machine, scheduled by state, not the clock:

- **Trigger:** a wave of related lanes has landed, or a decision waits on a measurement. Never on a
  timer, and never by waiting for the machine to go quiet on its own. The lead drains deliberately.
- **Drain:** launch no new lanes; let running ones reach a stopping point. Lanes may keep editing;
  their builds queue.
- **Hold:** `puck lease quiet --holder lead -- <recipe>` takes the build, GPU and heavy leases
  together and waits for `puck host load` to report idle.
- **Measure:** one fixed recipe so windows compare: `puck sweep --baseline <last>` (frames at the
  standard stops, both backends, the day cycle running), a cold bake per backend, and the
  measurement of the moment. While the debug world is not validated the sweep does not run
  ([land in batches](#land-in-batches)): the window's frames come from a lab route's benchmark
  ([schedule the shared machine](#schedule-the-shared-machine)) and windowed boots of a gallery root on both backends, and its cold bakes are a gallery
  root's.
- **Record and release:** the numbers go in the commit message of the change the window measured;
  the owning plan says only whether its bar is met and what comes next, with no reading, date or
  SHA. Then the leases return.
- **Sweep the corpus:** a wave's closing window also sweeps the documentation
  ([keep documents from rotting](../../../docs/development/documentation.md#keep-documents-from-rotting)).
  1. Run `puck docs links` over every hand-written page.
  2. Split the corpus into areas, one reader each, and give the least reliable reader's area a
     second full reader.
  3. Each reader sorts every page and large section into keep, shrink (with a target size), merge or
     delete before writing fix findings.
  4. Every finding is checked against the code: by the lead, or by a second reader of another family
     where one pays (a hazards class, a large invariant change) and the foundation's no-standing-review
     ruling allows it (AGENTS.md, "Structural change is the aim").
  5. One lane applies the result; the lead reviews its diff.

  The report states each area's reader count, because consensus on findings is not coverage of
  pages.

Booting a windowed `Puck.World` is a GPU leg even when only its startup is measured; a headless one
is not ([`verification`](../verification/SKILL.md#what-uses-the-gpu)). A coding brief's finish line
names its touched projects and no World boot, never a whole-solution build, a full suite, a
benchmark or a full replay, which the lead runs one at a time; writing the landing bar into every
coding brief turns each lane into an integration lane, and heavy jobs then run side by side until
Claude Code reaps them. A finish line asks for a `test` scenario only by naming the invariant running
cannot show ([puck-world](../puck-world/SKILL.md#running-it)), never one per demonstration.

Run a load governor on any machine that hosts many agents, through `puck host load`, which samples
the machine's load and names its state. Under a watcher, `puck host load --watch` prints one line
per transition (`CAPACITY`, `LOADED` when capacity ends without pressure, `PRESSURE`, `GPU busy` and
`GPU idle`), so each change arrives once:

- On capacity, admit the next job. Heavy and GPU jobs share the machine by measured headroom
  ([verification](../verification/SKILL.md#what-uses-the-gpu) holds how admission judges a start);
  `puck gate` and `puck affected` acquire a heavy slot around each heavy suite and release it on
  every exit, and a run that must not share the machine passes `--exclusive`.
- On pressure, admit nothing: admission waits rather than letting a running agent be killed. No
  fixed amount of free memory gates a start; the thresholds scale with the machine, and the code is
  their source of truth (`HostLoadThresholds.For`,
  [CLI reference](../../../docs/reference/cli.md#puck-host-loadadmission-lines-for-the-machine)).
- On GPU idle, start the next GPU leg. A device test host counts as GPU work.
- Lease admission is a queue that rotates between lanes, not a race: the lease goes to the oldest
  ticket of the lane that held it least recently. A lane is the first word of `--holder` (or
  `--lane`), so start every holder with its lane's name (`--holder "bars-and-pick timing"`);
  `puck_world_start` takes the same `holder` and `lane`, defaulting to the checkout's directory name.
  A waiter that is killed leaves a ticket the next waiter drops
  ([CLI reference](../../../docs/reference/cli.md#puck-leaseshared-machine-work)). A FIFO waiter and
  a lane-rotating waiter from CLI copies of different ages can each select the other's ticket and
  leave a resource unclaimed: stop the old queued caller and use one scheduling policy
  (`puck lease gpu --help` states it).
- A check that needs the owner present (their hardware, their eyes on a window) goes ahead of the GPU
  queue for its short run: the owner's time is the scarcest resource. The lead keeps it to a minute
  or two and discounts any timing it overlapped.

Deliberate CPU contention, such as a burner for a flake proof, is CPU work like any other and may run
beside another GPU leg. A leg that times out under it is re-run once alone and reported as a flake
([`verification`](../verification/SKILL.md#flake-or-failure)); a wrong value under load is a failure
whatever ran beside it.

An agent stops only the processes it started, by the PIDs it recorded at launch, and never kills by
a command-line pattern. On a shared box a filter on a common string (a scratchpad path, a lane
prefix) matches processes the agent cannot attribute, other lanes' build and test commands among
them, and those fail with verdicts that are not evidence, so a lane that failed while the kill ran
re-runs its failed legs alone before anyone acts on them. A brief that starts background work says to
record each PID and to stop only those. The lead may stop a hung process that belongs to one of this
repository's worktrees (the owner's ruling): when `puck lease list` shows waiters stuck on "waiting
for host capacity" with the lease idle, `puck host load` names an idle `start … ready=False` row; the
lead stops it, tells the owning lane, and treats the hang as a finding for that lane.

Every `dotnet build`, `msbuild`, restore, pack and publish passes `-nodeReuse:false`, a Codex or
Antigravity brief's included, because a reused MSBuild node outlives the build and holds memory.
`dotnet test` never takes it ([`verification`](../verification/SKILL.md#build-before-you-test)).

## Select models and route findings

**Grunts first, Opus for the hard parts, Codex liberally** (the owner's ruling): a cheap model
(Sonnet `implementer`, Haiku `scout`) does whatever it can do well, Opus (`specialist`) takes only
the tough coding problems and bugs, and the other family is used liberally beside them, for
diagnosis, second opinions and implementation alike. On the lead machine, where Codex is
unavailable, that other family is Antigravity (AGENTS.md); the partner machines have only Claude.
The owner also gave standing approval for continual work on visual quality and performance: the lead
keeps lanes on both without asking each time, inside AGENTS.md's current focus (for now engine flaws
and performance, visual flaws counting as engine flaws), and still briefs the owner before a new
direction.

All families implement. Choose the model and effort per lane by the factors that matter for it
(AGENTS.md, "Models are chosen intelligently, never religiously"), and state the one-line reason in
the brief:

- how hard and open the work is;
- what an undetected error costs;
- cost and speed per task rather than per token;
- a reviewer from another family than the author;
- the environment the work needs;
- measured results on that kind of task.

**A lane's caveat is not a landing condition the lead accepts on the owner's behalf.** When a
hand-back names a known failure mode the change introduces (a rate limit, a cliff, a race), the lead
fixes it in the same wave or holds the change, rather than landing it with the caveat filed. A caveat
that would break a bar or the hosted world under ordinary operation is a defect. A finding is never
reclassified to let a lane land: the lead checks a reported defect against the current files and
rules on it itself, whatever a peer recommends.

**A pushed commit is never amended.** Force-pushing is an owner-only action on every branch, the
integration branch included; a fix to a commit already pushed goes in a new commit.

**A hotfix onto `main` builds the whole solution before it is pushed.** A fix cherry-picked from the
integration branch onto the shipped candidate can name a helper only the integration branch has, in a
test as easily as in product code, and CI's payload build compiles every project. Build `Puck.slnx`
in Release in the hotfix worktree, not only the projects the fix touched.

**A finished lane is never missed.** `puck lanes --watch <minutes>` ends after its minutes, and a lane
that finishes while no watch runs sits unlanded; run the watch as `--watch 0` (until cancelled), and
run `puck lanes` for `done` rows at every hand-back and before every status report.

**An optimization found is dispatched at once** (AGENTS.md). Every hand-back's Found list and every
research hunt is read for optimizations the same session, and each goes to a lane before the next
wave: a specified one (an index rebuilt per call, a hand-rolled helper with a shared home, a copy, an
allocation in a loop) to a cheap model (Haiku or Sonnet `implementer`, Antigravity's Hydrogen),
batched by area; one whose correctness rests on an invariant (GPU retirement, determinism, a cache's
invalidation) to Opus or Antigravity's Neon or Carbon. The lead's scratch list holds one only between
waves.

Delegating to subagents needs no one's permission. A follow-on wave much larger than the last (a
second full fan-out) is a spend decision: state its plan and cost to the owner in one sentence before
launching it, and it still runs within AGENTS.md's lane cap.

### The Claude roster

When the owner pairs with the lead, the lead stays free for that conversation and subagents do the
work: implementation, investigation and reviews. The lead writes briefs, inspects results, merges,
runs the verification and reports. The six project agents under `.claude/agents/` use the four
Claude models the owner allows, in order of rising cost. Each agent's description says what it takes
and what it does not, and the lead routes by those descriptions; the table holds only what they leave
out:

| Agent | Model | Effort | Worktree | Preloads |
|---|---|---|---|---|
| `scout` | Haiku 5.5 | medium | none | `content-search`, `symbol-analysis` |
| `implementer` | Sonnet 5.5 | high | own | `delegate` |
| `reviewer` | Opus 5.5 | high | none | `delegate`, `review-passes`, `content-search`, `symbol-analysis` |
| `look-critic` | Opus 5.5 | high | none | none |
| `specialist` | Opus 5.5 | high | own | `delegate` |
| `principal` | Fable 5.2 | high | own | `delegate` |

Route each brief to the role that fits it, and say why in the brief: a brief with a known cause or a
specified result goes to `implementer` even when it is large, since length alone is no reason for a
stronger role. Escalate when quality or progress calls for it: a stalled lane moves to a stronger
role or the other family, never to a third attempt on the same footing.

`principal` (Fable) and Astra are not routed for now (AGENTS.md): the work where the strongest
judgement changes the outcome (designs, architectures, design reviews, breaking a spiral, hard
diagnoses) goes to a `specialist` at `xhigh` or `max` effort, or to Antigravity's Carbon, and the
brief says why. On the lead machine the non-Claude slots go to Codex (Sol) and Antigravity in turn,
round-robin (AGENTS.md). Spread implementer briefs across `implementer` and the other family, so both families' slots
stay busy, and give the other family specialist work whenever its slot is free (a diagnosis, an
invariant-heavy implementation, and, when cross-family passes run, a fresh-eyes area fix pass over
another family's recent work), not only the leftovers.

Concept art and other image generation go, where Codex is available, to Codex as the primary artist
and judge (the owner's ruling): its built-in `image_generation` tool makes the images and its
verdicts decide which to keep, and a Claude partner writes the brief and checks verifiable
constraints, overruling only a hard-constraint violation. Where Codex is unavailable, art goes to
Antigravity or a Claude lane. A feature that needs visual reference gets an art lane beside it, its pack
under `docs/game/art/` written before or while the feature lane builds. Every panel passes the written
audit in [concept art review](../../../docs/game/art/README.md#concept-art-review), and the lead
reviews every panel before merging.

Pass `effort` on the Agent call to move one lane up or down: `xhigh` for long agentic coding on a
hard lane, `max` only when correctness outweighs cost. Opus 5.5 and Haiku 5.5 run at `medium` when
nothing sets an effort, which is why each agent file names one. Pass `model` only to put a role on
another model.

Writers run in their own worktree (`isolation: worktree`), branched from the lead's HEAD
(`worktree.baseRef` in `.claude/settings.json`), so their edits never touch the checkout the owner is
pairing in. A Claude agent writes only inside its own worktree: the harness refuses its writes to
another one. To continue a branch another lane holds, brief the agent to fast-forward its own branch
to that branch first, then land its branch. A Claude lane with a worktree of its own carries any
document deliverable in full in its hand-back, because the harness removes its worktree the moment it
ends; the lead writes that hand-back to the main checkout's `.claude/scratch/` as soon as it arrives
([lane work](references/lane-work.md#delegated-work)).

Every agent reaches the live World through the session's `puck` MCP server. That World runs the main
checkout's build and sources, so a lane's edits run only after the lead merges and reloads, or in a
World the lead starts for the lane's worktree with `puck_world_start` (`checkout`: the worktree's
absolute path; it boots the build of the worktree's current sources, building it first when no run
has) and ends with `puck_world_stop`, never with a hand-written boot line or a PID kill. The tool
passes `--devices none`, a state directory of its own and `--control`, and a `windowed: true` start
holds the GPU lease until the World exits. Reads and captures of the live World are always allowed;
a brief names the live mutations a lane may make. The machine belongs to the agents (the owner's
ruling): the lead boots a World for a check and stops it when the check ends, and it leaves one
running for the owner only when the owner asks to play or pair in it.

### Codex models

Where Codex is available, its two models are Astra (`gpt-6.2-astra`, the frontier model, Fable's
counterpart) and Sol (`gpt-6.2-sol`, OpenAI's intended counterpart of Opus 5.5); pass `--model` and
`--effort` on every launch ([`review-passes`](../review-passes/SKILL.md#before-launching)).

| Codex model | Id | Role | Effort |
|---|---|---|---|
| Astra | `gpt-6.2-astra` | The frontier model: designs, spirals, the hardest diagnosis; OpenAI positions it as stronger at making and testing changes in an existing project | `low` to `max`; refuses `none` |
| Sol | `gpt-6.2-sol` | The default Codex model, peer of `specialist` and `implementer`: implementation, diagnosis, invariant-heavy work, review; OpenAI reports it within half a point of Astra on a coding benchmark at about a fifth of the cost, an unverified vendor claim | `low` to `max`, default `medium`; refuses `none` and `minimal` |

The companion's `--effort` stops at `xhigh`; `max` needs `codex exec -c
model_reasoning_effort='"max"'`. Effort is not capability across models: OpenAI's Codex guidance says
Astra at `low` can outperform Sol at `high`, so for a demanding Codex lane weigh Astra at a lower
effort against Sol at `high` or `xhigh`. Raising effort never supplies a missing file, tool or
permission; fix the brief first. Astra asks more questions when input could change the result and
follows `AGENTS.md` and skills more literally, so an Astra brief states its authority and finish line
outright.

### The Antigravity models

Antigravity runs Google's Gemini 4 models ([its launch](#antigravity-lanes)). Every launch names its
model and effort (`--model <slug> --effort <level>`), so the home default never decides a lane;
`agy models` lists the slugs the signed-in plan offers. Google's own pages position them as follows
(blog.google's launch posts for each, and antigravity.google/docs/models for tiers, efforts and the
Orchestrator):

| Model | Slug stem | Role | Effort |
|---|---|---|---|
| Carbon | `gemini-4-carbon` | The frontier model, peer of Fable and Astra: long-horizon coding, security and cyber work (its strongest published results), hard diagnosis, a design critic | `low` to `high` |
| Neon | `gemini-4-neon` | Antigravity's default, between Carbon and Hydrogen, peer of Opus and Sol: implementation, review, knowledge work and science, a synthesis voice. It costs less than Argon after Argon's introductory price and leads it on Google's published scores, so it takes the work Argon used to | `low` to `xhigh` |
| Argon | `gemini-4-argon` | The previous default, more efficient per turn than Carbon; Google still calls it a fit for most software engineering. Use it where a lane's measured record favours it | `low` to `high` |
| Hydrogen | `gemini-4-hydrogen` | The fast execution tier, peer of Sonnet: specified implementation, UI prototyping, computer-use and multimodal work | `low` to `xhigh` |

The Orchestrator models (`gemini-pro-orchestrator-neon`, `gemini-pro-orchestrator` for Carbon,
`gemini-pro-orchestrator-argon`) keep one agent: the named model plans read-only, Hydrogen makes the
edits and runs the tests, and control returns to the planner when the executor meets friction.
Antigravity's docs say this mode works headless and takes no `--effort`. It is one agent, so it fits a
lane; Antigravity's parallel modes (`/swarm`, subagents, Boost, Teamwork) start sub-agents, which a
lane never does, and a brief says so. Whether an Orchestrator lane beats a single model on Puck's work
is unmeasured; its first trial landed a slower fused pass and then drifted without a measured commit
while a single-model Carbon lane on the sibling scope landed two. So a lane whose measured checkpoint
regresses is given a decision at that checkpoint (fix it within a stated budget, or split the losing
part out and land the rest), and a lane with no measured commit for an hour is stopped and its work
preserved.

Across the family it is strong at repository issue fixing, app and UI generation, security
remediation and large-context analysis (every model above takes a context of about a million tokens
through the API; Antigravity's docs give Neon up to 512K inside the tool).

What its sandbox cannot do is an environment fact, not a judgement. A headless run has web search
(`search_web`, Google-grounded summaries naming the pages it drew on); a run's `init` event lists the
tools it declares, so check it rather than this paragraph. It has no network from its terminal and no
GPU, and it refuses pushes and shared-state Git. So a brief tells it it may search, copies any page
whose exact text matters into its workspace (or pairs it with a lane that opens pages), asks it to
cite only what it opened and quoted and to mark search-summary facts as such, labels hypotheses as
hypotheses, and sends cost questions with a measurement attached or to the lead. Its reviews have
quoted text no revision held, so a review brief asks it to paste each quotation from the `view_file`
output that showed it, and the lead reopens every quotation a finding rests on before accepting it.

An Antigravity run that ends `RESOURCE_EXHAUSTED` ("Individual quota reached … Resets in …") stops
every Antigravity lane on that account within minutes, mid-edit and uncommitted. The lead commits
each stopped tree as a WIP commit on its lane branch, copies out any findings file, and hands the work
to another family with the WIP commit and the original brief. A review whose findings file has every
section is complete and is used as it stands. Relaunch nothing on Antigravity before the reset it
names, and spread a wave across families, so one quota does not stop the whole wave.

### Family balance and review routing

**No model is punished for a few failures (the owner's ruling).** Every family makes mistakes; a
failure is first read as a prompt, setup or assignment problem and fixed there, and a family is kept
from a kind of work only after a long, established record of failing at it. Lessons from incidents
are setup fixes and verification habits, never standing verdicts, and they are re-tested: give the
family a fair, well-briefed assignment of the same kind and compare it with the others on the same
task before concluding anything. Several models augmenting one idea is valuable even when one of them
writes poor code: divergent proposals, a third critic on a design, a large-context read of a whole
subsystem, a second synthesis voice. Every family's citations, `file:line` claims and cost claims are
checked by another reader before a plan relies on them.

Judge the family balance lane by lane. It is not a quota and not a reason to reassign work already
under way. Owner steering adjusts judgement; do not harden a small direction into a quota or an
always rule. At each batch, ask whether its Antigravity-fit work (portal or UI work, a synthesis
voice, and the reviews and independent area audits that run) went to Antigravity, and name the
reason when it did not.

The lead rules on what a review raises: a scoped fix, a recorded open item in its
[work packet](../../../docs/plans/open-items.md#work-packets) with a severity and one owner, or a
dismissal with its reason; a finding called out of scope still sits in its packet with its owner.
There is no second round.

Route reviews by where the work lives. A pushed branch can be reviewed in any machine's session; a
local-only lane needs the lead's own slots. When the lead's slots are full, send reviews of pushed
branches to partners.

## Audit the process before the owner does

The lead's job is throughput of landed, correct code. Finding a process defect is the lead's work;
one the owner has to point out is a lead failure. Measure the thing the owner cares about, not machine
load alone:

- time from a lane's last commit to its landing on the integration branch;
- lane slots (Claude and Antigravity) not implementing right now;
- each family's implementation and review turns in the current wave, as a check that routing still
  follows fit rather than habit (a reading, not a quota);
- the board's age against the newest lane change.

Read lane state with `puck lanes` ([reference](../../../docs/reference/cli.md#puck-lanesone-line-per-worktree)),
never an ad hoc scan of the worktrees: one line per worktree with its commits ahead, changed files,
last commit, newest write, log exit, lease state and a `STALL` mark. `puck lanes --watch 0` is the
stall watcher: run it as the one background monitor, and it prints only a lane finishing, stalling or
resuming, a lease changing, or a lane appearing or leaving. Re-arm it only after the previous watcher
has ended or been stopped (`TaskStop`), so one watcher runs at a time. A findings-only lane's launch
writes `<worktree>/.claude/scratch/<lane>.task` holding `mode: findings-only` and `report: <its
findings path>`, so `puck lanes` judges it by its log and report rather than by writes, and tells a
delivered report (`reported`) from a process that exited without one (`exited`). A review that writes
its findings as it goes reads as `reported` before it ends, so the lead acts on a findings file only
after the lane's own process has exited.

In Claude, arm a recurring audit as a background monitor, which reports while the lead is busy; a
session cron fires only when the lead is idle and misses exactly the drift it exists for. On each
audit, act on what degraded in the same turn: a ready lane waiting more than an hour for a batch, an
idle slot with ready work, a lane held for anything but the next batch, a stalled lane
([no bad loops](#no-bad-loops)), or a stale board.

When an owner correction reveals a process rule, change the repository skill that drives the behavior
(this one, `review-passes`, `verification`) in the same turn: agents and the lead's own briefs read
the skills, and a private note beside a skill that still says otherwise changes nothing. Generalize
the correction before writing it (the owner's ruling): name the behaviour the correction points at,
write the principle that prevents the whole pattern, and keep the incident only as its case. A rule
that patches the one symptom named lets the next symptom of the same pattern through, and two narrow
rules for one pattern are a sign the principle was missed. Write the intent rather than quoting the
owner as the rule (AGENTS.md rule 9).

## No bad loops

Every lane and the lead follow these rules, so that a failure costs one retry and not a spiral:

- Retry an unchanged failing step (a build, test, boot, start, review or restart) once; a new attempt
  after diagnosing and fixing a cause is not a retry. If the unchanged step fails again, stop, record
  what failed and what was tried, and take the next item the brief or track already authorizes; a
  one-shot lane with none hands back blocked.
- Every poll has a deadline and a spacing that fits the work. Wait on a run of minutes by starting it
  in the background and taking its exit notice, never by re-running a status script every few seconds:
  each check is a model turn that spends tokens without progress. A brief with a long run says how to
  wait for it.
- The lead starts each lane as its own background task, so each lane's end arrives as its own
  notification; lanes launched together in one background command report only when the last one ends.
- A design memo's one review, where one pays (a hazards class, a large invariant change), runs beside
  the build, never in front of it. A running Codex or Antigravity lane takes no messages, so its
  findings go to the lane's next brief or a follow-up lane; a finding that overturns the invariant
  stops the lane and relaunches it. Code reviews run beside the next work too.
- Findings never bounce between a reviewer and an author: a finding goes into its work packet with its
  owner and is not argued back and forth.
- Forward progress over review turns (the owner's ruling): the goal is to keep closing open items. A
  change gets at most one review pass, run beside the next work, never in front of it; its findings are
  fixed in the next batch or filed into their packet, and that fix lands on its own evidence without a
  second review round. A lane that lands is followed at once by the next open item, and each batch
  deletes the items it closed.
- Timings are owed, not skipped: while lanes keep the machine busy, every wall-clock reading is
  indicative, and the lead keeps a list of the quiet-window readings owed. When a wave lands, or at
  least every few hours, the lead stops launching, lets running builds finish, and takes every owed
  reading in one quiet window before relaunching. When to weave a window in is the lead's call alone,
  never an owner question (the owner's ruling). Size a measurement to the decision it serves: a binary
  bar (a cold bake against its forcing figure) needs one or two samples of the candidate, not
  same-build A/B pairs; a per-pass GPU question is a same-World lever toggle read from
  `world.gpu-timing` at a few stops, which needs only the GPU lease; the full quiet A/B window is for
  frame-time or CPU timing claims where noise could flip the verdict. A window that would idle the
  lanes for hours to sharpen a decision already clear is cut, not run. The default is to let the
  running wave land, launch nothing, and measure with the machine to itself; bounded
  `--window-seconds` slices keep one window from starving others, not to overlap lanes. A reading a
  window cannot take is the lead's to retry or route, not something to ask for. A display found off
  is the one exception: the window tells the lead at once, and the lead sends the owner a push
  notification to wake it rather than waiting (the owner's ruling).
- Fundamentals do not crowd out features (AGENTS.md, "Fundamentals, driven by features"): waves of
  findings feed the next wave without end, so whenever no feature lane is running, the next free slot
  goes to a feature inside the current focus, chosen for the systems it stresses, not to another
  cleanup wave.
- The lead's audit stops a stalled lane, saves a writing lane's tree as a WIP commit, and hands the
  work to another lane. A lane is stalled when it repeats a failure, or when its progress stops for 30
  minutes: writes for a writing lane; findings, job output or exit for a read-only lane, which writes
  no source by design. A leased job still producing output is not stalled.
- When the review of a fix finds more instances of the class it fixed, the next fix is structural: one
  check that holds the invariant everywhere and a test over every case, not another path-by-path round.
  When the structural round still draws same-class highs, stop patching: settle the threat model in a
  decision, or have a design written and reviewed before any more code.
- Break a spiral early (AGENTS.md, "No spirals and no tunnel vision"). A lane or an area is in a spiral
  when two attempts, or about two hours of the lead's attention, have produced no measurable progress:
  no cause named, no check turned green, no counter moved. The lead stops it and changes something
  real, and first thinks at a higher level of abstraction (the owner's guidance): name the general
  mechanism the stuck problem is one instance of, and ask whether the fix belongs there instead. The
  approach (a strongest-judgement lane, [the roster](#the-claude-roster), steps back over the design
  and the record of what failed, and implements the new approach when its brief says so), the model (a
  stronger role or the other family), or the work (park it in its packet with the record and take
  other work). More effort on the same approach is not a change.
- No tunnel vision. The engine is large, so other meaningful work is always ready: the lead keeps
  several tracks moving and never lets one hard problem hold the machine or the lead's attention. A
  parked problem is picked up again with fresh eyes, often after other work has changed what it rests
  on.
- Before putting a semantics question to the owner, look for the decision it follows from
  (`docs/decisions/`, the plan's requirements). A behaviour a recorded contract implies is derived,
  written down with its derivation, and never asked about or labelled the owner's ruling (the lead once
  put "a faulted Edge rule holds its latch" to the owner; the fault contract already implied it). A
  question two contracts answer differently is the lead's to rule ([rule on collisions](#rule-on-collisions)).
  Only what the engine should do, where no requirement speaks, goes to the owner; a look value goes to
  no one as a question, because it is an authored parameter whose surface the plan names (AGENTS.md,
  Authors rule).
- A defect the owner can see (a walkthrough, a sweep still, a capture) ranks at the top of Next and
  gets a lane at once, aimed at the root cause, not a packet line.
- What the lead owes is open work it carries until it is closed (the owner's ruling). Debts are the
  readings and verifications a landing left owed, the findings not yet routed or fixed, the regressions
  the lead's own process caused, and anything promised to the owner. The lead pays them continuously,
  not as a phase that waits for an invitation: it never winds down while it owes (a summary that lists
  owed items is a progress report, never an end state); paying debt the machine can pay now comes
  before opening new work (an idle machine or a just-landed batch takes the owed readings first, quiet
  legs while nothing builds, then GPU-lease legs); and it applies the same at a session's start, after
  a landing, after a review, and at every pause.
- A read-only lane makes no commit, so its findings must outlive it, as
  [lane work](references/lane-work.md#delegated-work) arranges per launch; the lead saves them on
  arrival.

## Rule on collisions

When two lanes' contracts collide at a merge, bisect to the exact field, then rule from the principle,
not the convenient option. For example, a replay is a function of its tape, and the authoritative hash
covers everything that drives play. When no written contract settles it, rule by the long-term
principle in [AGENTS.md](../../../AGENTS.md#core-rules), write the ruling into the contract's owning
document in the same change, and let the owner review it with the delivered batch; take it to the
owner first only when it is a product trade-off. Change a test only to match the ruled behavior. Each
lane passing its gates alone says nothing about the pair: the fix lands only once it is shown working
on the merged code, built and run with the evidence the collision touches (`--reproduce` for a
determinism contract, the allocation counters for an allocation law).

## Message partners

Cross-session messaging below is Claude-only. Codex's in-session agent messaging is not a bridge to an
independent peer session. Codex and Antigravity use a shared lane-named file, the hand-back report and
the `Brief:` trailer when no peer-session transport is available.

Keep messages short, with a self-contained first line:

```text
[<brief id>] <started|progress|done|blocked|question>: <sentence>
```

Put large content in a lane-named file under `<worktree>/.claude/scratch/<lane>-*`, and carry its path
in the message. Large content never goes on a pushed branch: a branch carries the lane's commits, not
its analyses, logs or notes. Silence is not agreement.

A message arrives in the partner's session as a user turn, so state your role, the ask and where to
reply. Message only the lane the owner named, and never relay through a third agent what the recipient
can read itself. Work already in flight can land after a stop order, so expect one more report. The
session-messaging tools load on demand in each session, so a brief that expects a reply says to load
them. A session cannot read its own id: ask for replies to the session the message came from, and
address a peer on another machine by its listed name, which survives a restart where its bridge
address does not.

## Route adjacent work

| Skill | Route there for |
|---|---|
| [`verification`](../verification/SKILL.md) | The landing bar, optional checks, private CLI copies, admission and GPU execution. |
| [`review-passes`](../review-passes/SKILL.md) | Review passes in either mode, findings-only or review-and-fix: briefs, launch commands and the follow-up branch a fixing pass hands over. |
| [`boy-scout`](../boy-scout/SKILL.md) | Keeping agent-facing documents and skills in step with a change; [Writing documentation](../../../docs/development/documentation.md) owns their prose and the skill evaluation procedure. |
