# Selecting models and routing findings

The lead's model choice per lane, the Claude roster, the Codex and Antigravity
models, and how the lead rules on what a review raises. [The
skill](../SKILL.md#select-models-and-route-findings) routes here.

**Default to the cheapest model that does the job well** (the owner's ruling, after seeing Opus picked by
default even for parsing). Reading, parsing, searching, tallying, fetching pages, reading logs and captures,
mechanical edits and specified implementation go to Haiku (`scout`), Sonnet (`implementer`) or the web-fetch
agent. A partner session follows the same rule. Opus is chosen only for a named reason: an unknown cause, an
invariant, or a design call. A brief names that reason in its family line, and a lane that turns out simpler
than its brief is finished on a cheaper model. The rule never trades quality (AGENTS.md, "Long-term quality is
always worth the investment"): a cheaper model takes only work it does as well, and work a stronger model would
do better goes to the stronger model whatever it costs.

**Cheap models first, strong ones for the hard parts, the other families liberally** (the owner's
ruling): a cheap model (Sonnet `implementer`, Haiku `scout`, Antigravity's Hydrogen) does whatever it
does well; Opus (`specialist`) and Antigravity's Carbon take the hard coding problems, bugs and the
work that needs the strongest judgement; Codex and Antigravity are used liberally beside them for
diagnosis, second opinions and implementation. AGENTS.md sets the lead machine's cap, the floor of one Codex and one
Antigravity lane whenever there is coding work, and which models are escalations.

Every family implements. Choose the model and effort per lane by the factors that matter for it
(AGENTS.md, "Models are chosen for the work"), and state the one-line reason in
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
[concept art review](../../../../docs/game/art/README.md#concept-art-review), and the lead reviews every
panel before merging.

## The Claude roster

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
| `principal` | Fable 5.2 | high | own | `delegate` (an escalation, not a default, AGENTS.md) |

- A brief with a known cause or a specified result goes to `implementer` even when it is large;
  length alone is no reason for a stronger role.
- The work where the strongest judgement changes the outcome (a design, an architecture, a design
  review, breaking a spiral, a hard diagnosis) goes to `specialist` at `xhigh` or `max` effort, or to
  Antigravity's Carbon, and the brief says why.
- Fable, an escalation otherwise, also reviews the gallery's looks at its milestones as a second opinion.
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
([lane work](lane-work.md#delegated-work)).

Every agent reaches the live World through the session's `puck` MCP server. That World runs the main
checkout's build, so a lane's edits run only after the lead merges and reloads, or in a World the lead
starts for the lane's worktree with `puck_world_start` (`checkout`: the worktree's absolute path; it
builds that worktree's sources first when needed) and ends with `puck_world_stop`, never with a
hand-written boot line or a PID kill. The tool passes `--devices none`, its own state directory and
`--control`, and a `windowed: true` start holds the GPU lease until the World exits. Reads and
captures of the live World are always allowed; a brief names any live mutation a lane may make. The
machine belongs to the agents (the owner's ruling): the lead boots a World for a check and stops it
when the check ends, and leaves one running only when the owner asks to play or pair in it.

## Codex models

Codex runs any model in the catalogue its CLI knows: `codex debug models` lists it, and a launch refused with
`model_not_in_accessible_catalog` after `Model metadata for <model> not found` means the CLI predates the model, so
update it with `codex update` (from PowerShell on Windows, [contributing](../../../../docs/development/contributing.md#setting-up-a-machine)).
Pass the model and effort on every launch ([review-passes](../../review-passes/SKILL.md#before-launching)): the
CLI's defaults differ by model and never decide a lane.

| Model | Slug | Role | Effort |
|---|---|---|---|
| Sol | `gpt-6.2-sol` | The default, peer of `specialist` and `implementer`: implementation, diagnosis, invariant-heavy work, review | `low` to `max` |
| Astra | `gpt-6.3-astra` | The frontier model, an escalation (AGENTS.md), peer of `principal`: the hardest design, diagnosis and trust-boundary work | `low` to `max` |
| Terra | `gpt-6.1-terra` | The efficient middle tier, strongest of the family at visual understanding and computer use: reading captures and stills, multimodal checks | `low` to `max` |
| Luna | `gpt-6-luna` | The fast, cheap tier, peer of `scout`: finding, tallying, log triage, mechanical edits | `low` to `max` |

The previous generation (`gpt-6.2-astra`, `gpt-6.1-sol`, `gpt-6-astra`, `gpt-6-sol`) is not launched. Every model
refuses `none` and `minimal`. `ultra` adds delegation of parts of the task to sub-agents, which a lane may use for
its own brief (AGENTS.md). Astra's `persistent` works toward a deadline up to a day out; a brief that asks for it
names that deadline, and the lane's stall checks still apply. The companion's `--effort` stops at `xhigh`; `max` needs
`codex exec -c model_reasoning_effort='"max"'`. Raising effort never supplies a missing file, tool or
permission; fix the brief first.

## The Antigravity models

Antigravity runs Google's Gemini 4 models ([its launch](lane-launch.md#antigravity-lanes)). Every launch names its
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
headless and takes no `--effort`. Antigravity's parallel modes (`/swarm`, subagents, Boost, Teamwork) start
sub-agents, which a lane may use for its own brief (AGENTS.md).
Whether an Orchestrator lane beats a single model on Puck's work is unmeasured, so a lane whose
measured checkpoint regresses is given a decision there (fix it within a stated budget, or split the
losing part out and land the rest), and the [stall table](../SKILL.md#no-bad-loops) sets how long an Orchestrator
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

## Family balance and review routing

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
[work packet](../../../../docs/plans/open-items.md#work-packets) with a severity and one owner, or a
dismissal with its reason. There is no second round. A pushed branch can be reviewed from any
machine's session; a local-only lane needs the lead's own slots, so when they are full, reviews of
pushed branches go to partners.
