---
name: orchestration
description: "Leads Puck lanes: briefs, agent and model choice, landing, branch and worktree cleanup, GPU and build scheduling, settle windows, owner questions, routing findings; review-passes runs reviews."
---

# Orchestration

The lead's procedure for coordinating lanes, machines and merges. [AGENTS.md](../../../AGENTS.md) holds the rules every agent follows (branch authority, lane caps, the focus, owner-only actions), and the [`delegate` skill](../delegate/SKILL.md) holds how a lane works; this skill does not repeat them. Load [lane work](references/lane-work.md) before branch operations, delegation or a long run.

## Plan from the milestone

The lead keeps four loops turning at once, none waiting on another:

1. **Engine work.** Lanes code continuously from [the wave plan](../../../docs/plans/wave.md); what has handed back lands together at the next landing window.
2. **The bulk window**, every few hours, on the pushed tip ([below](#spend-verification-not-writing)). Failures go to fix lanes.
3. **A release.** A green window starts the Azure validation run on the integration branch, and the lead produces that head's mesh cache sets beside it ([CI](../../../docs/development/ci.md#the-player-channel)). When the run is green the integration branch goes to `main` and the lead watches the release. A red pipeline is ordinary work on the integration branch.
4. **The consumer machine.** Each release's player build goes to a partner's clean player install, which plays it locally and against the hosted server and reports against its own device's bar.

Plan backward from the milestone's critical path, inside AGENTS.md's focus: put the best-fit lane on the least-prepared item. Never queue filler to keep a slot busy. An engine gap a lane, critic or review names goes to the front of its area's work, and a defect found in a lab or standard document goes to a lane the same session. The owner has given standing approval for continual work on visual quality and performance inside the focus, structural replacements included: one shown to improve the engine is built without a proposal, since the owner reviews the code. Brief the owner before a new direction outside that approval.

Every boot, validation, sweep and benchmark the lead runs names the fresh debug world, a gallery root, the official world, a lab, or a test world based on them, never `experimental/`. `puck benchmark` defaults to the official world's `gallery-quick` and `gallery` routes; `puck sweep` and `puck_world_start` default to the gallery.

**Owner questions.** When the owner asks what the lead thinks, the lead answers and waits; it launches lanes on that direction only when told to. Before putting a question to the owner, look for the ruling or decision it follows from. A question a ruling or recorded contract answers is the lead's to decide and record; two contracts that disagree are the lead's to rule ([rule on collisions](#rule-on-collisions)); a look value goes to no one. Only what the engine should do, where nothing written reaches, goes to the owner. Every item that waits on the owner, a decision or a review, is written into [the owner's page](../../../docs/plans/owner.md) when it arises and deleted once ruled, so nothing is lost to chat or compaction.

**Winding down.** When the owner says to let lanes wrap up, start no new lane and send running lanes nothing; each finishes its brief, and what handed back by the named cutoff lands in one batch. A session that starts during a wind-down records findings as open work and starts a lane only when the owner asks for it.

**A feature the owner asks for** has one owner and a definition of done before any mechanism lane starts: the feature as the owner described it, acceptance criteria checkable by capture, counter or state reading, and its world authoring as lanes of their own. A gap inside the feature's scope is the feature's work, never an open item. It is accepted by an end-to-end capture series against the owner's words, not by its lanes' separate evidence.

## Work as one team

The machines are one team, run from a plan, not from the inbox. The owner should never have to supervise for efficiency.

- **One wave plan, in git.** At a wave's start the lead writes `docs/plans/wave.md` (each item, its one owner, its dependencies, the landing times) and pushes it. Every lead reads it and updates its own rows; a message only points at the file.
- **Machines own areas end to end** ([the partners](../../../docs/plans/open-items.md#the-partners)). A finding goes to its area's owner. Chained work stays with one owner; otherwise the dependent lane starts from the other's branch and both land in the same window.
- **Fixed landing windows, one check each.** Whatever reached `origin` by a window's time lands in one batch. A lane hands back with its own build and is pushed at once, without rebuilding. The lead's batch is the single integration check ([land in batches](#land-in-batches)).
- **Live checks belong to every window.** Boot the gallery windowed on D3D12 and Vulkan, wait for `world.wait bakes`, and read `world.rule.failures` and the log beside a settled capture.
- **Verification is split by what each machine proves.** The lead machine runs the integration check, both backends, live state, quiet-window timing and looks. The machine of another OS and GPU family checks each pushed tip on its platform and joins the lead's authority as a remote client. The weaker machine checks each pushed tip against its own bars from its clean player install. Partners verify pushed tips, never individual branches.
- **A partner session is a peer lead.** It builds, boots, joins and measures on its own hardware without waiting to be told, takes `puck lease gpu` for its GPU legs, runs up to its lane cap, and starts its wave rows from the plan without being briefed. A session mode the wave sets for the partners overrides this ([the performance campaign](../../../docs/plans/wave.md#this-session-the-performance-campaign) makes them read-only measurers).
- **A session owns its machine's Worlds.** A World no live lane uses, including one an earlier session left, is stopped (`puck_world_stop`) as soon as it is found.
- **Coordination is a habit, not a tool.** A coordination failure is fixed in this skill, never with a new verb, queue or board.
- **Every machine always has one leap in flight.** A leap is a structural campaign on a fundamental (frame time, bake time, memory, the edit loop) with a named figure, a reading of it before, and the target the change must reach (AGENTS.md, "Structural change is the aim"). It holds a lane slot for as long as it runs, ahead of fixes and cleanup, and it is built through to its payoff, not handed back at each landable step. Cleanup, review fixes and doc work fill the remaining slots. A session that ends a wave with only fixes and cleanup landed has missed its leap, whatever else it closed.
- **A slot is refilled in the turn it frees.** When a lane hands back, the next brief starts before any other work: merging, replying and landing come after. An empty slot while Next has work is a lapse the lead records in the wave's audit.

## Write and track assignments

A brief gives the outcome and the constraints, never the method or the order of edits, and ends with the lane's own next one or two items so it keeps working without waiting. Each item has exactly one owner. The lead splits work across lanes, and a lane may split its own across sub-agents (AGENTS.md). [Lane work](references/lane-work.md#delegated-work) lists what every brief contains. Add:

- an id, used in the brief's file name, the `Brief:` trailer and every message;
- its family and model with a one-line reason ([select models](#select-models-and-route-findings)); a batch briefed entirely to one family is a lapse to correct;
- the base commit, verified by the lead;
- the finish line (the code written and a build of what it touched, every run or look handed back as a verification request), the stopping condition, and the grant. A finish line never asks for a whole-solution build, a suite or a benchmark;
- the premise, checked in the code by the lead first: a packet's claim of what is missing or what causes a cost is a lead, not a fact;
- the existing mechanisms the change must reuse, found by capability and checked to own it, and that no second one may be added. When the owner is unknown, name the capability and the shared home to search;
- for a lane that builds a mechanism, a **Systems considered** section in its hand-back, read before merging;
- for a probe, the probe rule in the lane's own words: it stops at an engine limit and leads its hand-back with what the engine could not do;
- for a change to a shared system (field, bake, lighting, materials, input), the gallery exhibits it reaches, as verification requests;
- for a lane that may delete, what it may delete;
- for a Codex or Antigravity lane, an instruction to read the `delegate` skill first.

**The proper fix.** A brief asks for the fix at the cause and never lists a stopgap as acceptable, because a lane takes the cheapest option offered. When the proper fix is unknown, the brief asks the lane to find it; a mitigation that lands meanwhile is recorded as one, beside the open item that removes it. When ruling between options, the structural one wins unless a measurement shows it pays nothing.

**Premises.** When a brief proves wrong, recall every lane working from the same premise before answering the lane that found it. A lane showing stale-rule behaviour gets a fresh session for its continuation.

**Invariants.** Work whose correctness rests on an invariant (a cache and its invalidation, a concurrency primitive and its wakeups, a trust boundary) gets a short written design, and its brief names what enforces the invariant: the compiler, a single door or a derived view, never "every caller remembers". Where a review pays, it runs beside the build, by another family. When a second fix in one area meets the same defect class, brief the one chokepoint that makes the property structural.

**Splitting.** Partition a performance sweep by target type or method, never by benchmark scenario, since scenarios share hot code.

**Continuations.** A continuation whose cause is already traced is an implementation lane for a writer, with the cause and ordered steps handed over. A lane that hands back with only documents changed, when code was asked for, has stalled.

**Research rounds.** Before briefing a step that decides how a pipeline works, check that a research round covered that design. If none did, run one: researchers from several families, one focus each, then one synthesis weighing Puck-native combinations beside borrowed techniques. A synthesis that shapes much later work gets one findings-only review by another family, run beside the first build lane.

**Bases.** Verify a base with `git merge-base --is-ancestor <base> <integration-head>` (check the exit status) and count commits behind with `git rev-list --count <base>..<integration-head>`. Launch a worktree-isolated agent only while the lead's shell stands in the main checkout: the harness bases the new worktree on the shell's current checkout, so a launch made from inside another lane's worktree carries that lane's unmerged branch.

**Where plans live.** The lead's scratch notes live under `<worktree>/.claude/scratch/` and hold only the next hour. Anything another session needs goes into `docs/plans/` and is pushed. A lane branch is merged, pushed as `lane/<id>` while it waits, or deleted once superseded; before deleting a branch, search `docs/` and `.claude/` for its name and retarget the citations. A delegate deletes the plan items its change closes and files what it found into the owning packet.

## Spend verification, not writing

Lanes code; the lead merges, builds and tests in bulk. The lead runs a bulk window on the merged tip every few hours or every eight to ten merges: the full build, the test suites, a headless boot, windowed boots on both backends, the `world.iteration` loops and queued counter checks, stills at key places and quiet-machine timing. The suites are information, not a gate (AGENTS.md, "The code outranks its tests"): a red test is routed as work and decided from the code, and a green window means no build, boot or live check failed. A failure goes to a fix lane; no lane waits for the window. Past ten merges with no window, the window runs before any new brief.

**The window reads the world, not only the build.** Walk the gallery and every changed lab as a player would and read the signs and plaques against what stands there, checking each finding against the document's numbers. A defect arithmetic shows (a gap, an overlap, a wrong sign, placeholder text) gets a static check where one can hold it.

| Phase | Who and when | Evidence | Never |
|---|---|---|---|
| Iterate | every lane, in parallel | a build of what it touched and the checks that read its tree; load-independent counters | a timing claim, a World boot, a suite, a re-run for confidence |
| Integrate | the lead, once per landing batch | a headless boot of the tip, `puck docs links`, the reproduce replays, windowed boots on both backends and the benchmark | per-lane repetition of the same checks |
| Measure | the lead, in a quiet window after each batch | each running leap's figure first, then the timing questions lanes named in their hand-backs, run as alternating paired runs under the quiet lease | a lane timing its own change; a window with no stated end; a batch with a leap in it and no reading of its figure |

A quiet window has a stated end, named when it opens; a lane resumes at that time if no close message came first. Wall-time questions run through `puck measure` ([timing requests](../verification/references/timing-requests.md)).

**What the lead checks:**

- **Review-only classes early, never gating.** A change in a class [hazards](../../../docs/development/hazards.md#silent-invariants) marks review-only has its review started the moment it hands back, and the lead reads its diff for that hazard before merging; it lands on its evidence without waiting for the review.
- **Speed claims land on counters** (allocated bytes, step counts, `world.budget` work) after showing that the steady state runs the changed path. The timing question goes to the measure phase.
- **A disturbed run is not a timing verdict.** `puck benchmark` marks a run DISTURBED when other load, another World or a held-down clock tainted it, and `compare` refuses one; read `conditions` before using any figure.
- **Every lane's claims are checked against the code**, whatever its family.
- **Batch unrelated areas together**, which also exposes breakage between them. Isolate a change only for a baseline benchmark, a determinism change or a regression hunt.
- **Re-run a lane's claim** only when it sits in a hazards class or reads wrong.

**Improve by reading, not by reviewing diffs.** Every lane reads around the code it touches and fixes what it finds ([`boy-scout`](../boy-scout/SKILL.md)). Until lanes stop leaving duplicates, each wave ends with a deduplication and cleanup sweep of the areas it touched; every duplicate a sweep finds is a lapse in a lane's process, and the lead fixes its cause in the brief, the skill or the duplicate scan. When sweeps come back empty, they stop. Fresh eyes come as area fix passes scheduled by risk ([review-passes](../review-passes/SKILL.md)). A finding too large for its pass goes into its [work packet](../../../docs/plans/open-items.md#work-packets) with severity, owner, file, line and failing case, and is rechecked against the code when the packet is next worked. The lead may revert a landed change when leaving it in is worse than removing it. Before `main` moves, a green bulk window and a green Azure validation run are the bar; to rehearse a release without deploying, run `gh workflow run azure.yml --ref <branch> -f deploy=false`.

## Land in batches

A lane is ready when its code is written, it has merged the integration tip, and on that head it built what it touched and ran its tree checks, its duplicate scan and `puck docs links`. A ready lane joins the next window's batch and waits for nothing else. A red test or check is the next piece of work, never a reason to stop landing.

Before merging a writing lane:

- run `puck landing handback --against <integration> --checkout <lane worktree>`, which checks the `Brief:` trailer, subjects, `Co-Authored-By` trailers, plumbing-built commits and `puck docs links` at the lane's head;
- run `puck scan --only duplicates --against <integration> --head <branch>` from the integration tip, read every hit, and send real duplicates back to the lane (or the next wave's first lane);
- compare the branch's deleted files (`git diff --diff-filter=D`) with what the brief allowed;
- run `puck docs links <file>` on any report before acting on its citations.

The lead's batch is the one integration check, and the lead pushes only when it passes:

- build `Puck.World` and `Puck.Cli`, regenerate shaders and schema, and run `puck schema --check`;
- `puck compile --validate` every root under `worlds/gallery`, `worlds/official`, `worlds/debug` and the labs;
- the reproduce replays of the test worlds the batch touches;
- a whole-solution Release build (`Puck.slnx`), which catches test projects no branch's check compiled;
- a headless boot of one world from the merged tip (`puck_world_start`, a lab is enough), read with `world.rule.failures`: a build cannot catch a crash at startup, such as a static initializer that runs out of order;
- a new project reference from a packable project runs `puck nuget pack --output <scratch> --no-build`;
- a world-document change is shown by booting the world;
- `puck docs links`, since two lanes that each pass can break each other's citations;
- every check from binaries rebuilt after the merge;
- never merge into a tree while checks run against it.

A merge is finished only when every **Found** and **Needs you** line is routed: to its packet, to a running lane, or dismissed with a reason ("pre-existing" is never one). Worktree pruning, the main checkout, the integration lane and look changes at landing are in [landing.md](references/landing.md).

### The main checkout

The lead machine develops on its own pair branch, which the main checkout holds; the lead merges it into the integration branch at landing, never committing there directly (the owner's ruling, [landing.md](references/landing.md#the-main-checkout)).

### Coding lanes and the integration lane

Heavy verification runs in one place, one job at a time ([landing.md](references/landing.md#coding-lanes-and-the-integration-lane)).

### Launch capabilities

What each launch route can do, and how generated-file conflicts are resolved: [lane-launch.md](references/lane-launch.md#launch-capabilities).

### Antigravity lanes

Brief rules: [lane-launch.md](references/lane-launch.md#antigravity-lanes). The launch: [partner-launch.md](references/partner-launch.md#antigravity-lanes).

### Codex lanes

A Codex coding lane is native `codex exec`, never the companion's `task` helper: [lane-launch.md](references/lane-launch.md#codex-lanes).

## Schedule machines

One GPU leg per GPU at a time; lease pressure, settle windows, the sweep and process hygiene are in [machines.md](references/machines.md).

## Select models and route findings

Pick the cheapest model that does the job well and state why in the brief. The factors, the Claude roster, the Codex and Antigravity models and family balance are in [models.md](references/models.md). The session-start audit of landing time, idle slots and `puck lanes` is in [process-audit.md](references/process-audit.md).

## No bad loops

- Retry an unchanged failing step once. If it fails again, stop, record what failed, and take the next authorised item.
- A probe (a creation built to push the engine) gets two look-critic rounds per creation per wave; a third failure changes the approach or goes to the owner. A creation that still misses the bar may land as a material improvement, with its failures and the engine gaps it met stated in the commit.
- (owner) A run the harness or the OS stops for low memory is a defect signal, not an interruption. Restart it without asking the owner, and record what each process held while it ran (per-process working set and commit beside free memory, sampled every few seconds into the lead's scratch). Then route the cause as a wave row: an estimate that admitted too little, an unpriced holder, or a leak. A second kill of the same run goes to a lane before any third attempt.
- (owner) **A hard wall gets one owner and a replacement, not a lane per symptom.** When an area, such as memory or the bake, needs a second fix in a wave, on any machine, or the area-churn audit marks it ([process audit](references/process-audit.md)), the lead stops routing its findings as separate lanes. A brief for a fix names what it deletes; a fix that only adds a mechanism to an area that already has one is a redesign signal, not a landing. One owner inventories every mechanism in the area, with the question each answers and which ones override each other. That owner designs the replacement and builds it through, deleting what it replaces, the wave's own patches included. Partners send findings as design input and change none of the area's code meanwhile.
- Every wait has a deadline. Start a long run in the background and take its exit notice; start each lane as its own background task.
- **One review pass per change**, run beside the next work. Findings are fixed in the next batch or filed, never bounced between reviewer and author. A trust or determinism boundary whose re-review is still unsound after its second fix round stops being patched: it gets one owner and a short design that names the invariant and the single door that enforces it, and the next fix rebuilds the boundary around that door. A running Codex or Antigravity lane takes no messages; a finding against it goes to its next brief, and a finding that overturns its invariant stops and relaunches it.
- **Stop a stalled lane** and save its tree as a WIP commit:

  | Lane | No progress for | The lead |
  |---|---|---|
  | Antigravity | about 15 minutes with no code written | stops it |
  | Any lane | 30 minutes | checks it, and stops it if there is no progress |
  | Antigravity Orchestrator | an hour with no measured commit | changes the approach |

  Progress is writes for a writing lane, and findings, job output or exit for a read-only lane; a leased job still producing output is not stalled. When two rows match, the shortest applies. A lane resumed for a fix counts against the cap while it runs.

- **Break a spiral early.** Two attempts or about two hours with no measurable progress is a spiral. Name the general mechanism the problem is an instance of, then change the approach, the model or the work; more effort on the same approach is not a change.
- **No tunnel vision.** Keep several tracks moving. When no feature lane runs, the next free slot goes to a feature inside the focus, chosen for what it stresses.
- A defect the owner can see ranks at the top of Next. During a walkthrough with the owner, record each finding and decide lanes together afterwards.
- **What the lead owes is open work**: owed readings, unrouted findings, regressions its process caused, promises to the owner. Pay it before new work, and never wind down while owing.

## Rule on collisions

When two lanes' contracts collide at a merge, bisect to the exact field and rule from the principle (a replay is a function of its tape; the authoritative hash covers everything that drives play). Write the ruling into the contract's owning document in the same change; take it to the owner first only when it is a product trade-off. The fix lands once shown working on the merged code.

## Message partners

Cross-session messaging is Claude-only; Codex and Antigravity use a shared lane-named file, the hand-back and the `Brief:` trailer. Message format and moving large content: [partner-messaging.md](references/partner-messaging.md).

## Route adjacent work

| Skill | For |
|---|---|
| [`delegate`](../delegate/SKILL.md) | How a lane works: builds, the worktree guard, finishing and the hand-back. |
| [`verification`](../verification/SKILL.md) | The landing bar, CLI copies, admission and GPU execution. |
| [`review-passes`](../review-passes/SKILL.md) | Review passes, findings-only or review-and-fix. |
| [`boy-scout`](../boy-scout/SKILL.md) | Keeping documents and skills in step with a change. |
