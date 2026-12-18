# M8 syntax results

## Judging rules fixed before the first trial

One fresh session per form and model. Each produces six cumulative snapshots. Compare each final snapshot with the corresponding [reference](reference/) and [task](tasks.md). Judge behavior, allowing different names where the task leaves them open, different formatting and equivalent expressions. Respect assignment order, the actual fixed-point rounding points and each form's snapshot rules. `spec/arithmetic.md` later made `fixed32` symmetric (its minimum is −(32768 − 2⁻¹⁶)), so the trials' expected −32768 is the trial's rule, not the spec's.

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

The twelve trials ran on 2026-12-18 between 20:21 and 20:34 UTC, three at once, one model across A, B and C per batch. Free memory stayed between 13.8 and 14.6 GB at every start (`puck lease load`). All twelve ended `succeeded` with no launch or infrastructure failure. [score.ps1](trials/score.ps1) reproduces the checker counts from the archived logs.

### Evidence

`%TEMP%` is `D:\kittoes0124\AppData\Local\Temp`. Transcripts live in the main checkout's run store, `D:\Source\ByteTerrace\Puck\.claude\agents`. Each archive under [trials](trials/) holds the log as written, with exact bytes, and T1–T6 as saved. The saved files are normalised to LF, following the repository's rule.

| Run id | Working folder | Transcript | Attempts log |
|---|---|---|---|
| `vnext-syntax-2-a-sonnet` | `%TEMP%\puck-vnext-syntax-2\a-sonnet\work` | `.claude/agents/vnext-syntax-2-a-sonnet/turn-1.events.jsonl` | [attempts](trials/vnext-syntax-2-a-sonnet/attempts.jsonl) |
| `vnext-syntax-2-b-sonnet` | `%TEMP%\puck-vnext-syntax-2\b-sonnet\work` | `.claude/agents/vnext-syntax-2-b-sonnet/turn-1.events.jsonl` | [attempts](trials/vnext-syntax-2-b-sonnet/attempts.jsonl) |
| `vnext-syntax-2-c-sonnet` | `%TEMP%\puck-vnext-syntax-2\c-sonnet\work` | `.claude/agents/vnext-syntax-2-c-sonnet/turn-1.events.jsonl` | [attempts](trials/vnext-syntax-2-c-sonnet/attempts.jsonl) |
| `vnext-syntax-2-a-haiku` | `%TEMP%\puck-vnext-syntax-2\a-haiku\work` | `.claude/agents/vnext-syntax-2-a-haiku/turn-1.events.jsonl` | [attempts](trials/vnext-syntax-2-a-haiku/attempts.jsonl) |
| `vnext-syntax-2-b-haiku` | `%TEMP%\puck-vnext-syntax-2\b-haiku\work` | `.claude/agents/vnext-syntax-2-b-haiku/turn-1.events.jsonl` | [attempts](trials/vnext-syntax-2-b-haiku/attempts.jsonl) |
| `vnext-syntax-2-c-haiku` | `%TEMP%\puck-vnext-syntax-2\c-haiku\work` | `.claude/agents/vnext-syntax-2-c-haiku/turn-1.events.jsonl` | [attempts](trials/vnext-syntax-2-c-haiku/attempts.jsonl) |
| `vnext-syntax-2-a-sol` | `%TEMP%\puck-vnext-syntax-2\a-sol\work` | `.claude/agents/vnext-syntax-2-a-sol/turn-1.events.jsonl` | [attempts](trials/vnext-syntax-2-a-sol/attempts.jsonl) |
| `vnext-syntax-2-b-sol` | `%TEMP%\puck-vnext-syntax-2\b-sol\work` | `.claude/agents/vnext-syntax-2-b-sol/turn-1.events.jsonl` | [attempts](trials/vnext-syntax-2-b-sol/attempts.jsonl) |
| `vnext-syntax-2-c-sol` | `%TEMP%\puck-vnext-syntax-2\c-sol\work` | `.claude/agents/vnext-syntax-2-c-sol/turn-1.events.jsonl` | [attempts](trials/vnext-syntax-2-c-sol/attempts.jsonl) |
| `vnext-syntax-2-a-neon` | `%TEMP%\puck-vnext-syntax-2\a-neon\work` | `.claude/agents/vnext-syntax-2-a-neon/turn-1.events.jsonl` | [attempts](trials/vnext-syntax-2-a-neon/attempts.jsonl) |
| `vnext-syntax-2-b-neon` | `%TEMP%\puck-vnext-syntax-2\b-neon\work` | `.claude/agents/vnext-syntax-2-b-neon/turn-1.events.jsonl` | [attempts](trials/vnext-syntax-2-b-neon/attempts.jsonl) |
| `vnext-syntax-2-c-neon` | `%TEMP%\puck-vnext-syntax-2\c-neon\work` | `.claude/agents/vnext-syntax-2-c-neon/turn-1.events.jsonl` | [attempts](trials/vnext-syntax-2-c-neon/attempts.jsonl) |

