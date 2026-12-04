---
name: orchestration
description: "Leads Puck lanes: briefs, agent and model choice, landing, branch and worktree cleanup, GPU and build scheduling, settle windows, owner questions, routing findings; review-passes runs reviews."
---

# Orchestration

This skill is the lead's procedure for coordinating lanes, machines, merges and reviews.
[AGENTS.md](../../../AGENTS.md) owns the rules every agent follows (branch authority, the lane cap
and how its slots are routed, the current focus, what only the owner may do), and the
[`delegate` skill](../delegate/SKILL.md) owns how a lane works. This skill links to them rather
than repeating them. What the owner says in a session is written into this skill in that session
(rule 2). Load [lane work](references/lane-work.md) before branch operations, delegation or a long
run.

## The rhythm

Lanes improve the engine, CI/CD deploys what lands, and a consumer machine plays each release, all
working in concert (the owner's ruling). The lead keeps four loops turning at once, and no loop waits
on another:

1. **Engine work.** Lanes code continuously from the wave plan; what has handed back lands together
   at the next landing window ([work as one team](#work-as-one-team)), never one branch at a time.
2. **The bulk window**, every few hours, on the pushed tip
   ([below](#spend-verification-not-writing)). Failures go to fix lanes.
3. **A release.** A green window starts the Azure validation run on the integration branch, and the
   lead produces that head's mesh cache sets beside it (`puck world player … --target …` then
   `puck world caches produce --host azure`,
   [CI](../../../docs/development/ci.md#the-player-channel)), because the player job holds the
   channel when no set matches the build's bake identity. When the run is green, the integration
   branch goes to `main` under AGENTS.md's standing exception, and the lead watches the release to
   the end. A red pipeline is fixed on the integration branch as ordinary work, and the pipeline is
   kept fast. The release builds the official world (`worlds/official`, importing the gallery). Until
   Puck leaves greenfield the lead also deploys from the integration branch whenever that helps,
   without asking (AGENTS.md).
4. **The consumer machine.** Each release's player build goes to a partner machine that stands in for
   a consumer, which plays it locally and against the hosted server as a player meets the game: local
   games first, then the MMO they reveal. Its readings come back through its session, judged against
   its own device's bar, and go to fix lanes.

## Plan from the milestone

Plan backward from the milestone's critical path, inside the focus AGENTS.md names. Find the
least-prepared item on it and put the best-fit lane there. Busy is not progress: never queue filler
to keep a slot busy. An idle slot is a prompt to re-read the path, not to invent work. The owner has
given standing approval for continual work on visual quality and performance inside the current
focus, so the lead keeps lanes on both without asking each time, and still briefs the owner before
a new direction.

The old debug world sits in `experimental/debug-world/` as reference; every boot, `compile
--validate`, sweep, benchmark and test the lead runs names the fresh debug world
(`worlds/debug/debug.puck`), a gallery root (`worlds/gallery/gallery.puck` or a variant), the
official world (`worlds/official/official.puck`), a lab under `worlds/debug/labs/`, or a test world
based on them. `puck benchmark` defaults to the official world and plays its `gallery-quick` and
`gallery` routes; another world takes `--world` and a `--route` it carries. `puck sweep` and
`puck_world_start` default to the gallery, and `puck motion` takes `--world` and `--scenarios` (the
Moth lab's motion studio carries a set). Where a procedure below names a batch's sweep or route, it
runs on those worlds.

**Winding down.** When the owner says to let the lanes wrap up naturally, the lead starts no new
lane and sends the running lanes nothing: each finishes its brief as written (the owner's ruling, after a lead
messaged its lanes to stop early), and what has handed back by the cutoff
([work as one team](#work-as-one-team)) lands in one batch. The machine stays winding down until the
owner says otherwise, and a fresh session starts out of it: findings a lane, partner or review hands in
are recorded as open work, never turned into new lanes, and a new lane starts only when the owner
explicitly asks for that lane (the owner's ruling, after a lead read "take care of the rest" as leave
to restart lanes).

**Owner questions.** When the owner asks what the lead thinks (a direction, a priority, a plan), the
lead answers and waits; it launches lanes on that direction only when the owner says to. A standing
mandate to keep velocity covers the plan the owner already agreed, not a direction offered for
discussion (the owner's correction). Before a question goes to the owner, the lead looks for the
ruling or decision it follows from (AGENTS.md, `docs/decisions/`, the plan's requirements):

- a question an owner ruling answers, or a behaviour a recorded contract implies, the lead decides
  itself, and writes the answer with what it follows from where the plan or decision lives, never
  labelled as the owner's ruling;
- a question two contracts answer differently is the lead's to rule ([rule on collisions](#rule-on-collisions));
- a look value goes to no one as a question (AGENTS.md, Authors rule);
- only what the engine should do, where no ruling or requirement reaches, goes to the owner.

**A feature the owner asks for has one owner and a definition of done before any mechanism lane
starts** (the owner's ruling). The plan states the feature as the owner described it, its acceptance
criteria per stage and view (each checkable by a capture, counter or state reading), and its world
authoring as first-class lanes. A gap inside the feature's scope is the feature's work, never an
open item or "authoring gap". The feature is accepted only by an end-to-end capture series against
the owner's words and the art direction, not by its lanes' separate evidence.

## Work as one team

The three machines are one team, and the lead runs it from a plan, not from its inbox (the owner's
correction, after a day of per-branch merges, repeated checks and questions a ruling already
answered). The owner should never have to supervise to get efficiency.

- **One wave plan, in git.** At the start of a wave the lead writes `docs/plans/wave.md` and pushes
  it: each item, its one owner, what it depends on, and the landing times. Every lead reads and
  updates that file; a message only says to look at it.
- **Machines own areas, end to end.** Each partner plans, builds and finishes inside its areas
  ([the partners](../../../docs/plans/open-items.md#the-partners)) without routing through the
  lead. A finding goes to its area's owner. Work that chains stays with one owner; when it cannot,
  the dependent lane starts from the other lane's branch and never waits on a push.
- **Fixed landing windows, one check each.** Whatever has reached `origin` by a window's time lands
  in one batch, never one batch per branch. A lane hands back with its own build and its lead pushes
  the branch at once, without rebuilding or re-validating it. The lead's batch is the one
  integration check: build Puck.World and Puck.Cli, regenerate shaders and schema, `schema --check`,
  `docs links`, `compile --validate` of every world under `worlds/debug`, `worlds/gallery`,
  `worlds/official` and the labs, the reproduce replays of the test worlds the batch touches, and a
  whole-solution Release build, which catches test projects no branch's check compiled. It pushes
  only when all of that passes.
- **Live checks belong to every window.** Each window boots the gallery windowed on D3D12 and on
  Vulkan, waits for `world.wait bakes`, and reads `world.rule.failures` and the log beside a settled
  capture. A rule refused every tick went undetected for an afternoon because these boots were
  skipped.
- **Verification is split by what each machine proves** (the owner's ruling). The lead machine is
  the primary verifier, with the fastest hardware: the integration check, both backends, live state,
  quiet-window timing and looks. The machine of another OS and GPU family checks each pushed tip on
  its platform and joins the lead's authority as a remote client. The weaker machine checks each
  pushed tip against its own frame and memory bars from its clean player install. Partners verify
  the pushed tip after a landing, never individual branches.
- **Decide what a ruling covers.** A question a ruling or this skill already answers is decided and
  reported, never put to the owner.
- **A wind-down has a cutoff.** When the owner says to wind down, the lead names a time and tells
  every partner; what has landed by then ships, and the rest waits for the next push.
- **Coordination is a habit, not a tool.** A coordination failure is fixed in this skill, never with
  a new verb, queue or board (the owner judged a merge-queue and board verb over-engineered). A
  `puck` verb that does not earn its keep is deleted (AGENTS.md).

## Write and track assignments

**Own tracks, not tasks.** A brief gives the outcome and the constraints, never the method, the
design or the order of the edits. Every brief ends with the lane's own next one or two items, and
the lane works that queue without waiting for the lead between items, announcing each one it takes;
neither the lead's runs of its verification requests nor the batch blocks it. The lead keeps cross-track
conflicts, merges, owner-level calls, and scope and order. Keep the lead's queue where partners can
read it. Every queue item has exactly one recorded owner and a handoff records the new one; an item
with two owners is resolved before either continues. A lane does its brief itself and starts no
sub-agents (AGENTS.md, "When you are the delegate"); when work splits, the lead splits it into
lanes.

[Lane work](references/lane-work.md#delegated-work) holds what every brief contains. Add:

- an id, used in the brief file name, the commit trailer and every message;
- its family and model ([select models](#select-models-and-route-findings)) with a one-line reason;
  a batch briefed entirely to one family is a lapse to correct, not a default;
- the base commit, which the lead verifies before the brief goes out;
- the finish line, the stopping condition and the grant, each stated outright. The finish line is
  the code written and a build of what the lane touched, with every run or look handed back as a
  verification request; the stopping condition is a product call or an owner-only action; a lane has
  no GPU grant. A finish line asks for a `test` scenario only by naming the invariant running cannot
  show ([puck-world](../puck-world/SKILL.md#running-it)); the lane writes the scenario and files its
  run as a verification request, since `puck test` boots a World and only the lead boots one. A
  finish line never asks for a whole-solution build, a suite, a benchmark or a full replay: writing the landing bar into every brief turns each lane into
  an integration lane, and heavy jobs then run side by side until Claude Code reaps them;
- the task's premise, checked in the code by the lead before the brief goes out (rule 7). A packet's
  claim of what is missing or what causes a cost is a lead to verify: one lane was sent to add a
  source-generated JSON context that already existed because its packet said none did;
- the existing mechanisms the change must reuse, found by capability with `puck references` and
  `puck declarations` and checked to own that capability, and a statement that no second one may be
  added. Naming a merely nearby class anchors the lane on it (a tap-versus-hold brief that named the
  chord tracker missed `WorldInputPattern`, which owns timed press and hold matching). When the
  owner is unknown, state the capability and the shared home to search first (`Puck.Maths` for a
  numeric technique, a hash or a comparer);
- for a lane that designs or builds a mechanism, a **Systems considered** section in its hand-back:
  the capability searched, the registers, references and skills read, the candidates found with
  citations, and why the chosen one owns it. The lead reads it before merging;
- for a probe (a creation built to push the engine), the probe rule in the lane's own words
  (AGENTS.md, "Puck's purpose"): it stops sculpting at an engine limit and leads its hand-back with
  what the engine could not do, and the gap goes to the front of its owning plan's order in the same
  landing;
- for a change to a shared system (the field, bake, lighting, materials, input), the gallery
  exhibits and walkthrough segments it reaches, judged against their plaques
  ([the scripted walkthrough](../../../docs/decisions/engine-design.md#the-scripted-walkthrough)), each
  listed as a verification request;
- for a lane that may delete, what it may delete;
- for a Codex or Antigravity lane, an instruction to read the `delegate` skill first.

**Premises.** A wrong premise costs every lane that received it. When a brief proves wrong, recall
every lane working from the same premise before replying to the lane that found it, and say that a
stop is a stop, not a pause. When a lane shows stale-rule behaviour, start a fresh session for its
continuation; editing a skill alone needs no new session.

**The proper fix.** A brief asks for the fix at the cause and never lists a stopgap as acceptable
(AGENTS.md, "the proper fix"): a lane takes the cheapest option a brief offers, as a rebake brief
that listed "quantize the change" got water levels that visibly jump. When the lead does not yet
know the proper fix, the brief asks the lane to find it and say why; a mitigation that lands
meanwhile is recorded as one, beside the open item that removes it. The same holds when the lead
rules between options a lane or partner offers: a setting or workaround that leaves the structure
as it is never becomes the deliberate answer because the structural option is "real work", and the
structural option is the ruling unless a measurement shows it pays nothing. A lead once ruled
SPIR-V `-O0` the deliberate setting for a bake kernel that spilled past 256 registers at `-O3`,
deferring the kernel's reshape as later performance work; the owner overturned it, because the
reshape benefits every backend at every optimisation level.

**Splitting.** A performance sweep partitions its lanes by target type or method, never by benchmark
scenario: scenarios share hot code, so lanes split by scenario rewrite the same method twice.

**Invariants and design.** Work whose correctness rests on an invariant (a cache and its
invalidation, an oracle and what it records, a visibility term and the geometry it assumes, a
concurrency primitive and its wakeups, a trust boundary) gets a short written design, and its brief
names the invariant and what enforces it: the compiler, a single door or a derived view, never
"every caller remembers". The build lane writes that page for itself; where one review pays (a
hazards class, a large invariant change) it runs beside the build, by a family other than the
author's (Codex or Antigravity). When a second fix lane in one area comes back and its review finds the same class of defect
where the fix did not reach, stop patching and brief the one chokepoint that makes the property
structural. Other design is sized to what the build needs (AGENTS.md, "Puck's purpose"): a strong
builder settles a feature's questions in a short design section and builds through to working.

**Continuations.** A continuation whose cause a lane already traced is an implementation lane: its
brief hands over the traced cause and the ordered steps, says the lane writes and lands code and
reads only what each edit needs, and routes it to a writer (`implementer`, `specialist`, Codex Sol or
Antigravity), not to a judgement role. A lane that hands back with only documents changed has
stalled, whatever it found.

**Research rounds.** Before briefing a step that decides how a pipeline works (what the renderer
draws and submits, how the tick schedules, a camera or physics model), ask whether a research round
covered that design, even when the step arrives as a row in another plan: a plan written for one
purpose carries an unexamined design for another. If none did, run one first (AGENTS.md, "Regular
research is worth it"): researchers from several families with one focus each, then one synthesis
by the model whose judgement fits it, weighing Puck-native combinations (signed distance fields as
the source, derived products identified from their inputs, behaviour as authored programs,
change-proportional work, portals and nested views) beside borrowed techniques. A synthesis that
shapes much later work gets one findings-only review by another family than its author, run beside
the first build lane, by a family other than the author's (Codex or Antigravity).

**Bases.** Verify a base claim with `git merge-base --is-ancestor <base> <integration-head>`,
checking its exit status, and count the commits behind with
`git rev-list --count <base>..<integration-head>`
([why a two-dot range is not ancestry](../verification/SKILL.md#branches)).

**Trailers.** Only the assignment's last commit carries the `Brief:` trailer the
[`delegate` skill](../delegate/SKILL.md#finish) names. Before merging, run
`puck landing handback --against <integration branch> --checkout <lane worktree>`, which checks the
trailer, subject formats, Co-Authored-By trailers, plumbing-built commits and `puck docs links` at
the lane's head. The message is the notification and git is the record: inspect the changes and what
the lane ran before merging ([landing bar](../verification/SKILL.md#the-landing-bar)).

**Where plans live.** The lead's scratch checklists live under `<worktree>/.claude/scratch/<lane>-*`
and hold only what the next hour needs. Anything another session would need to continue on another
machine (wave plans, grounding reports, pending notes, owner answers) goes into `docs/plans/` and is
pushed. A lane branch is merged, pushed to `origin` as `lane/<id>` while it waits, or deleted once a
later design supersedes it, so no branch's fate is known to one session only. Before deleting any
branch, search `docs/` and `.claude/` for its name: `puck docs links` fails on a document that names
a missing branch, so the deletion retargets those citations in the same change. A remote branch
whose work never landed is the owner's to delete, so the lead brings the search's result to the
owner. A delegate edits the repository's documents, `docs/plans/open-items.md` among them, for what
its change delivers: it deletes an item it closed (after moving its durable fact home), files what
it found and left into a work packet, and corrects text its change made stale; the brief says so.

## Spend verification, not writing

**Lanes code; the lead merges, builds and tests in bulk (the owner's ruling).** A lane works to the
[`delegate` skill's](../delegate/SKILL.md#build-and-run) build bounds and files every run, look and
timing as a request. The lead runs a bulk window on the merged tip every few hours or every eight to
ten merges: the full build, the test suites, a headless boot, windowed boots on both backends, the
`world.iteration` loops and queued counter checks, stills at the key places, and quiet-machine
timing. A failure goes to a fix lane; no lane waits for the window, and the window never slips while
merges pile up. Fan-out is bounded by verification, not by coding: past ten merges with no window,
the window runs before any new brief ([the audit](references/process-audit.md)).

**The window reads the world, not only the build** (the owner's correction: a hole in the gallery's
ground, plain from its layout's arithmetic, went unseen by every agent that built or reviewed it).
Each window walks the gallery and every changed lab as a player would: spawn, turn around, walk to
each place, and read the signs and plaques against what stands there. Each finding is checked
against the document's numbers, not judged from pixels alone. `puck reach` runs inside `compile
--validate`, so a spawn or place no walk reaches fails validation. A defect that arithmetic shows (a
gap, an overlap, a sign naming the wrong thing, text facing a wall, placeholder text) gets a static
check where one can hold it, so the next agent cannot miss it.

**Three phases, each with its own evidence** (the owner's ruling: a measurement on a noisy machine
has no value, and measurement must never become the bottleneck):

| Phase | Who and when | Evidence | Never |
|---|---|---|---|
| Iterate | every lane, in parallel | a build of what it touched and the checks that read its tree; anything more a brief asks for is load-independent and boots nothing: counters a law reads, bytes, law results filtered to the step | a timing claim; a World boot; a suite; the same check re-run for confidence |
| Integrate | the lead, once per landing batch | one headless boot of the batch's tip, `puck docs links`, the reproduce suites, windowed boots on both backends and the benchmark, over the merged batch | per-lane repetition of the same suites |
| Measure | the lead, in a scheduled quiet window after each batch (about every two to three hours) | a lane names its timing question in its hand-back (the command, the before and after builds and what decides it); the lead files it with `puck measure request` and freezes the builds, reads `puck measure list` and drains it with `puck measure run`, its `--window-seconds` sized from the estimate `run` prints; replication is the ABAB pairs alone, and a request whose change landed or whose frozen builds are stale is withdrawn (`puck measure withdraw <id> --reason <text>`) | a lane timing its own change; an unbounded drain; a window that waits for the machine to go quiet by itself |

A window has a stated end: the lead's open message names when it closes, a lane resumes at that time
if no close message came first, and the lead sends the close the moment its legs finish.
`measure run --window-seconds` enforces the budget (default 600 seconds) including acquisition and
settling; at expiry it starts nothing more, reaps the active sample, releases quiet priority and
lists what is pending. Incomplete requests keep their partial evidence, are retried from the first
pair next window, and are never published as measured answers. Keep the budget inside the announced
close ([CLI reference](../../../docs/reference/cli.md#puck-measurequeued-measurement-windows)).

**Work in flight is bounded by what the leads can verify.** The lead keeps a ranked queue of written
briefs within AGENTS.md's lane cap and starts the next as a lane hands back; a lane resumed for a fix
counts while it runs. A partner session is a peer lead that sizes its own lanes and writes code on its
own branch (AGENTS.md, "Partner machines are peer leads"). The owner's intent is cooperation, not parallel effort: the partner measures and judges what
the lead's lanes build, the lanes fix what the partner's readings find, and whoever needs a shared
tool (the CLI, the `puck` MCP server, the benchmark) to work better improves it.

**A partner session runs Worlds itself** (the owner's ruling). As a peer lead it builds, boots, joins
and measures on its own hardware without waiting for a lane or a direct command, as the lead does on
its machine, and it stays responsive to the lead and the owner while its lanes work: a long run goes
in the background. Its GPU legs take `puck lease gpu`, so its own run and a lane's never hold the GPU
at once. Beside its own runs, each partner runs up to AGENTS.md's partner cap of lanes, research and
documentation lanes included. Each lane branches from the integration tip, except a lane whose
brief names a dependency on another unmerged lane: it starts from that lane's branch, and the two
land in the same window. A fresh partner session reads [the wave plan](../../../docs/plans/wave.md)
and starts its machine's first moves without waiting to be briefed.

**A session owns its machine's Worlds** (the owner's ruling). The session leading a machine owns
every World running on it. A World no live lane is using, including one an earlier session or a
cleared context left open, is that earlier agent's failure, not someone else's work. The session
stops it (`puck_world_stop`) as soon as it is found, before it holds the GPU lease or memory admission
against the work at hand. A lane that finds such a World hands it to its session to stop, rather than
waiting on it.

**What the lead checks, and when:**

- **Review-only classes early, never gating.** A change in a class
  [hazards](../../../docs/development/hazards.md#silent-invariants) marks review-only (deleting files,
  a trust boundary, GPU lifetimes, the ISA pair, rewriting persisted data) has its adversarial review
  started the moment it hands back, and the lead reads its diff for that hazard before merging. It
  still lands on its evidence and is never held for the review.
- **Speed claims land on counters.** A lane proves a win on load-independent counters (allocated
  bytes, march and ray step counts, `world.budget` work counts) and lands on them; the timing question
  goes to the measure phase. Every benchmark or counter check first shows that its steady state runs
  the changed branch, not a warm cache or a default path. A change is judged by what it measures and
  makes possible, never by its isolated delta alone
  ([measured changes](../dotnet-performance/references/measured-changes.md)).
- **A disturbed run is not a timing verdict** (the owner's ruling: measurements must never be tainted
  by competing agents). `puck benchmark` records the adapter's clocks, power, utilization and clock
  events and the CPU used outside its own process tree, and marks a run DISTURBED (in the summary
  line, `conditions` of `report.json` and `machine.verdict`) when other processes used more than the
  stated CPU share, another World was live, or the adapter's clock was held down under load.
  `compare` and `--against` refuse a disturbed run. The lead reads `conditions` before using any
  figure and reruns once the machine is clear
  ([thresholds](../../../docs/plans/benchmark.md#comparing-runs)). A newly found source of
  untrustworthy readings is added to what the report records, never to a note.
- **Every lane's claims are checked against the code, whatever its family.** The lead reads them at
  landing and checks them in the batch pass. A brief fits the work to the lane's environment
  ([the roster](references/models.md#the-claude-roster)), not to a past verdict.
- **Batch, including unrelated areas.** Several lanes work independent areas at once and the lead
  verifies them together, which also shows breakage in partner systems
  ([decision](../../../docs/decisions/engine-design.md#the-debug-world-is-the-engines-instrument)).
  Isolate a change only for a benchmark against a baseline, a determinism or fixed-point change, or a
  regression hunt.
- **Brief along the whole path a change travels.** The lane maps the systems its change reaches
  (`puck references`, the owning skills), reads them while it writes, and names them in its
  hand-back so the batch pass checks those partners.
- **Re-run a claim only when it needs it.** The lead re-runs a single lane's claim before merging
  only when the claim sits in a hazards class or reads wrong. A measurement that cannot fail, or that
  runs another path, is a defect at the severity of the claim it supports.

**Improve by reading, not by reviewing diffs** (AGENTS.md, "Review follows the owner's stance"):

- Every lane reads around the code it touches and fixes what it finds, scoped by the
  [`boy-scout`](../boy-scout/SKILL.md) skill; a brief says so.
- Fresh eyes come as area fix passes
  ([review-passes](../review-passes/SKILL.md#when-a-lane-gets-a-review)), scheduled by risk and
  churn: the areas a milestone changed most and those a silent invariant guards. No standing
  cross-family pass runs (AGENTS.md, "The focus is four areas"); only the single review where one
  pays.
- The reviewer of a review-only change gets the diff and the author's claim, not the author's
  reasoning, and tries to break it. A class caught twice gets a check or a structure, which retires
  its review. Passes never trade one agent's taste for another's.
- A finding too large to fix in its pass goes into the open items'
  [work packets](../../../docs/plans/open-items.md#work-packets) with its severity, one owner, its
  file and line and its failing case, in the packet that shares its cause or area or a new one. A
  filed finding is rechecked against the current code when its packet is next worked, and fixed or
  deleted.
- Nothing waits on a pass: the author starts its next item when it hands back. The lead may revert a
  landed change when leaving it in is worse than removing it.
- **Before `main` moves:** while no standing cross-family passes run, AGENTS.md's standing exception
  (a green bulk window and Azure validation run) is the bar. When they run again, `main` also waits
  until the milestone's riskiest areas have had a fresh fix pass and their invariant checks ran, and
  each high finding from those passes is fixed or explicitly deferred by the owner. Rehearse the
  release on the hosted runners, not only locally: push the integration branch and dispatch Release
  Azure on it without deploying (`gh workflow run azure.yml --ref <branch> -f deploy=false`), then
  read every job's result.

## Land in batches

A lane is ready when its code is written, it has merged the integration tip, and on that merged head
it built what it touched and ran the checks that read its tree, its duplicate scan and
`puck docs links` ([delegate](../delegate/SKILL.md#finish)), with its commit body saying what it ran.
A ready lane joins the next landing window's batch and is held for nothing else: not another lane, not its review,
not a measurement window. A lane that cannot land alone is a dependency named in its brief. While the campaign
lifts test requirements, a failed or unrun test does not by itself block integration; a red check on
the integration branch is the next piece of work, not a reason to stop landing.

Before merging a writing lane:

- Run `puck scan --only duplicates --against <integration> --head <branch>` from a checkout of the
  integration tip ([the check](../../../docs/reference/cli.md#the-branch-duplicate-check)). Lanes search
  by name and miss copies under other names, and parallel worktrees merge cleanly. Read every hit and
  flag, and for a general technique the scan cannot see (a resolver, a CPU twin of a GPU kernel) run
  one technique search against its shared home. A hit goes back to the lane before the merge or, if
  the lane has ended, to the next wave's first lane; it is never only filed.
- List the branch's deleted files (`git diff --diff-filter=D` against the integration tip) and compare
  them with what the brief allowed; an unnamed deletion is decided before landing.
- Run `puck docs links <file>` on any report, review or research file before acting on its citations.

The lead (or an integration lane acting for it) merges the batch, builds what the merge touched, runs
what the batch changed and looks into a red result. "What the merge touched" includes its consumers:

- a change to a shader, interface or generated header builds `Puck.slnx`, test projects included;
- a change that adds a project reference to a packable project (`IsPackable`) runs
  `puck nuget pack --output <scratch> --no-build` after a solution build, as CI's artifact job does,
  because a reference to a non-packable project fails only at packing;
- a change to a world document is shown by booting the world; the shipped-source suites
  (`Puck.World.Transpiler.Tests`, `Puck.Cli.Worlds.Tests`) are optional;
- a change to simulation state, maths or determinism can run the gallery-based test worlds it touches
  with `--reproduce`;
- a change that adds teaching to a skill or agent lands with the eval results that
  [evaluating a skill](../../../docs/development/documentation.md#evaluate-an-agent-skill)
  requires. A skill's eval suite is not the heavy suite AGENTS.md reserves to the lead; the lane
  runs it itself;
- every batch runs `puck docs links`, because two lanes that each pass can break each other's
  citations and CI checks only `main`; a failure the batch caused is fixed before the fast-forward;
- every batch runs `puck compile worlds/gallery/gallery.puck --validate` on the merged head: two
  lanes that each fit a shared budget (the rule-work ceiling) can exceed it together;
- every check runs from a CLI and test binaries rebuilt after the merge;
- never merge into a tree while checks run against it: `puck test` reads `.puck` sources live, so a
  mid-run merge pairs new sources with old binaries. Wait, or run checks from a frozen worktree.

A merge is not finished until every line of the lane's **Found** section and every **Needs you** item
is routed: filed in its owning packet, sent to a running lane, or dismissed with a reason in the
merge report. "Pre-existing" is never that reason (AGENTS.md): a defect a lane reports as older
than its change is routed exactly as a new one is.

**After the merge.** Worktree pruning, the batch's proof, the queue and pushed history are in
[landing.md](references/landing.md#after-the-merge-worktrees-the-batchs-proof-the-queue-and-pushed-history).

### A look change at landing

How the lead judges a look at landing: the critic's rounds, what a change owns, the session-close
captures and the look lane's order of work are in
[landing.md](references/landing.md#a-look-change-at-landing).

### The main checkout

The main checkout tracks the integration branch and the lead fast-forwards it after each push;
`puck agents provenance` shows a mismatch before a fan-out. The procedure is in
[landing.md](references/landing.md#the-main-checkout).

### Coding lanes and the integration lane

Heavy verification runs in one place, one job at a time. Coding-lane admission and reaping, the
integration lane, per-batch counters, the boot before pushing, a lease protocol change as a fleet
event, the lead's own binaries, workflows and waves are in
[landing.md](references/landing.md#coding-lanes-and-the-integration-lane).

### Launch capabilities

What each launch route (Claude worktree agent, `agy -p`, `codex exec`, the Codex companion) can do,
how generated-file conflicts are resolved and which merges the lead runs are in
[lane-launch.md](references/lane-launch.md#launch-capabilities).

### Antigravity lanes

The rules a brief for an Antigravity lane carries are in
[lane-launch.md](references/lane-launch.md#antigravity-lanes); the launch itself is in
[the partner launch reference](references/partner-launch.md#antigravity-lanes).

### Codex lanes

A Codex coding lane is native `codex exec`, never the companion's `task` helper. The rules a brief
carries are in [lane-launch.md](references/lane-launch.md#codex-lanes).

## Schedule machines

One GPU leg per GPU at a time, allocation by fixed capability, lease pressure read with
`puck lease list`, the benchmark once per batch, settle windows and their recipe, the corpus sweep,
the load governor and process hygiene are in [machines.md](references/machines.md).

## Select models and route findings

Default to the cheapest model that does the job well, and state the one-line reason in the brief.
The factors, the Claude roster (`scout`, `implementer`, `reviewer`, `look-critic`, `specialist`,
`principal`), the Codex and Antigravity models, family balance and how the lead rules on what a
review raises are in [models.md](references/models.md); the roster is under
[the Claude roster](references/models.md#the-claude-roster).

## Audit the process before the owner does

The lead measures landing time, idle slots and the board's age, reads lane state with `puck lanes`
and arms one background monitor: [process-audit.md](references/process-audit.md).

## No bad loops

Every lane and the lead follow these rules, so that a failure costs one retry and not a spiral:

- Retry an unchanged failing step (a build, test, boot, start, review or restart) once; a new attempt
  after diagnosing and fixing a cause is not a retry. If it fails again, stop, record what failed and
  what was tried, and take the next item the brief or track authorizes; a one-shot lane with none
  hands back blocked.
- Every wait has a deadline and a spacing that fits the work, and follows
  [lane work](references/lane-work.md#running-long-tasks): start a long run in the background and take
  its exit notice rather than re-running a status check. A brief with a long run says how to wait for
  it. The lead starts each lane as its own background task, so each lane's end arrives as its own
  notification.
- **Forward progress over review turns** (the owner's ruling): a change gets at most one review pass,
  run beside the next work; its findings are fixed in the next batch or filed into their packet, and
  that fix lands on its own evidence without a second round. Findings never bounce between a reviewer
  and an author. A running Codex or Antigravity lane takes no messages, so a finding against it goes
  to its next brief or a follow-up lane; a finding that overturns its invariant stops and relaunches
  it.
- When the review of a fix finds more instances of the class it fixed, the next fix is structural: one
  check that holds the invariant everywhere and a test over every case. When the structural round
  still draws same-class highs, settle the threat model in a decision, or have a design written and
  reviewed before more code.
- **A stalled lane is stopped.** A lane is stalled when it repeats a failure, or when it meets one
  of the thresholds below. Progress is writes for a writing lane, and findings, job output or exit for
  a read-only lane; a leased job still producing output is not stalled. The lead stops a stalled lane,
  saves a writing lane's tree as a WIP commit, and hands the work on.

  | Lane | No progress for | The lead |
  |---|---|---|
  | An Antigravity lane | about 15 minutes with no code written (the owner's direction: these lanes can loop and burn tokens) | stops it |
  | Any lane | 30 minutes | checks it, and stops it when the check finds no progress |
  | An Antigravity Orchestrator lane | an hour with no measured commit | changes the approach (a decision, or the losing part split out) and preserves the work |

  When two rows match, the shortest applies.
- **Break a spiral early** (AGENTS.md, "No spirals and no tunnel vision"). A lane or area is in a
  spiral when two attempts, or about two hours of the lead's attention, have produced no measurable
  progress: no cause named, no check turned green, no counter moved. First think at a higher level of
  abstraction (the owner's guidance): name the general mechanism the stuck problem is one instance of,
  and ask whether the fix belongs there. Then change something real: the approach (a
  strongest-judgement lane, [the roster](references/models.md#the-claude-roster), steps back over the design and the
  record of what failed, and implements the new approach when its brief says so), the model (a
  stronger role or another family), or the work (park it in its packet with the record). More effort
  on the same approach is not a change.
- **No tunnel vision.** The lead keeps several tracks moving and never lets one hard problem hold the
  machine or its attention. A parked problem is picked up again with fresh eyes. Whenever no feature
  lane is running, the next free slot goes to a feature inside the current focus, chosen for the
  systems it stresses, not to another cleanup wave (AGENTS.md, "Fundamentals, driven by features").
- A defect the owner can see (a walkthrough, a still, a capture) ranks at the top of Next, aimed at
  the root cause. During a pair walkthrough the lead launches no lane per comment (the owner's
  ruling): it reads the world for each finding (readings, picks, captures, the code a cause points
  at) and adds it to the walk's list, and the owner and the lead decide the lanes together once the
  walk is over, so related findings share one fix.
- **What the lead owes is open work it carries until it is closed** (the owner's ruling): the readings
  and verifications a landing left owed, findings not yet routed or fixed, regressions the lead's own
  process caused, and anything promised to the owner. The lead pays them continuously and never winds
  down while it owes (a summary that lists owed items is a progress report, never an end state).
  Debt the machine can pay now comes before new work (an idle machine or a just-landed batch takes the
  owed readings first: quiet legs while nothing builds, then GPU-lease legs), at a session's start,
  after a landing, after a review and at every pause.

## Rule on collisions

When two lanes' contracts collide at a merge, bisect to the exact field, then rule from the principle,
not the convenient option: for example, a replay is a function of its tape, and the authoritative
hash covers everything that drives play. When no written contract settles it, rule by the long-term
principle in [AGENTS.md](../../../AGENTS.md#core-rules), write the ruling into the contract's owning
document in the same change, and let the owner review it with the delivered batch; take it to the
owner first only when it is a product trade-off. Change a test only to match the ruled behaviour.
Each lane passing alone says nothing about the pair: the fix lands once it is shown working on the
merged code, with the evidence the collision touches (`--reproduce` for a determinism contract, the
allocation counters for an allocation law).

## Message partners

Cross-session messaging is Claude-only; Codex and Antigravity use a shared lane-named file, the
hand-back and the `Brief:` trailer. The partner sessions listed today, the habits a fresh partner
session's first brief names, the message format and how large content reaches a partner on another
machine are in [partner-messaging.md](references/partner-messaging.md).

## Route adjacent work

| Skill | Route there for |
|---|---|
| [`delegate`](../delegate/SKILL.md) | How a lane works: builds, the worktree guard, evidence, finishing and the hand-back. |
| [`verification`](../verification/SKILL.md) | The landing bar, optional checks, private CLI copies, admission and GPU execution. |
| [`review-passes`](../review-passes/SKILL.md) | Review passes in either mode, findings-only or review-and-fix: briefs, launch commands and the follow-up branch a fixing pass hands over. |
| [`boy-scout`](../boy-scout/SKILL.md) | Keeping agent-facing documents and skills in step with a change; [Writing documentation](../../../docs/development/documentation.md) owns their prose and the skill evaluation procedure. |
