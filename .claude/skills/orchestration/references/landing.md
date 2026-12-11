# Landing: looks, the main checkout and the integration lane

The lead's procedures after a batch's merges: judging a look, keeping the main
checkout in step, and running the checks that need one place and one job at a
time. [The skill](../SKILL.md#land-in-batches) routes here.

## A look change at landing

The visual bar and the probe rule are AGENTS.md's ("The bars", "Puck's purpose");
[verification](../../verification/SKILL.md#a-look-change) holds how a look is read from the world.

- The lead reads a lane's captures and sends a milestone or a doubtful case to `look-critic` when
  fresh eyes pay, at most twice per creation per wave. While the owner pairs on a place's looks, the
  owner is its critic and no `look-critic` round runs for it (the owner's ruling); the pair loop is
  [gallery pair sessions](../../../../docs/plans/iteration/gallery-pair.md).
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

## The main checkout

The lead machine develops on its own branch, `pair-desktop-4070`, never by committing straight to the
integration branch (the owner's ruling). The main checkout holds that branch; the lead's own commits
land on it, and the lead merges it into the integration branch at landing, as it merges every lane,
then pushes both and fast-forwards the partners' pair branches to the integration tip when they hold
nothing it lacks. Claude Code loads `.claude/agents/`, hooks and unscoped skills from the project root,
the main checkout, so a lane runs whatever agent definitions and skills the main checkout holds; after
each push of the integration branch the main checkout's branch is brought up to it (a fast-forward,
from a clean main checkout), so lanes read the current rules.

Before each fan-out, and after each fast-forward, run
`puck agents provenance --project-root <the session's project root>` from the lead's checkout
([CLI reference](../../../../docs/reference/cli.md#puck-agents-linknative-skill-discovery)). It compares
`.claude/agents`, `.claude/skills`, `.claude/hooks`, `.claude/settings.json` and `AGENTS.md` across
the lead's checkout, the project root and the main checkout, and exits 1 naming each differing path.
On a mismatch the lead dispatches nothing until the main checkout is fast-forwarded or the session
restarts from the integration checkout. The SessionStart hook runs the same check. A session rooted
at the main checkout lists a worktree's skills only as directory-scoped variants
(`.claude/worktrees/lead-next:orchestration`), and the bare name loads the main checkout's copy.

## Coding lanes and the integration lane

Heavy verification runs in one place, one job at a time: concurrent whole-solution builds exhaust a
machine's memory (the owner's direction).

- **Coding lanes.** Within AGENTS.md's cap, the lead watches measured load (available memory, commit
  charge, CPU, live compilers and Worlds) and holds the next start when memory runs low. Admission
  holds every heavy and World start to disk, CPU and GPU headroom by itself and never to memory, which
  a World's own account paces
  ([verification](../../verification/SKILL.md#what-uses-the-gpu),
  [admission](../../../../docs/reference/cli.md#puck-host-loadadmission-lines-for-the-machine)), and
  `puck host load` explains a refusal numerically.
- **Reaping.** Claude Code reaps background jobs when memory runs critically low. The lead saves a
  reaped lane's tree as a WIP commit, removes the cause and restarts it with a continuation note. A
  second reap of the same lane stops it; it goes into its packet with what was running.
- **The integration lane** (or the lead acting as it) takes ready branches in the order the lead
  names, batches unrelated changes on purpose, merges each batch onto its own staging branch, and
  resolves generated-file conflicts by running their generators ([below](lane-launch.md#launch-capabilities)). It
  runs once, on the merged result, the builds and suites [the merge touched](../SKILL.md#land-in-batches) and
  the workloads the batch's changes declare, reports green or red per batch, and splits a red batch
  to find the culprit. The lead fast-forwards the integration branch to each green staging head and
  decides any conflict that needs judgement.
- **Counters per batch.** Busy timings hide regressions and inflate gains, so every batch that
  touches the World compares load-independent per-tick counters (body advances, contact queries,
  rules evaluations, draw records changed) against the previous tip's. The lead reads
  `world.counters physics` and `world.counters state` from a headless boot of the gallery at this
  tip and at the previous one. It also compares the frame thread's allocated bytes per iteration from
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
  global `puck` tool ([publishing](../../../../docs/reference/cli.md#publishing)) once `puck --version`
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
[Verification](../../verification/SKILL.md#what-uses-the-gpu) holds GPU grants, lease acquisition, time
boxes and flake handling.

## After the merge: worktrees, the batch's proof, the queue and pushed history

**Worktrees.** Keep a merged lane's worktree until its invariant review, if it has one, is back: most
review highs go back to the lane that wrote the code, which resumes in place (`SendMessage`) with its
context. Prune after the review's findings are routed, and delete the lane branch once its fix round
is merged. `puck worktree-report --into <integration branch>`
([reference](../../../../docs/reference/cli.md#puck-worktree-reportremoval-report)) lists each local branch
and worktree with whether its work landed and what blocks its removal; it changes nothing. Never
remove a worktree a running review or lane still reads, and never chain a removal after its merge in
one command: remove it only after its merge commit exists. Remove a worktree's directory junctions first: `git worktree
remove` deletes through them, into whatever they point at
([the caution](../../../../docs/development/contributing.md#hardware-and-toolchain-cautions)).

**The batch's proof.** The sweep (`puck sweep --tour --baseline <previous report.json>`,
[CLI reference](../../../../docs/reference/cli.md#puck-sweepa-worlds-sweep)) is the batch's proof
([decision](../../../../docs/decisions/engine-design.md#the-debug-world-is-the-engines-instrument)). Its
default plan, `worlds/gallery/sweep.json`, drives the gallery's tools and runs the
gallery's and the labs' `*-tests.puck` scenarios, so `--world <another root>` takes a `--plan` written
for that root; the batch's proof is the headless boot, the windowed boots and the gallery-based test
worlds. The full replay of those test worlds is the next
heavy job after a batch lands, never beside another heavy job and never a condition of landing (the
owner's ruling: the point is efficiency); what it finds is ordinary work for the next lane.

**The queue.** The open items are the batches' queue
([work packets](../../../../docs/plans/open-items.md#work-packets)):

- each batch's lanes take the top packets of [Next](../../../../docs/plans/open-items.md#next), one packet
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