### Runs

| Form | CLI | Model asked / reported | Effort asked / reported | Run id | Minutes | Fresh input | Cache write | Cache read | Output | All four |
|---|---|---|---|---|---|---|---|---|---|---|
| A | claude | sonnet / claude-sonnet-5-5 | medium / medium | `vnext-syntax-2-a-sonnet` | 2.5 | 18 | 39,446 | 284,751 | 3,224 | 327,439 |
| A | claude | haiku / claude-haiku-5-5 | medium / medium | `vnext-syntax-2-a-haiku` | 1 | 22 | 49,185 | 402,461 | 11,543 | 463,211 |
| A | codex | gpt-6.2-sol / gpt-6.2-sol | low / low | `vnext-syntax-2-a-sol` | 0.8 | 22,763 | null | 150,811 | 1,197 | null |
| A | agy | gemini-4-neon-medium / gemini-4-neon-medium | (omitted) / default | `vnext-syntax-2-a-neon` | 1.4 | 46,877 | null | 199,243 | 7,892 | null |
| B | claude | sonnet / claude-sonnet-5-5 | medium / medium | `vnext-syntax-2-b-sonnet` | 2.6 | 18 | 23,219 | 306,933 | 4,203 | 334,373 |
| B | claude | haiku / claude-haiku-5-5 | medium / medium | `vnext-syntax-2-b-haiku` | 0.9 | 26 | 32,425 | 488,115 | 9,870 | 530,436 |
| B | codex | gpt-6.2-sol / gpt-6.2-sol | low / low | `vnext-syntax-2-b-sol` | 0.9 | 15,547 | null | 183,945 | 1,707 | null |
| B | agy | gemini-4-neon-medium / gemini-4-neon-medium | (omitted) / default | `vnext-syntax-2-b-neon` | 1.6 | 48,164 | null | 208,375 | 8,925 | null |
| C | claude | sonnet / claude-sonnet-5-5 | medium / medium | `vnext-syntax-2-c-sonnet` | 0.5 | 16 | 18,979 | 256,258 | 2,610 | 277,863 |
| C | claude | haiku / claude-haiku-5-5 | medium / medium | `vnext-syntax-2-c-haiku` | 0.9 | 22 | 34,678 | 413,152 | 11,958 | 459,810 |
| C | codex | gpt-6.2-sol / gpt-6.2-sol | low / low | `vnext-syntax-2-c-sol` | 0.7 | 16,534 | null | 104,247 | 1,505 | null |
| C | agy | gemini-4-neon-medium / gemini-4-neon-medium | (omitted) / default | `vnext-syntax-2-c-neon` | 1.5 | 49,406 | null | 225,800 | 9,230 | null |

### Checker counts per task

Each cell gives the first attempt's errors, attempts to ok, and semantic errors in the final snapshot. Every task reached ok, so attempts spent equals attempts to ok and no cell reads never. No row was unknown. Successful attempts to ok total 24 over 24 tasks for A, 26 over 24 for B and 24 over 24 for C. No task failed, so attempts spent including failures are the same totals.

| Form | Model | T1 | T2 | T3 | T4 | T5 | T6 | First errors | Attempts spent | Never | Semantic | Unknown |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| A | sonnet | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 | 6 | 0 | 0 | 0 |
| A | haiku | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 | 6 | 0 | 0 | 0 |
| A | sol | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 | 6 | 0 | 0 | 0 |
| A | neon | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 | 6 | 0 | 0 | 0 |
| B | sonnet | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 2 / 2 / 0 | 2 | 7 | 0 | 0 | 0 |
| B | haiku | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 | 6 | 0 | 0 | 0 |
| B | sol | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 3 / 2 / 0 | 3 | 7 | 0 | 0 | 0 |
| B | neon | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 | 6 | 0 | 0 | 0 |
| C | sonnet | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 | 6 | 0 | 0 | 0 |
| C | haiku | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 | 6 | 0 | 0 | 0 |
| C | sol | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 | 6 | 0 | 0 | 0 |
| C | neon | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 / 1 / 0 | 0 | 6 | 0 | 0 | 0 |

### Form totals and spread

Values are listed in the order sonnet, haiku, sol, neon. Range is the maximum minus the minimum across the four models.

