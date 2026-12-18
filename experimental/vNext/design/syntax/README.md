# M8 syntax comparison

The trial materials are [A](form-a.md), [B](form-b.md), [C](form-c.md), the common [tasks](tasks.md) and one form-specific command. Keep [reference](reference/), the other pages, checker sources and [judging rules](results.md) outside the working folder. Freeze the pages, tasks, checker and rules before launch. If a defect forces a change, stop, record it, fix it and repeat every run affected by the change, including every model on a changed form.

## What the comparison holds constant

[Decisions 2, 6, 7 and 20](../choice.md#decisions) govern sampled delivery, field identity, arithmetic and effects. The three examples teach the same local lift, a narrowing followed by a rename, and the peer version. The trial changes the subject to a two-axis mover. The law counts examples, whitespace-delimited words including code and UTF-8 bytes. The longest page must fit within 110% of the shortest by both length measures.

| Form | Source | Choices used in this experiment |
|---|---|---|
| A | [Claude §9](../claude/core.md#9-the-languages-semantic-core), lines 625–681, plus 89–91 and 414–423 | Implicit module extent and block effects, bare fields, contextual literals, shown snapshots and explicit name lineage |
| B | [Codex §9](../codex/core.md#9-language), lines 109–151, plus 13, 36, 44 and 79 | Numeric tags, previous-state and current-input sets on ticks, access sets on views and passes, numeric suffixes and explicit binds |
| C | [Antigravity §9](../agy/core.md#9-the-languages-semantic-core), lines 270–323, plus 219–221 | State and view types, parameter modes, ids, units, annotations and total migration |

The proposals leave gaps. These are experiment choices, without a decision about production syntax.

- B tags declarations where [Codex §1 and §9](../codex/core.md#9-language) put them: commands, state, ticks, views, passes, instances, exports and imports. Modules, constants, worlds, seats and push fields carry none. The input joins the read set, following §4's explicit access. Leg 1 tagged every declaration, following the brief's wording, which made B stricter than its design. The lead corrected this in leg 2 before any trial started, and the page, checker, laws and references changed with it. B and C use tags to record a rename. A names the predecessor. Each trial folder is checked independently, so cross-edit identity is judged from the saved versions.
- C's proposal converts to floats on the output path inside the tick. Decision 20 allows that exception. For this test the output is a fixed snapshot, projected after state writes. Float conversion happens at the push boundary. The only mutable simulation target in any form is state.
- All forms use one built-in Stick, one metre per screen unit, one three-corner primitive, one push pair and colour, one rate, and CPU and GPU memory limits. This supplies push blocks missing from B and C, and a direct seat export and sampled port in every form. C uses its annotated operation bounds and implicit black clear. A and B spell out the clear.
- The same explicit wide and saturating narrow operations cover Q48.16 and Q16.16. C uses q16 for the latter, consistent with its §7 widening example. The test requires full field coverage even where a proposal permitted a default. The predecessor is the preceding task, implicit in A and named previous in B and C. This avoids requiring an external layout hash.

## Build and check

In this directory, use .NET 11 and PowerShell 7. Check `puck --version`, `puck lease list` and `puck lease load` first. Start heavy work only with at least 12 GB free. Use the actual run id for the lease holder.

```powershell
puck lease build --holder vnext-syntax -- dotnet build checker/Syntax.csproj -c Release
pwsh -NoProfile -File checker/laws.ps1
dotnet checker/bin/Release/net11.0/Syntax.dll a reference/a/T4
dotnet checker/bin/Release/net11.0/Syntax.dll b reference/b/T4
dotnet checker/bin/Release/net11.0/Syntax.dll c reference/c/T4
```

The checker is standalone. Local MSBuild import boundaries and an empty feed list keep it independent of the old engine. The black-box laws use the Release command directly. They run all 18 snapshots, adapt the worked examples, plant errors and reapply isolated repairs. On Windows they also check the staged command with a failed and successful submission from the page.

Use a T1–T6 folder containing one complete `slice.puck`. Exit 0 prints `ok`, exit 1 prints one line per diagnostic, exit 2 means usage error. A fix replaces the half-open range with the JSON string on the right. Lines and UTF-16 columns start at one. After a syntax error the parser resumes at declaration boundaries. A diagnostic addresses one local problem. Run the checker again after making edits.

The checker parses the ordered subset on each page. It verifies required names and links, defaults, tag uniqueness, declared accesses, state writes, fixed-point storage widths, absence of floats in simulation, total migration, pass and world structure. It does not evaluate expressions, execute shaders, infer predecessor layouts or prove budgets. A syntactically valid program can lose data or move the wrong way.

## Trial protocol for leg 2

Start each fresh folder with `$work = ./checker/stage.ps1 a <new-directory>`, choosing a, b or c. Use a fresh destination outside every git repository, for example under the user's temporary folder. Inside a repository, Codex would load that repository's `AGENTS.md`, other CLIs might load its configuration, and any agent could read the references. The script refuses such a destination. Archive each finished folder under [trials](trials/) by run id. `pwsh -NoProfile -File trials/score.ps1` prints each archived run's checker counts per task. The returned absolute path holds only `page.md`, `tasks.md` and `check.cmd`. The binary sits in a sibling tool folder. The command appends the source and errors for every check to `attempts.jsonl` in the writable working folder. Keep each folder and log until the evidence is archived. The command never launches an agent.

Use one fresh run for each row on each form. Check `puck lease load` before each start, wait below 12 GB free and allow at most three trials at once. Pass the returned folder as `--worktree` and the same prompt every time. Use the Operator or `--wait` in a sandbox that ends child processes. Besides the prompt below, the supervisor adds its goal heading, the CLI's environment hint and the hand-off section to every first turn. These are the same for each form and differ only by CLI.

> Complete tasks.md in order using only page.md and the provided checker. Work only in this folder. Leave the supplied files unchanged and let only the checker write its log. Keep all six submissions. Stop checking each task at ok or five attempts. Report which tasks reached ok.

| CLI | Model | Effort |
|---|---|---|
| claude | sonnet | medium |
| claude | haiku | medium |
| codex | gpt-6.2-sol | low |
| agy | gemini-4-neon-medium | omit the effort option |

Record each receipt id, the working folder, the event transcript path from `puck agents status <id> --json` and the local attempts path. Collect the per-run rows from `puck agents stats --runs --json`. The stats fields and rounding are in `src/Puck.Cli.Agents/AgentStatistics.cs:50–62,135` and token classes in `src/Puck.Cli.Agents/AgentCli.cs:30`. Follow the [predeclared rules](results.md) for reporting.
