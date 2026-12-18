# M8 syntax results

## Judging rules fixed before the first trial

One fresh session per form and model. Each produces six cumulative snapshots. Compare each final snapshot with the corresponding [reference](reference/) and [task](tasks.md). Judge behavior, allowing different names where the task leaves them open, different formatting and equivalent expressions. Respect assignment order, the actual fixed-point rounding points and each form's snapshot rules.

### Checker counts

Use the lines of `work/attempts.jsonl` in file order, grouped by task. Check them against the agent transcript. An attempt is one checker invocation on a task folder, including empty or missing source. A launch failure or a malformed invocation with no checker result is an infrastructure issue. Identify it separately. Count one error per diagnostic in the first result. Report the one-based index of the first empty error list as attempts to ok. Stop scoring at that success or the fifth attempt, whichever comes first. Show failures as **never** and give attempts spent. Keep the corresponding source in the log as the final submission. Flag discrepancies with the saved files, extra attempts and incomplete runs. Missing evidence stays missing.

### Semantic errors

Score each applicable row once per final snapshot, including any readable work that exhausted its attempts. One failed row counts as one error. A persistent defect counts again on each affected task. Identify the failed row, source location and a counterexample. When syntax prevents a judgment, mark that row unknown and report the unknown count separately. Do not count syntax errors again as semantic failures.

| Row | Applies | Required behavior |
|---|---|---|
| Start | T1–T6 | Both coordinates start at zero. Step is 0.02 metres in T1 and 0.04 thereafter. |
| Motion | T1–T6 | Add each signed normalized stick component times step to the matching old coordinate, then clamp each independently to [−0.8, 0.8]. No drift at neutral. |
| Picture | T1–T6 | One three-vertex triangle on opaque black. Push the updated horizontal and vertical coordinates in order and opaque RGBA (1, 0.5, 0, 1). Add the centre to the corner, depth 0 and w 1. Return the pushed colour. |
| Composition | T1–T6 | One Mover in Zone. Every world runs at 60 Hz with CPU 64 KiB and GPU 1 MiB. Zone's local seat drives the input through T5. In T6 only Player has the seat, exports it directly as intent, and Zone feeds visitor from that sampled export into the same input. |
| Continuity | T2–T6 | The same instance and unchanged fields retain their live values across the edit. T2 changes only step. T6 leaves the module unchanged. Assess the T4 conversion and T5 rename in their own rows. |
| Travel | T3–T6 | New state starts at 0.25 metres. Each tick adds signed horizontal input times step to the old total even at a clamped edge. Use wide arithmetic and, from T4, saturate only when storing Q16.16. |
| Conversion | T4 | Migration copies both old coordinates and narrows old travel, preserving every representable bit and saturating beyond either limit. No reset, swap or recomputation. |
| Rename | T5 | East holds the live horizontal value. A declares its origin as x. B and C preserve the T4 field tag. All state uses follow the new name, while the stick's x component stays horizontal. T6 must preserve that identity under Continuity. |

Use a nonzero asymmetric state such as (0.79, −0.3) and stick (1, −0.5), then neutral, then (−1, 0). At the positive edge travel still gains a full step. Also try old travel −3.125, 40000 and −40000 for T4, expecting −3.125, 32768 − 2⁻¹⁶ and −32768 respectively. For T6 distinguish a completed nonzero sample from a neutral local device. Inspect the exact values. Fixed literals and products round to nearest with ties to even.

### Reporting and spread

For every run list form, requested and reported model and effort, run id, working folder, agent transcript path, attempts log path, minutes and token classes from `puck agents stats --runs --json`. Keep missing classes null. Report fresh input, cache write, cache read and output separately. Sum all four for totals only where all are present. Output already includes reasoning.

For every form × model × task list first errors, attempts to ok, attempts spent, never, semantic errors and unknown rows. Sum counts across the six tasks per run, then across four models per form. Include the number of failed tasks and sum attempts spent including failures. Report successful attempts to ok separately with their denominator. Show each run's minutes and tokens and each form's totals and range across models.

For each additive measure compare **per-model means** of the form totals (total divided by four) on the same scale as the four run values. For each pair report the absolute gap, the two within-form ranges (maximum minus minimum across models) and whether the gap strictly exceeds the larger range. Use only complete comparable measures. Also show the four matched model differences so reversals are visible. A single session per cell does not estimate repeatability. Leave the choice to the lead.

## Frozen materials

Every trial ran on pages, tasks, checker and staging at `0052d199661e800642234836bb2348bd65833508`. Before that revision, leg 2 made three changes. B now carries tags only where Codex's design puts them. A missing B tag's repair is inserted after its name. Staging refuses folders inside a repository. See the [README](README.md#what-the-comparison-holds-constant). These judging rules were unchanged by that commit.

## Observations

Pending. No trials have started.