| Measure | Form | Per model | Total | Per-model mean | Range |
|---|---|---|---|---|---|
| First-attempt errors | A | 0; 0; 0; 0 | 0 | 0 | 0 |
| First-attempt errors | B | 2; 0; 3; 0 | 5 | 1.25 | 3 |
| First-attempt errors | C | 0; 0; 0; 0 | 0 | 0 | 0 |
| Attempts spent | A | 6; 6; 6; 6 | 24 | 6 | 0 |
| Attempts spent | B | 7; 6; 7; 6 | 26 | 6.5 | 1 |
| Attempts spent | C | 6; 6; 6; 6 | 24 | 6 | 0 |
| Tasks never ok | A | 0; 0; 0; 0 | 0 | 0 | 0 |
| Tasks never ok | B | 0; 0; 0; 0 | 0 | 0 | 0 |
| Tasks never ok | C | 0; 0; 0; 0 | 0 | 0 | 0 |
| Semantic errors | A | 0; 0; 0; 0 | 0 | 0 | 0 |
| Semantic errors | B | 0; 0; 0; 0 | 0 | 0 | 0 |
| Semantic errors | C | 0; 0; 0; 0 | 0 | 0 | 0 |
| Unknown rows | A | 0; 0; 0; 0 | 0 | 0 | 0 |
| Unknown rows | B | 0; 0; 0; 0 | 0 | 0 | 0 |
| Unknown rows | C | 0; 0; 0; 0 | 0 | 0 | 0 |
| Minutes | A | 2.5; 1; 0.8; 1.4 | 5.7 | 1.43 | 1.7 |
| Minutes | B | 2.6; 0.9; 0.9; 1.6 | 6 | 1.5 | 1.7 |
| Minutes | C | 0.5; 0.9; 0.7; 1.5 | 3.6 | 0.9 | 1 |
| Fresh input tokens | A | 18; 22; 22,763; 46,877 | 69,680 | 17,420 | 46,859 |
| Fresh input tokens | B | 18; 26; 15,547; 48,164 | 63,755 | 15,938.75 | 48,146 |
| Fresh input tokens | C | 16; 22; 16,534; 49,406 | 65,978 | 16,494.5 | 49,390 |
| Cache read tokens | A | 284,751; 402,461; 150,811; 199,243 | 1,037,266 | 259,316.5 | 251,650 |
| Cache read tokens | B | 306,933; 488,115; 183,945; 208,375 | 1,187,368 | 296,842 | 304,170 |
| Cache read tokens | C | 256,258; 413,152; 104,247; 225,800 | 999,457 | 249,864.25 | 308,905 |
| Output tokens | A | 3,224; 11,543; 1,197; 7,892 | 23,856 | 5,964 | 10,346 |
| Output tokens | B | 4,203; 9,870; 1,707; 8,925 | 24,705 | 6,176.25 | 8,163 |
| Output tokens | C | 2,610; 11,958; 1,505; 9,230 | 25,303 | 6,325.75 | 10,453 |

### Pairwise gaps

Gap is the absolute difference of per-model means. "Larger" says whether the gap strictly exceeds the larger of the two forms' ranges. Matched differences are the second form minus the first, per model (sonnet, haiku, sol, neon).

