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

1. **Engine work.** Lanes code continuously from the plans; the lead merges as they hand back and
   pushes the integration branch every few merges.
2. **The bulk window**, every few hours or every eight to ten merges, on the pushed tip
   ([below](#spend-verification-not-writing)). Failures go to fix lanes.
3. **A release.** A green window starts the Azure validation run on the integration branch, and the
   lead produces that head's mesh cache sets beside it (`puck world player … --target …` then
   `puck world caches produce --host azure`,
   [CI](../../../docs/development/ci.md#the-player-channel)), because the player job holds the
   channel when no set matches the build's bake identity. When the run is green, the integration
   branch goes to `main` under AGENTS.md's standing exception, and the lead watches the release to
   the end. A red pipeline is fixed on the integration branch as ordinary work, and the pipeline is
   kept fast. While the gallery is the focus, the release still builds the debug world, and a red
   release run is not chased (AGENTS.md, "Puck's purpose").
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

While the debug world is not validated (AGENTS.md, "Puck's purpose"), every boot, `compile
--validate`, sweep, benchmark and test the lead runs names a gallery root
(`worlds/debug/gallery-root.puck` or a variant), a lab under `worlds/debug/labs/`, or a test world
based on them. `puck sweep` and `puck benchmark`, which default to `worlds/debug`, always get
`--world`. Where a procedure below names a batch's sweep or route, it runs on those worlds.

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
the first build lane; while the foundation is the only focus that review is by a family other than
the author's (Codex or Antigravity).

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
merges pile up.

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
at once. Beside its own runs, the RTX 2060 partner runs one coding lane at a time and the Steam
Machine partner two (the owner's ruling), plus any research and documentation lanes. The lead
briefs a fresh partner session with the current state, the channel protocol and these limits, and
launches no partner work until the owner has agreed it.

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
  ([the roster](#select-models-and-route-findings)), not to a past verdict.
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
  churn: the areas a milestone changed most and those a silent invariant guards. While the foundation
  is the only focus, no standing cross-family pass runs (AGENTS.md, "Structural change is the aim");
  only the single review where one pays.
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
A ready lane joins the next batch and is held for nothing else: not another lane, not its review,
not a window. A lane that cannot land alone is a dependency named in its brief. While the campaign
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
- every batch runs `puck compile worlds/debug/gallery-root.puck --validate` on the merged head: two
  lanes that each fit a shared budget (the rule-work ceiling) can exceed it together;
- every check runs from a CLI and test binaries rebuilt after the merge;
- never merge into a tree while checks run against it: `puck test` reads `.puck` sources live, so a
  mid-run merge pairs new sources with old binaries. Wait, or run checks from a frozen worktree.

A merge is not finished until every line of the lane's **Found** section and every **Needs you** item
is routed: filed in its owning packet, sent to a running lane, or dismissed with a reason in the
merge report. "Pre-existing" is never that reason (AGENTS.md): a defect a lane reports as older
than its change is routed exactly as a new one is.

**Worktrees.** Keep a merged lane's worktree until its invariant review, if it has one, is back: most
review highs go back to the lane that wrote the code, which resumes in place (`SendMessage`) with its
context. Prune after the review's findings are routed, and delete the lane branch once its fix round
is merged. `puck worktree-report --into <integration branch>`
([reference](../../../docs/reference/cli.md#puck-worktree-reportremoval-report)) lists each local branch
and worktree with whether its work landed and what blocks its removal; it changes nothing. Never
remove a worktree a running review or lane still reads, and never chain a removal after its merge in
one command: remove it only after its merge commit exists.

**The batch's proof.** The sweep (`puck sweep --tour --baseline <previous report.json>`,
[CLI reference](../../../docs/reference/cli.md#puck-sweepthe-debug-worlds-sweep)) is the batch's proof
when the debug world is validated
([decision](../../../docs/decisions/engine-design.md#the-debug-world-is-the-engines-instrument)). Its
only plan, `worlds/debug/sweep.json`, runs the debug world's tools and `worlds/debug/*-tests.puck`
scenarios, many with basis `"debug"`, so `--world <gallery root>` does not make it a gallery sweep:
until a gallery plan exists the sweep does not run, and the batch's proof is the headless boot, the
windowed boots and the gallery-based test worlds. The full replay of those test worlds is the next
heavy job after a batch lands, never beside another heavy job and never a condition of landing (the
owner's ruling: the point is efficiency); what it finds is ordinary work for the next lane.

**The queue.** The open items are the batches' queue
([work packets](../../../docs/plans/open-items.md#work-packets)):

- each batch's lanes take the top packets of [Next](../../../docs/plans/open-items.md#next), one packet
  a lane, any high finding first;
- the lead re-ranks Next at each batch by payoff, folding in what landed and what the batch's checks
  and reviews found, and checks at each landing that the top of Next has lanes on it;
- a finished packet or sub-point is deleted, not ticked, once its durable fact is in its owning home
  (AGENTS.md rule 9);
- a programme's phase-scale work stays in its plan's open items, and a packet points at it.

**Pushed history.** A pushed commit is never amended: force-pushing is the owner's on every branch,
so a fix goes in a new commit. A hotfix cherry-picked onto `main` builds `Puck.slnx` in Release in
its worktree before it is pushed, because it can name a helper only the integration branch has, and
CI's payload build compiles every project.

### A look change at landing

The visual bar and the probe rule are AGENTS.md's ("The bars", "Puck's purpose");
[verification](../verification/SKILL.md#a-look-change) holds how a look is read from the world.

- The lead reads a lane's captures and sends a milestone or a doubtful case to `look-critic` when
  fresh eyes pay, at most twice per creation per wave. While the owner pairs on a place's looks, the
  owner is its critic and no `look-critic` round runs for it (the owner's ruling); the pair loop is
  [gallery pair sessions](../../../docs/plans/iteration/gallery-pair.md).
- A change is judged on what it owns: a failure the critic attributes to a filed world-wide item (the
  night lighting, a backend colour defect, another creation's defect) holds that item, not the
  change, once the lead has checked the attribution and the item has a lane or a packet line. An
  engine gap is never only filed.
- The lead never shows the owner a result it knows fails, and never frames one as progress with
  caveats.
- At the close of every session that touched a place, and at least once per milestone across places,
  the lead publishes current captures beside their reference panels with the critic's verdicts and
  queues a look lane for the worst place. Every bulk window also takes a few captures focused on
  something chosen at random; each flaw goes to the visual bar packet or a running look lane.
- A look lane gets geometry right on `puck mesh preview` (seconds, no GPU) before the lead's windowed
  slot, which then serves lamps, palette, motion and lighting only. A creation whose parts live in
  separate documents is split into lanes by document. A creation with no reference sheet gets one
  first, as a durable doc with its proportions, per-view silhouette targets and cited sources.
- A finding capture names its settle state (AGENTS.md: a capture before settling is partial and
  carries no verdict).

### The main checkout

The main checkout tracks the integration branch (the owner's ruling). Claude Code loads
`.claude/agents/`, hooks and unscoped skills from the project root, the main checkout, so a lane runs
whatever agent definitions and skills the main checkout holds. After each push of the integration
branch the lead fast-forwards the main checkout's branch to it: leave the worktree with
`ExitWorktree` (`keep`), confirm the main checkout is clean, run
`git merge --ff-only <integration branch>` there, and return with `EnterWorktree` (`path`). The main
checkout keeps its own branch name, because the lead's worktree has the integration branch checked
out; it never carries work of its own.

Before each fan-out, and after each fast-forward, run
`puck agents provenance --project-root <the session's project root>` from the lead's checkout
([CLI reference](../../../docs/reference/cli.md#puck-agents-linknative-skill-discovery)). It compares
`.claude/agents`, `.claude/skills`, `.claude/hooks`, `.claude/settings.json` and `AGENTS.md` across
the lead's checkout, the project root and the main checkout, and exits 1 naming each differing path.
On a mismatch the lead dispatches nothing until the main checkout is fast-forwarded or the session
restarts from the integration checkout. The SessionStart hook runs the same check. A session rooted
at the main checkout lists a worktree's skills only as directory-scoped variants
(`.claude/worktrees/lead-next:orchestration`), and the bare name loads the main checkout's copy.

### Coding lanes and the integration lane

Heavy verification runs in one place, one job at a time: concurrent whole-solution builds exhaust a
machine's memory (the owner's direction).

- **Coding lanes.** Within AGENTS.md's cap, the lead watches measured load (available memory, commit
  charge, CPU, live compilers and Worlds) and holds the next start when memory runs low. Admission
  holds every heavy and World start to commit headroom by itself
  ([verification](../verification/SKILL.md#what-uses-the-gpu),
  [admission](../../../docs/reference/cli.md#puck-host-loadadmission-lines-for-the-machine)), and
  `puck host load` explains a refusal numerically.
- **Reaping.** Claude Code reaps background jobs when memory runs critically low. The lead saves a
  reaped lane's tree as a WIP commit, removes the cause and restarts it with a continuation note. A
  second reap of the same lane stops it; it goes into its packet with what was running.
- **The integration lane** (or the lead acting as it) takes ready branches in the order the lead
  names, batches unrelated changes on purpose, merges each batch onto its own staging branch, and
  resolves generated-file conflicts by running their generators ([below](#launch-capabilities)). It
  runs once, on the merged result, the builds and suites [the merge touched](#land-in-batches) and
  the workloads the batch's changes declare, reports green or red per batch, and splits a red batch
  to find the culprit. The lead fast-forwards the integration branch to each green staging head and
  decides any conflict that needs judgement.
- **Counters per batch.** Busy timings hide regressions and inflate gains, so every batch that
  touches the World compares load-independent per-tick counters (body advances, contact queries,
  rules evaluations, draw records changed) against the previous tip's. While the debug world is not
  validated, the lead reads `world.counters physics` and `world.counters state` from a headless boot
  of a gallery root at this tip and at the previous one (`puck sweep --no-scenarios` would run the
  debug world's tools). It also compares the frame thread's allocated bytes per iteration from
  `host.frames` on the same boots. It reports every counter that moved more than 10%, naming the lane
  that owns each move, and bisects a jump over the batch. A sweep report stores each signal's rule
  colour (`status`) apart from its baseline comparison (`comparison`), so a tip report taken with or
  without `--baseline` serves equally; the lead keeps the tip's report under the main checkout's
  ignored scratch directory (a `tip-sweep` folder) while the sweep runs.
- **Boot before pushing.** Before pushing a batch whose merges change code a World runs (the
  authority, the schema, rules, state, search, input), the lead boots its tip headless once from its
  own shell and asks it `body.where`; a failed boot is bisected over the batch. A compile proves the
  document, not the boot. A batch that touches GPU or rendering code also gets a short windowed boot
  on Direct3D 12 (with `--debug-layers`) and on Vulkan, which never holds a push back (the owner's
  ruling): the lead pushes after every few merges as its backup, and that boot runs on the pushed tip.
  A clean stderr is not a clean boot: the boot also waits for bakes, searches the bake log for
  `empty=` groups, and takes a still in the gallery.
- **Mesh equality is a narrow tool**, evidence only for a change meant to change nothing (AGENTS.md
  rule 4).
- **A lease protocol change is a fleet event.** Lease, admission and GPU-classification files are
  shared by every CLI copy on the machine, so a change to their meaning raises `CliLease.Protocol`.
  The lead lands it promptly, then tells every lane to merge the tip and rebuild its CLI copy; a copy
  below the lease root's recorded protocol refuses to queue. The lane that raises the protocol never
  runs its own CLI's leased verbs on the shared lease root before it lands (the first run stamps the
  root and refuses every other copy); its brief says so, and it proves the change with laws over a
  private lease directory.
- **The lead's own binaries.** Run every lead verb from a CLI built at the tip, and reinstall the
  global `puck` tool ([publishing](../../../docs/reference/cli.md#publishing)) once `puck --version`
  warns that it is stale. A single-project `Puck.World` build carries no SPIR-V, so a Vulkan boot
  follows a solution build or `-p:PuckShaderSpirvEnabled=true`; the Direct3D 12 backend is named
  `directx`.
- **Workflows are a standing permission (the owner's ruling)** within the lane cap: the lead runs the
  Workflow tool whenever one pays for itself (a pipeline of write then verify), without asking. Its
  agents count toward the cap. A wider fan-out (a wave, parallel reviews or research) waits for the
  owner to ask for one, and a follow-on wave much larger than the last is stated to the owner in one
  sentence, with its cost, before it launches. A workflow agent does not take its agent type's
  `isolation`, so every writing agent passes `isolation: 'worktree'` in its `agent()` options (one
  without it edited and switched branches in the lead's main checkout), and its prompt asks for the
  full deliverable in its return value.
- **A wave** fans many small fixes out as writers and one integrator: a scout pass inventories, the
  lead triages into file-disjoint batches (each names its items, the files it may touch, and which
  batch alone owns the shared generated files), the writers build only what they touched, and one
  integration agent merges every writer branch and validates once. Write the triage under
  `.claude/scratch/` before launching writers, because a Workflow resumes only within its session. A
  scout that runs `puck` verbs uses a CLI built from the head it inventories.

Gates, parity, canaries and counters checks run when the owner asks for a qualification, on the head
the owner names. Investigating a failure is a lane of its own.
[Verification](../verification/SKILL.md#what-uses-the-gpu) holds GPU grants, lease acquisition, time
boxes and flake handling.

### Launch capabilities

The table describes configured capabilities and known launch behaviour; a grant is not proof a
command succeeded, so record runtime probes in the landing commit. The partner machines have only
Claude.

| Launch | Network | Git writes | Push | GPU | MCP | Hooks | Skills |
|---|---|---|---|---|---|---|---|
| Claude worktree agent | Harness permissions | Own-branch commits; own-tree isolation | Refused | None for a lane | Shared `puck` server | Project registration | `.claude/skills` |
| Antigravity `agy -p` | Web search (summaries) only; no page reader, no terminal network | Own-branch commits | Refused by git-safety | None for a lane | Workspace plugin registration (server `puck_operator`) | `.agents/hooks.json`; hooks start in `.agents/` | `.agents/skills.json` |
| Native `codex exec` | Configured on | Own-branch commits; checkout and common Git directory granted by profile | Refused for a lane | None for a lane | Project `puck` registration | Current definitions trusted through `/hooks` | `.agents/skills` link |
| Codex companion `task --write` | Sandbox has no network | `workspace-write` excludes Git; lead commits | Refused | No sandbox GPU | Project `puck` registration | Same per-user trust, on supported tool paths | Same link |

Codex and Antigravity resolve hooks, skills and rules from the worktree they run in, so before
handing an old branch to any lane the lead merges the integration tip into it, leaving conflicts for
the lane. Claude Code runs the main session's `${CLAUDE_PROJECT_DIR}/.claude/hooks` for every
worktree agent, whatever the agent's branch holds.

The lead drives Worlds through the `puck` MCP tools (`puck_world_start`, `puck_exec`,
`puck_world_stop`): they take the GPU lease for a windowed World, tie its lifetime to the session,
and need no stdin script. A lane starts no World; it may read and capture the live World through the
same server.

The lead's local agents can build on an unpushed lane head, so a dependent lane starts there before
the first lands; merge the landed head into it afterwards. Partners cannot see unpushed lanes: when a
partner designs against code that exists only on the lead's machine, send it those lanes' contracts
and answer its contract questions from the local code.

The lead runs any merge an agent is denied. Agents resolve conflicts in generated files by running
their generators, never by hand-merging: the world schemas, the portal's TypeScript, the model table
and the name registry (`puck schema --bootstrap`, one run for all four), the vocabulary page
(`puck vocabulary`), the console verb catalog (`puck verbs`, which boots a headless and a windowed
World over the gallery root, so a lane with a conflicted catalog asks the lead for it) and
`packages.lock.json` (`puck locks`). Work reaches `main` only under AGENTS.md's standing exception or
when the owner asks, never on a lane's request
([lane branch procedures](references/lane-work.md#branches-commits-and-pushes)).

### Antigravity lanes

AGENTS.md sets Antigravity's place beside Claude's agents and Codex. Its models are
[below](#the-antigravity-models).

- **Launch.** `agy -p "$(cat <brief>)" --model <slug> --effort <level> --settings
  '{"enableTerminalSandbox":false}' --output-format stream-json`, from a worktree the lead creates
  at `.claude/worktrees/<lane>`, as for any lane, writing to the lane log. With the terminal sandbox on no lane
  can build ([contributing](../../../docs/development/contributing.md#antigravity-user-settings)). Pass
  no `--mode`: headless flag validation rejects `--mode auto` before sign-in, and the user-level
  `agentMode: "auto"` applies afterwards. Set `DOTNET_CLI_TELEMETRY_OPTOUT=1`, since `dotnet` can die
  reading its telemetry device id. The launch goes in a reviewed script file that takes the lane,
  worktree, model and effort as arguments, because the worktree guard cannot read a
  `"$(cat <brief>)"` argument statically.
- **The owner's own session.** The lead can send a turn into the owner's open interactive Antigravity
  conversation, which the owner keeps open to watch the work (the owner's ruling): find its id with
  `agy conversations list` (status `active`), then run
  `agy --conversation <id> --print-timeout 60m -p "<message>"` (the timeout is a duration with its unit;
  a bare `3600` is refused). The `-p` goes last, because `-p`
  takes the next argument as its prompt. The reply comes back on stdout. The session's own context
  carries over, so it suits continuing work it already holds; it counts as a non-Claude lane on this
  machine.
- **Builds run outside the sandbox.** On Windows the terminal sandbox runs in every headless run,
  whatever `enableTerminalSandbox` says (auto mode turns it on), and inside it `dotnet` can neither
  write `obj/` nor read the user's NuGet.Config. A command an allow rule matches runs outside the
  sandbox without a prompt, but on Windows only `command(*)` matches
  ([antigravity-cli#619](https://github.com/google-antigravity/antigravity-cli/issues/619)), so the
  user settings carry it ([contributing](../../../docs/development/contributing.md#antigravity-user-settings)).
  Without it every build falls to a sandbox-bypass request that the CLI's safety monitor allows or
  refuses unpredictably, and a refusal's text tells the lane to stop with its work uncommitted. So
  every Antigravity coding brief says to run builds and tests with `BypassSandbox: true`, and to
  commit as it goes. An Antigravity lane may boot a World when its work needs one (the owner's
  ruling): the workspace plugin gives it the `puck_operator` tools (`puck_world_start` with its
  worktree as `checkout`, `puck_exec`, `puck_world_stop`), headless unless the brief grants a GPU
  leg, and a probe lane booted and stopped the rules lab that way with no refusal.
- **The log.** `stream-json` writes one NDJSON line per step, so `puck lanes` sees progress through a
  long read phase. The final `result` event's `response` is the hand-back (in PowerShell,
  `Get-Content <log> | Where-Object { $_ -match '"event":"result"' } | ConvertFrom-Json |
  ForEach-Object { $_.result.response }`). A coding brief asks for a short edit plan written to the
  worktree in its first steps, then edits. The lead counts edit tool calls in the log and applies
  the Antigravity stall threshold ([no bad loops](#no-bad-loops)).
  A run can also stall with its process alive and its log empty, so the lead watches the worktree for
  writes.
- **Commands.** Auto mode ignores the ask list; git-safety refuses pushes and shared-state Git
  operations. A headless run executes only commands its user-level allow list names; the
  owner-approved list allows every command
  ([contributing](../../../docs/development/contributing.md#antigravity-user-settings)), and on a
  machine whose list is narrower the run auto-denies the rest and ends with no output, so a brief that
  deletes files there says to use `git rm`. A headless run also ends when the agent goes idle waiting
  on a background task of its own, leaving its edits uncommitted, so a brief tells it to build in the
  foreground.
- **Files.** Reading outside the workspace is auto-denied in headless mode, so the lead copies any
  shared brief, findings or facts into the lane's worktree, and the brief names workspace-relative
  paths only. The lead pre-builds the lane's CLI, copies it to `<worktree>/.tmp/puck-cli/` and names
  that path in the brief. A findings-only lane writes its file under its worktree's `.claude/scratch/`
  and leaves it uncommitted (a brief that says to commit it gets a force-add the next merge carries
  into the tree). The lead copies the file out before removing the worktree, because
  `git worktree remove` deletes ignored files without asking. Shared inputs that live only in ignored
  scratch are lost to another machine, so while lanes consume them the lead pushes them to a
  temporary `backup/` branch, deleted once the work lands.
- **Worlds.** No brief grants an Antigravity lane a World while AGENTS.md holds that a lane boots no
  World; whether the owner's earlier agreement to grant renderer lanes one returns is the owner's
  call. Should it return, the brief says to read each `puck_operator` tool's input schema
  (`<appDataDir>/mcp/puck_operator/<toolName>.json`) before its first `call_mcp_tool`, to pass `world`
  on every call, and to wait for a start with `puck_world_start_wait` `timeoutMs` 60000 or more.
- **Setup.** The home policy is the block contributing records; login and trust material stay local.
  The workspace plugin exposes the MCP configuration because a bare `.agents/mcp_config.json` is not
  a discovery root.

### Codex lanes

A Codex coding lane is native `codex exec`, never the companion's `task` helper, whose sandbox cannot
write Git ([review-passes](../review-passes/SKILL.md#before-launching) holds the companion's use for a
review-and-fix pass). Its models are [below](#codex-models).

- **Launch.** Build and copy the lane's CLI as
  [verification](../verification/SKILL.md#run-verbs-from-your-own-cli-copy) describes and run
  `dotnet <lane>-cli/Puck.Cli.dll agents link` in the worktree the lead created for it. Then launch
  `codex exec --cd <worktree> -m <model> -c model_reasoning_effort='"<effort>"' "$(cat <brief>)" < /dev/null`
  from a reviewed script file, keeping the output in a lane-named log. Without `< /dev/null` a
  background launch can stop at "Reading additional input from stdin..." and never start.
- **Permissions.** A native lane commits directly; git-safety and git.rules guard shared state.
  Linked worktrees need a grant to their common Git directory and the main checkout's shared lease
  directory; discover them rather than assuming one machine's paths. An untrusted Codex hook is
  skipped: review and trust each current definition, and re-review changed ones
  ([machine setup](../../../docs/development/contributing.md#setting-up-a-machine)). A worktree another
  agent created can deny a Codex lane its `.git/worktrees/<name>` writes, so the lead creates it. A
  resumed Codex session keeps its launch sandbox: after changing permissions, start a fresh
  continuation instead of `--resume-last`.
- **World tools.** A lane that needs the `puck` tools launches without `--sandbox` or with
  `--sandbox workspace-write`; under `--sandbox read-only` it sees no `mcp__puck__*` tools. The
  repository's `.codex/config.toml` starts the same `puck` MCP launcher.
- **Decide design questions in the brief.** Codex lanes have stopped with `Brief: … blocked: how
  should …` on design questions. When a step's next move is an invariant-bearing design, the lead
  decides it in the brief (the rule, the invariant and its one door) or routes the design step to a
  Claude judgement lane; a second design-question stop in the same area changes the family.
- **Word a review brief for what it is.** Codex's safety filter can refuse a brief framed as an
  "adversarial security review" that asks it to "attack" a change, and can end a session that builds
  attack probes. A review of Puck's own access-control or disclosure code is a correctness review:
  say what the code intends, ask whether it does it, keep "attack" and "exploit" out, and ask for the
  findings file to be written as it goes. A session the filter ends hands its probes and log to a
  Claude lane rather than a rerun.
- **Capacity and stopping.** A run that ends `Selected model is at capacity` is retried once a few
  minutes later, then goes to Antigravity. Stopping a Codex lane means stopping its `codex.exe`
  process tree and the builds it started; stopping the background task that launched it leaves them
  running.
- The owner's own Codex Desktop thread holds a writer lock while it is open, so the lead never resumes
  it with `codex exec resume`; the lead and that thread talk through the owner or a file both read.

## Schedule machines

The GPU, the machine's commit and quiet time are one shared resource, and the lead schedules the
whole rather than letting each lane take it (the owner's direction): otherwise the same expensive
boots, bakes and timings run once per lane and collide.

- **One GPU leg per GPU at a time.** A second GPU leg waits or goes to another GPU. CPU work, builds
  included, runs beside it: a correctness leg's verdict does not depend on load, and a leg that times
  out under load is re-run once alone and reported as a flake
  ([verification](../verification/SKILL.md#flake-or-failure)). Booting a windowed `Puck.World` is a
  GPU leg even when only its startup is measured; a headless one is not. A wrong value under load is
  a failure whatever ran beside it, and deliberate CPU contention (a burner for a flake proof) is CPU
  work like any other.
- **Allocate by fixed capability** (CPU class, GPU, RAM, OS, network), mapped once and checked every
  turn. Free-memory and free-disk snapshots fluctuate and do not define a machine's capability.
- **Read lease pressure** with `puck lease list` (each of build, gpu and heavy with its holder, lane
  and hold time, then its queue in admission order) before starting a GPU or heavy leg and while
  draining for a window, and `puck lanes` for the same queues per lane. The lease's holder is the one
  record of who owns the GPU; a GPU that looks idle is not a grant.
- **The lead's GPU legs are batched and short.** One warm boot on the integration head checks several
  lanes' verification requests. `puck lease gpu` shares its slots between windowed Worlds while host
  admission covers each one's measured need and video memory is not full; a timing leg takes the
  lease `--exclusive`. A windowed leg is a boot, the place a request names, a presented burst while
  moving and the counters, then the World stops; two backends are two short runs. A windowed World
  holds a large share of memory within a minute of boot (`host.memory` reads it), so tune on a
  headless World. The lead's verification window outranks lane legs, and a red result goes back to
  the lane that owns it. A check that needs the owner present (their hardware, their eyes on a
  window) goes ahead of the GPU queue for a minute or two, and any timing it overlapped is
  discounted.
- **The benchmark runs once per batch** on the merged tip, never once per lane
  ([what the lead runs](../../../docs/plans/benchmark.md#what-the-lead-runs)). The standing set
  (`puck benchmark` with no `--world` or `--route`) plays the debug world, so it waits while the
  debug world is not validated. The gallery root has no `routes` row yet, so the batch plays a lab's
  own route, such as `puck lease quiet --wait 600 -- puck benchmark --world
  worlds/debug/labs/tree.puck --route tree-walk` (the tunnel lab's `tunnel-walk` and the climbing
  lab's `climb-wall` are the others). Its report is the reading for what it ran and no more: every
  frame-bar verdict names the device, size, topology and route, and the legs it lists unrun with
  their reasons. A landing never waits for it.
- **Fix the scheduler before working around it.** An admission, lease or harness defect that stalls
  work is a top fix, briefed the day it is found, never a wait every lane absorbs.
- **Measure the process as the engine is measured.** At each window, record in the window's commit
  message each lane's wall time, its time blocked on a lease or admission, and the time from its
  hand-back to its landing. A change to this process is an experiment with a success line set in
  advance (lanes landed per day, hand-back to landing, lane-hours lost to waiting), kept only if it
  wins.

**Settle windows** clear the machine for timing, scheduled by state, not the clock. Timings are owed,
not skipped: while lanes keep the machine busy every wall-clock reading is indicative, and the lead
keeps a list of the quiet-window readings owed. When to weave a window in is the lead's call alone,
never an owner question (the owner's ruling).

- **Trigger:** a wave of related lanes has landed, a decision waits on a measurement, or a few hours
  have passed. Never wait for the machine to go quiet on its own.
- **Size it to the decision.** A binary bar (a cold bake against its forcing figure) needs one or two
  samples of the candidate, not A/B pairs; a per-pass GPU question is a same-World lever toggle read
  from `world.gpu-timing` at a few stops, which needs only the GPU lease; the full quiet A/B window is
  for frame-time or CPU timing claims where noise could flip the verdict. A window that would idle the
  lanes for hours to sharpen a decision already clear is cut. Bounded `--window-seconds` slices keep
  one window from starving others; they are not a way to overlap lanes.
- **Drain:** launch no new lanes and let running ones reach a stopping point; their builds queue.
- **Hold:** `puck lease quiet --holder lead -- <recipe>` takes the build, GPU and heavy leases
  together and waits for `puck host load` to report idle.
- **Measure:** one fixed recipe so windows compare. While the debug world is not validated, that is
  a lab route's benchmark, windowed boots of a gallery root on both backends, and a gallery root's
  cold bake per backend, plus the measurement of the moment.
- **Record and release:** the numbers go in the commit message of the change the window measured; the
  owning plan says only whether its bar is met and what comes next, with no reading, date or SHA.
  Then the leases return. A reading the window could not take is the lead's to retry or route. A
  display found off is the one interruption: the lead sends the owner a push notification at once
  (the owner's ruling).
- **Sweep the corpus:** a wave's closing window also sweeps the documentation
  ([keep documents from rotting](../../../docs/development/documentation.md#keep-documents-from-rotting)).
  1. Run `puck docs links` over every hand-written page.
  2. Split the corpus into areas, one reader each, and give the least reliable reader's area a second
     full reader.
  3. Each reader sorts every page and large section into keep, shrink (with a target size), merge or
     delete before writing fix findings.
  4. Every finding is checked against the code by the lead, or by a second reader of another family
     where one pays and the foundation's no-standing-review ruling allows it.
  5. One lane applies the result; the lead reviews its diff.

  The report states each area's reader count, because consensus on findings is not coverage of pages.

**The load governor.** On any machine that hosts many agents, `puck host load` samples the machine's
load and names its state; under a watcher, `puck host load --watch` prints one line per transition
(`CAPACITY`, `LOADED`, `PRESSURE`, `GPU busy`, `GPU idle`):

- On capacity, admit the next job. Heavy and GPU jobs share the machine by measured headroom
  ([verification](../verification/SKILL.md#what-uses-the-gpu)); `puck gate` and `puck affected`
  acquire a heavy slot around each heavy suite, and a run that must not share the machine passes
  `--exclusive`.
- On pressure, admit nothing: admission waits rather than letting a running agent be killed. The
  thresholds scale with the machine and the code is their source of truth (`HostLoadThresholds.For`,
  [CLI reference](../../../docs/reference/cli.md#puck-host-loadadmission-lines-for-the-machine)).
- On GPU idle, start the next GPU leg. A device test host counts as GPU work.
- Lease admission rotates between lanes: the lease goes to the oldest ticket of the lane that held it
  least recently. A lane is the first word of `--holder` (or `--lane`), so start every holder with
  its lane's name (`--holder "bars-and-pick timing"`); `puck_world_start` takes the same `holder` and
  `lane`. A killed waiter leaves a ticket the next waiter drops
  ([CLI reference](../../../docs/reference/cli.md#puck-leaseshared-machine-work)). CLI copies of
  different ages can disagree on the scheduling policy and leave a resource unclaimed: stop the old
  queued caller (`puck lease gpu --help` states the policy).

**Processes.** An agent stops only the processes it started, by the PIDs it recorded at launch, never
by a command-line pattern: a filter on a common string matches other lanes' builds and tests, which
then fail with verdicts that are not evidence, and must re-run their failed legs alone. A brief that
starts background work says to record each PID and stop only those. The lead may stop a hung process
that belongs to one of this repository's worktrees (the owner's ruling): when `puck lease list` shows
waiters stuck on "waiting for host capacity" with the lease idle and `puck host load` names an idle
`start … ready=False` row, the lead stops it, tells the owning lane, and treats the hang as that
lane's finding.

Every `dotnet build`, `msbuild`, restore, pack and publish passes `-nodeReuse:false`, in every
family's brief, because a reused MSBuild node outlives the build and holds memory. `dotnet test`
never takes it ([verification](../verification/SKILL.md#build-before-you-test)).

## Select models and route findings

**Default to the cheapest model that does the job well** (the owner's ruling, after seeing Opus picked by
default even for parsing). Reading, parsing, searching, tallying, fetching pages, reading logs and captures,
mechanical edits and specified implementation go to Haiku (`scout`), Sonnet (`implementer`) or the web-fetch
agent. A partner session follows the same rule. Opus is chosen only for a named reason: an unknown cause, an
invariant, or a design call. A brief names that reason in its family line, and a lane that turns out simpler
than its brief is finished on a cheaper model.

**Cheap models first, strong ones for the hard parts, the other families liberally** (the owner's
ruling): a cheap model (Sonnet `implementer`, Haiku `scout`, Antigravity's Hydrogen) does whatever it
does well; Opus (`specialist`) and Antigravity's Carbon take the hard coding problems, bugs and the
work that needs the strongest judgement; Codex and Antigravity are used liberally beside them for
diagnosis, second opinions and implementation. AGENTS.md sets the lead machine's cap and how its
non-Claude slots alternate between Codex and Antigravity, and which models are not routed.

Every family implements. Choose the model and effort per lane by the factors that matter for it
(AGENTS.md, "Models are chosen intelligently, never religiously"), and state the one-line reason in
the brief:

- how hard and open the work is;
- what an undetected error costs;
- cost and speed per task rather than per token;
- a reviewer from another family than the author;
- the environment the work needs;
- measured results on that kind of task.

**A lane's caveat is not a landing condition the lead accepts on the owner's behalf.** When a
hand-back names a failure mode the change introduces (a rate limit, a cliff, a race), the lead fixes
it in the same wave or holds the change. A caveat that would break a bar or the hosted world under
ordinary operation is a defect. A finding is never reclassified to let a lane land: the lead checks a
reported defect against the current files and rules on it itself, whatever a peer recommends.

**An optimization found is dispatched at once** (AGENTS.md). Every hand-back's Found list and every
research hunt is read for optimizations the same session, and each goes to a lane before the next
wave: a specified one (an index rebuilt per call, a hand-rolled helper with a shared home, a copy, an
allocation in a loop) to a cheap model, batched by area; one whose correctness rests on an invariant
(GPU retirement, determinism, a cache's invalidation) to Opus, Codex Sol or Antigravity's Neon or
Carbon. The lead's scratch list holds one only between waves.

**Concept art and other image generation** go to Codex as the primary artist and judge (the owner's
ruling): its `image_generation` tool makes the images and its verdicts decide which to keep, and a
Claude partner writes the brief and checks verifiable constraints, overruling only a hard-constraint
violation. On a machine without Codex, art goes to Antigravity or a Claude lane. A feature that needs
visual reference gets an art lane beside it, its pack under `docs/game/art/` written before or while
the feature lane builds. Every panel passes the written audit in
[concept art review](../../../docs/game/art/README.md#concept-art-review), and the lead reviews every
panel before merging.

### The Claude roster

Delegating to subagents needs no one's permission. When the owner pairs with the lead, the lead stays
free for that conversation and subagents do the work. The lead writes briefs, inspects results, merges, runs the verification and reports. Each
agent under `.claude/agents/` has a description saying what it takes and what it does not, and the
lead routes by those descriptions; the table holds what they leave out:

| Agent | Model | Effort | Worktree | Preloads |
|---|---|---|---|---|
| `scout` | Haiku 5.5 | medium | none | `content-search`, `symbol-analysis` |
| `implementer` | Sonnet 5.5 | high | own | `delegate` |
| `reviewer` | Opus 5.5 | high | none | `delegate`, `review-passes`, `content-search`, `symbol-analysis` |
| `look-critic` | Opus 5.5 | high | none | none |
| `specialist` | Opus 5.5 | high | own | `delegate` |
| `principal` | Fable 5.2 | high | own | `delegate` (not routed for now, AGENTS.md) |

- A brief with a known cause or a specified result goes to `implementer` even when it is large;
  length alone is no reason for a stronger role.
- The work where the strongest judgement changes the outcome (a design, an architecture, a design
  review, breaking a spiral, a hard diagnosis) goes to `specialist` at `xhigh` or `max` effort, or to
  Antigravity's Carbon, and the brief says why.
- Escalate when quality or progress calls for it: a stalled lane moves to a stronger role or another
  family, never to a third attempt on the same footing.
- Spread implementation across `implementer` and the other families so ready work never waits for a free slot, and
  give the other families specialist work whenever a slot is free (a diagnosis, an invariant-heavy
  implementation), not only the leftovers.

Pass `effort` on the Agent call to move one lane up or down: `xhigh` for long agentic coding on a hard
lane, `max` only when correctness outweighs cost. Opus 5.5 and Haiku 5.5 run at `medium` when nothing
sets an effort, which is why each agent file names one. Pass `model` only to put a role on another
model.

Writers run in their own worktree (`isolation: worktree`), branched from the lead's HEAD
(`worktree.baseRef` in `.claude/settings.json`), so their edits never touch the checkout the owner is
pairing in. A Claude agent writes only inside its own worktree; to continue a branch another lane
holds, brief the agent to fast-forward its own branch to that branch first. The harness removes a
Claude lane's worktree the moment it ends, so a document deliverable travels in full in its
hand-back, and the lead saves it to the main checkout's `.claude/scratch/` on arrival
([lane work](references/lane-work.md#delegated-work)).

Every agent reaches the live World through the session's `puck` MCP server. That World runs the main
checkout's build, so a lane's edits run only after the lead merges and reloads, or in a World the lead
starts for the lane's worktree with `puck_world_start` (`checkout`: the worktree's absolute path; it
builds that worktree's sources first when needed) and ends with `puck_world_stop`, never with a
hand-written boot line or a PID kill. The tool passes `--devices none`, its own state directory and
`--control`, and a `windowed: true` start holds the GPU lease until the World exits. Reads and
captures of the live World are always allowed; a brief names any live mutation a lane may make. The
machine belongs to the agents (the owner's ruling): the lead boots a World for a check and stops it
when the check ends, and leaves one running only when the owner asks to play or pair in it.

### Codex models

Codex runs any model but Astra (`gpt-6.2-astra`, not routed for now, AGENTS.md); Sol (`gpt-6.2-sol`)
is the default, a peer of `specialist` and `implementer` for implementation, diagnosis,
invariant-heavy work and review. Pass the model and effort on every launch
([review-passes](../review-passes/SKILL.md#before-launching)). Sol takes `low` to `max`, defaults to
`medium`, and refuses `none` and `minimal`. The companion's `--effort` stops at `xhigh`; `max` needs
`codex exec -c model_reasoning_effort='"max"'`. Raising effort never supplies a missing file, tool or
permission; fix the brief first.

### The Antigravity models

Antigravity runs Google's Gemini 4 models ([its launch](#antigravity-lanes)). Every launch names its
model and effort (`--model <slug> --effort <level>`), so the home default never decides a lane;
`agy models` lists the slugs the signed-in plan offers. Google positions them as follows
(blog.google's launch posts, and antigravity.google/docs/models for tiers, efforts and the
Orchestrator):

| Model | Slug stem | Role | Effort |
|---|---|---|---|
| Carbon | `gemini-4-carbon` | The frontier model: long-horizon coding, security work, hard diagnosis, a design critic | `low` to `high` |
| Neon | `gemini-4-neon` | The default, peer of Opus and Sol: implementation, review, a synthesis voice; it costs less than Argon and leads it on Google's published scores | `low` to `xhigh` |
| Argon | `gemini-4-argon` | The previous default, more efficient per turn than Carbon; use it where a lane's measured record favours it | `low` to `high` |
| Hydrogen | `gemini-4-hydrogen` | The fast tier, peer of Sonnet: specified implementation, UI prototyping, computer-use and multimodal work | `low` to `xhigh` |

The family is strong at repository issue fixing, app and UI generation, security remediation and
large-context analysis (about a million tokens through the API; Antigravity's docs give Neon up to
512K inside the tool).

The Orchestrator models (`gemini-pro-orchestrator-neon`, `gemini-pro-orchestrator` for Carbon,
`gemini-pro-orchestrator-argon`) keep one agent: the named model plans read-only, Hydrogen edits and
runs the tests, and control returns to the planner when the executor meets friction. It works
headless, takes no `--effort`, and fits a lane because it is one agent; Antigravity's parallel modes
(`/swarm`, subagents, Boost, Teamwork) start sub-agents, which a lane never does, and a brief says so.
Whether an Orchestrator lane beats a single model on Puck's work is unmeasured, so a lane whose
measured checkpoint regresses is given a decision there (fix it within a stated budget, or split the
losing part out and land the rest), and the [stall table](#no-bad-loops) sets how long an Orchestrator
lane goes without a measured commit.

What its sandbox cannot do is an environment fact; a run's `init` event lists the tools it declares,
so check it rather than this paragraph. A headless run has web search (`search_web`, summaries naming
their pages), no terminal network and no GPU. So a brief tells it it may search, copies any page whose
exact text matters into its workspace (or pairs it with a lane that opens pages), asks it to cite only
what it opened and quoted and to mark search-summary facts as such, labels hypotheses, and sends cost
questions with a measurement attached or to the lead. Its reviews have quoted text no revision held,
so a review brief asks it to paste each quotation from the `view_file` output that showed it, and the
lead reopens every quotation a finding rests on.

A run that ends `RESOURCE_EXHAUSTED` ("Individual quota reached … Resets in …") stops every
Antigravity lane on that account within minutes, mid-edit and uncommitted. The lead commits each
stopped tree as a WIP commit on its lane branch, copies out any findings file, and hands the work to
another family with the WIP commit and the original brief. A review whose findings file has every
section is complete as it stands. Relaunch nothing on Antigravity before the named reset, and spread
a wave across families so one quota cannot stop it all.

### Family balance and review routing

**No model is punished for a few failures (the owner's ruling).** A failure is first read as a
prompt, setup or assignment problem and fixed there; a family is kept from a kind of work only after
a long, established record of failing at it. Lessons from incidents are setup fixes and verification
habits, never standing verdicts, and they are re-tested with a fair, well-briefed assignment of the
same kind compared against the other families. Several models on one idea are valuable even when one
writes poor code: divergent proposals, a third critic on a design, a large-context read of a whole
subsystem, a second synthesis voice. Every family's citations, `file:line` claims and cost claims are
checked by another reader before a plan relies on them.

Judge the family balance lane by lane. It is not a quota and not a reason to reassign work under way,
and owner steering adjusts judgement without hardening into a rule. At each batch, ask whether its
Antigravity-fit work (portal or UI work, a synthesis voice, the reviews and audits that run) went to
Antigravity, and name the reason when it did not.

The lead rules on what a review raises: a scoped fix, an open item in its
[work packet](../../../docs/plans/open-items.md#work-packets) with a severity and one owner, or a
dismissal with its reason. There is no second round. A pushed branch can be reviewed from any
machine's session; a local-only lane needs the lead's own slots, so when they are full, reviews of
pushed branches go to partners.

## Audit the process before the owner does

The lead's job is throughput of landed, correct code; a process defect the owner has to point out is
a lead failure. Measure what the owner cares about, not machine load alone:

- time from a lane's last commit to its landing on the integration branch;
- lane slots not implementing right now;
- each family's implementation and review turns in the current wave (a reading, not a quota);
- the board's age against the newest lane change.

Read lane state with `puck lanes` ([reference](../../../docs/reference/cli.md#puck-lanesone-line-per-worktree)),
never an ad hoc scan of the worktrees: one line per worktree with its commits ahead, changed files,
last commit, newest write, log exit, lease state and a `STALL` mark. Run `puck lanes --watch 0`
(until cancelled; a timed watch ends and misses later finishes) as the one background monitor: it
prints only a lane finishing, stalling or resuming, a lease changing, or a lane appearing or leaving.
Re-arm it only after the previous watcher has ended or been stopped (`TaskStop`), and still run
`puck lanes` for `done` rows at every hand-back and before every status report. A findings-only
lane's launch writes `<worktree>/.claude/scratch/<lane>.task` holding `mode: findings-only` and
`report: <its findings path>`, so `puck lanes` judges it by its log and report, and tells a delivered
report (`reported`) from a process that exited without one (`exited`). A review that writes findings
as it goes reads as `reported` before it ends, so act on its file only after its process has exited.

Arm the recurring audit as a background monitor, which reports while the lead is busy; a session
cron fires only when the lead is idle and misses the drift it exists for. On each audit, act on what
degraded in the same turn: a ready lane waiting more than an hour for a batch, an idle slot with
ready work, a lane held for anything but the next batch, a stalled lane, or a stale board.

When an owner correction reveals a process rule, change the skill that drives the behaviour (this
one, `review-passes`, `verification`, `delegate`) in the same turn. Generalize it first (the owner's
ruling): name the behaviour the correction points at, write the principle that prevents the whole
pattern, and keep the incident only as its case. Two narrow rules for one pattern mean the principle
was missed. Write the intent rather than quoting the owner as the rule (AGENTS.md rule 9).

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
  strongest-judgement lane, [the roster](#the-claude-roster), steps back over the design and the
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

Cross-session messaging is Claude-only. Codex and Antigravity use a shared lane-named file, the
hand-back and the `Brief:` trailer.

AGENTS.md names roles, never machines, so this is where today's partner machines are listed (the
hand-off in [open items](../../../docs/plans/open-items.md#the-partners) keeps the matching table
and what each is working on). Update both when the team changes.

| Session | Machine | For |
|---|---|---|
| `puck-mmo-desktop-2060-remote` | the RTX 2060 machine | stands in for a consumer: the clean player install, readings against the 2060's bar, a second judge of looks, and code on its own branch |
| `puck-mmo-steam-machine-remote` | the Steam Machine (SteamOS, AMD, Vulkan only) | the Linux and RADV bring-up, then runs and benchmarks on that platform |

**A partner session's working habits.** A fresh partner session does not know Puck's tooling, so
the lead's first brief to it names these habits, and the partner re-reads them at each session
start:

- **Read first:** AGENTS.md, then the owning skill for each area it touches, loaded through the
  Skill tool: `verification` before claiming anything, `puck-world` before running a World,
  `content-search` and `symbol-analysis` before searching, and `delegate`'s rules on builds,
  processes and commits.
- **Worlds only through the `puck` MCP tools:** `puck_world_start` (with `checkout` set to its own
  worktree, `windowed`, and `holder` and `lane`), `puck_world_start_wait`, `puck_exec` for console
  verbs, `puck_capture_frame`, and `puck_world_stop`. Never a hand-written boot line, a background
  shell or a PID kill: the tool passes `--devices none`, takes the GPU lease and ties the World to
  the session, and a background-shell World is killed by Claude Code's memory reaper. At session
  start, `puck_worlds` lists Worlds it owns, and it stops any that nothing uses.
- **Its own CLI:** it builds the CLI from its tip and runs every verb from that copy
  ([verification](../verification/SKILL.md#run-verbs-from-your-own-cli-copy)), and reinstalls the
  global `puck` tool when `puck --version` warns that it is stale.
- **Puck's own instruments:** `puck search -M 0`, `puck references` and `puck declarations` for
  code questions, and `puck host load`, `puck lease list`, `puck lease gpu`, `puck lease quiet` and
  `puck benchmark` (reading its `conditions`) for the machine and its readings.
- **Commands the harness can see:** every program name written out literally; tracked files changed
  through the edit tool, never `sed -i`, redirects or scripts; long runs with `run_in_background` or
  `Monitor`, never a sleep loop; `-nodeReuse:false` on every build; only processes it started
  stopped, by recorded PID.
- **Its own platform:** on Windows the PowerShell tool with forward-slash paths; on Linux bash,
  Vulkan only. [Setting up a machine](../../../docs/development/contributing.md#setting-up-a-machine)
  and the [toolchain cautions](../../../docs/development/contributing.md#hardware-and-toolchain-cautions)
  cover the per-platform hazards, and a missing tool goes to the owner, who decides any change to
  the machine.

Keep messages short, with a self-contained first line:

```text
[<brief id>] <started|progress|done|blocked|question>: <sentence>
```

Put large content in a lane-named file under `<worktree>/.claude/scratch/<lane>-*` and carry its path
in the message; it never goes on a pushed branch, which carries the lane's commits, not its analyses,
logs or notes. Silence is not agreement.

A message arrives in the partner's session as a user turn, so state your role, the ask and where to
reply. Message only the lane the owner named, and never relay through a third agent what the
recipient can read itself. Work already in flight can land after a stop order, so expect one more
report. The session-messaging tools load on demand, so a brief that expects a reply says to load
them. A session cannot read its own id: ask for replies to the session the message came from, and
address a peer on another machine by its listed name, which survives a restart where its bridge
address does not.

## Route adjacent work

| Skill | Route there for |
|---|---|
| [`delegate`](../delegate/SKILL.md) | How a lane works: builds, the worktree guard, evidence, finishing and the hand-back. |
| [`verification`](../verification/SKILL.md) | The landing bar, optional checks, private CLI copies, admission and GPU execution. |
| [`review-passes`](../review-passes/SKILL.md) | Review passes in either mode, findings-only or review-and-fix: briefs, launch commands and the follow-up branch a fixing pass hands over. |
| [`boy-scout`](../boy-scout/SKILL.md) | Keeping agent-facing documents and skills in step with a change; [Writing documentation](../../../docs/development/documentation.md) owns their prose and the skill evaluation procedure. |