| Measure | Pair | Gap | Ranges | Larger | Matched differences |
|---|---|---|---|---|---|
| First-attempt errors | A–B | 1.25 | 0; 3 | no | 2; 0; 3; 0 |
| First-attempt errors | A–C | 0 | 0; 0 | no | 0; 0; 0; 0 |
| First-attempt errors | B–C | 1.25 | 3; 0 | no | -2; 0; -3; 0 |
| Attempts spent | A–B | 0.5 | 0; 1 | no | 1; 0; 1; 0 |
| Attempts spent | A–C | 0 | 0; 0 | no | 0; 0; 0; 0 |
| Attempts spent | B–C | 0.5 | 1; 0 | no | -1; 0; -1; 0 |
| Tasks never ok | A–B | 0 | 0; 0 | no | 0; 0; 0; 0 |
| Tasks never ok | A–C | 0 | 0; 0 | no | 0; 0; 0; 0 |
| Tasks never ok | B–C | 0 | 0; 0 | no | 0; 0; 0; 0 |
| Semantic errors | A–B | 0 | 0; 0 | no | 0; 0; 0; 0 |
| Semantic errors | A–C | 0 | 0; 0 | no | 0; 0; 0; 0 |
| Semantic errors | B–C | 0 | 0; 0 | no | 0; 0; 0; 0 |
| Unknown rows | A–B | 0 | 0; 0 | no | 0; 0; 0; 0 |
| Unknown rows | A–C | 0 | 0; 0 | no | 0; 0; 0; 0 |
| Unknown rows | B–C | 0 | 0; 0 | no | 0; 0; 0; 0 |
| Minutes | A–B | 0.07 | 1.7; 1.7 | no | 0.1; -0.1; 0.1; 0.2 |
| Minutes | A–C | 0.53 | 1.7; 1 | no | -2; -0.1; -0.1; 0.1 |
| Minutes | B–C | 0.6 | 1.7; 1 | no | -2.1; 0; -0.2; -0.1 |
| Fresh input tokens | A–B | 1,481.25 | 46,859; 48,146 | no | 0; 4; -7,216; 1,287 |
| Fresh input tokens | A–C | 925.5 | 46,859; 49,390 | no | -2; 0; -6,229; 2,529 |
| Fresh input tokens | B–C | 555.75 | 48,146; 49,390 | no | -2; -4; 987; 1,242 |
| Cache read tokens | A–B | 37,525.5 | 251,650; 304,170 | no | 22,182; 85,654; 33,134; 9,132 |
| Cache read tokens | A–C | 9,452.25 | 251,650; 308,905 | no | -28,493; 10,691; -46,564; 26,557 |
| Cache read tokens | B–C | 46,977.75 | 304,170; 308,905 | no | -50,675; -74,963; -79,698; 17,425 |
| Output tokens | A–B | 212.25 | 10,346; 8,163 | no | 979; -1,673; 510; 1,033 |
| Output tokens | A–C | 361.75 | 10,346; 10,453 | no | -614; 415; 308; 1,338 |
| Output tokens | B–C | 149.5 | 8,163; 10,453 | no | -1,593; 2,088; -202; 305 |

### Semantic judgment

There is no interpreter, so the 72 final snapshots were judged by reading them against the references. A whitespace-insensitive line diff isolated the differences. Every difference falls in one of these classes:

- instance names (`mover` instead of `dot`), B's view name (`centre`, Codex) and C's tick name (`advance`, Antigravity);
- the travel assignment placed first in the tick (every Claude and Codex run except Sonnet B; Antigravity kept the reference order);
- Zone declared before Player (Codex, B T6).

None of these changes an evaluated expression. Each travel assignment reads only its own old value, the stick and the step, so moving it does not change any state. Otherwise the tick, migration, push, vertex and world expressions match the reference's exactly, so the predeclared counterexamples evaluate to the reference's values. Across T1–T6, every run kept its instance name or tag, its state tags or ids, and in A the `from x` lineage. Each step was 0.02 in T1 and 0.04 from T2 on. Each run had a migration in T4 only. Every row passed, no row was unknown, and the semantic error count is 0 in all 72 cells.

### Notes on the counts

- Only form B produced checker errors, both on T6 and both fixed at the second attempt. Sonnet copied the page's export name `drive` where the task names `intent` (two NAME errors). Codex's multi-line PowerShell replace assumed CRLF in a file it had left with mixed endings (3 CRLF, 23 LF). The world edit silently did not apply while the binding edit did, so its first T6 kept Zone's seat and lacked Player (three NAME errors). Neither error involves B's tags, access sets or suffixes. The rules count both all the same.
- Sonnet's A and B minutes each include a self-inflicted shell stall of about 120 s: an empty heredoc piped into `python3 -`, then stopped. A `check.cmd T3` placed after the stall never ran, so the transcript holds one more invocation than the log. Every other run's transcript invocations equal its log lines. No run checked a task after ok or beyond five attempts. Every saved file equals its last logged submission.
- Each transcript was searched for reads outside the working folder. The only one was Haiku C listing the parent folder and the checker binary's `tool` folder, which hold no language text. No run read a reference, another form's page or the checker sources.
- Every first turn also carried the supervisor's goal heading, per-CLI environment hint and PUCK hand-off section, the same for all three forms. Several agents remarked that the folder has no Git HEAD. This affected no task.
- Minutes are rounded to 0.1 by `puck agents stats`. Codex and Antigravity report no cache-write class, so cache writes and four-class totals are incomplete and left out of the comparison.

### Differences against the spread

No difference between forms on any complete measure strictly exceeds the larger within-form range across models (see the pairwise table). The largest checker gap is B's 1.25 first-attempt errors per model against B's own range of 3. Attempts differ by 0.5 per model against a range of 1. Never-ok, semantic and unknown counts are zero everywhere. Minutes and every token class differ by far less than their ranges. 70 of 72 tasks reached ok at the first attempt and none failed. At this difficulty, the checker and semantic measures sit at their floor for every form, and one session per cell measures no repeatability.
