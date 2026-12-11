# Writing documentation

Puck's documentation should help a reader understand an idea, try it, and find more detail when needed. Use clear, professional prose with the warmth of a colleague explaining something useful. Start with a concrete example when it helps, explain what changes and why, and connect each step to what came before.

## Write for the reader's task

An introduction states what the page explains or helps the reader do. Name essential prerequisites and explain specialist terms at first use. Teach through examples that expose the mechanism: for a signed distance field, start with the distance from a point to a sphere, show how changing one value affects the result, then state the general rule.

Use connected paragraphs, concrete subjects, active verbs and ordinary words. Address the reader directly in instructions. State uncertainty as what is known and what still needs checking.

| Page | What the reader needs |
|---|---|
| Tutorial | A small, complete learning experience with an observable result. |
| Procedure | Prerequisites, ordered actions, expected results, and failure handling. |
| Explanation | The mechanism, its rationale, examples, and connections to related concepts. |
| Reference | Precise fields, commands, contracts, limits, and lookup navigation. |
| Plan | The open outcome, dependencies, unresolved decisions, and completion criteria. |

### Write for a person, not for an agent

A plan, report or hand-back a person reads is written for a capable engineer new to the code, who follows it on one plain reading without a glossary or a second pass.

| Instead of | Write |
|---|---|
| An internal label as the subject (`1b`, `RR-05`, `stage 2's lane`) | What it is, in words; the label in parentheses for cross-reference |
| An evidence tag inside a sentence (`[opened]`, `[partial]`) | The claim in plain words, with its evidence in a citation or note |
| A stacked noun phrase (`receiver-conditioned two-phase caster path`) | A clause with a verb |
| A coined term used as if known (`the floor`, `the drain`) | The plain description at first use |
| A chain of clauses joined by semicolons and parentheses | Separate sentences, one idea each |
| A number with no scale (`25 ms`) | The number and what it is measured against |
| The conclusion buried after the qualifications | The point first, then why, then the caveats |

A long plan opens with a summary the owner can act on. Each decision reads as the problem, the proposal, why, what it costs or risks, and what is still unknown. Use the shape that fits: tables compare, numbered lists order, bullets present parallel choices, and prose explains reasoning.

## Name pages and sections

Use sentence case for titles and headings, preserving proper names and acronyms. One descriptive H1 per page; nest headings without skipping levels; no terminal punctuation, emoji or bold in headings. Use lowercase hyphenated filenames named after the title, `README.md` for directory entry points, and no reading-order numbers or dates in filenames. Rename a file or heading whenever that improves it, and repair every incoming link in the same change.

## Keep terminology and punctuation consistent

Keep "world definition", "world instance" and "host" distinct, along with simulation state and presentation output. Keep exact spelling for identifiers, commands, fields and filenames, formatted with backticks. Use the serial comma and one space after a sentence; an em dash takes no surrounding spaces.

## Connect pages without duplicating them

Each fact has one owning page. Introductions and indexes summarize and link to it; they never copy its contract. Before renaming a file or heading, find its incoming references and update them. When deleting or moving prose, give each factual claim it held a surviving home or the evidence that retired it, and repair every incoming link.

## Choose the authoritative home

| Information | Authoritative home |
|---|---|
| Product introduction and main routes | Root README |
| Engine concepts and cross-package workflows | Topic pages under `docs/` |
| Setup, contribution and release procedures | `docs/development/` |
| Package purpose and documentation routes | The package README |
| Library usage, boundaries and constraints | The owning manual topic under `docs/` |
| Member-level API details | XML comments and the generated API reference |
| Test scope and suite commands | The test project's README |
| Open work and consequential decisions | Plans and decision records |
| Logos and visual tokens | [Branding](../../branding/README.md) |
| License terms | The legal files |

A package README is a small entry point: the exact project name as its H1, its purpose, and links to its manual topic, setup, tests and legal files. Don't copy setup, dependency inventories, release status, licensing or API tables into it. Packable projects' READMEs ship verbatim in the package, so their shared routes use absolute repository URLs. Every active project has a README, discoverable from the nearest index or the project map. This guide is the one writing standard; extend it rather than start another.

## Write examples and claims precisely

Procedures include commands, naming the shell, working directory, prerequisites and the expected result. Mark fenced blocks with their language (`text` for output). Run an example again when its executable content changes. A passing check establishes only the behaviour it exercised; name the check so a reader can rerun it. Edit generated documentation (the world-name registry, the project map's generated block, API output) at its source. Agent execution guidance stays in the owning skill.

## Leave out dates and commit SHAs

No page or filename names a date or commit SHA; the commit that lands a change carries its evidence. A date or SHA stays only where it is the fact itself: a legal effective date, an upstream provenance pin (as in [the third-party notices](../../THIRD-PARTY-NOTICES.md)), an external protocol's version string, or history before the repository existed. `puck docs links` recognizes these exemptions from the tree.

## Keep documents from rotting

Documents rot from done work left in plans, one fact kept in two homes, readings written into plans, rulings never swept through older pages, and line citations that drift. Documents are not sacred: deleting stale or duplicated text is the normal fix.

- **Derive, don't copy.** A fact the code holds (a flag, a constant, a limit, a schema field) is generated from the code or cited by name (`RuleCapacity.MaxPredicateTokens`), never retyped.
- **Cite symbols in durable pages.** The manual, decisions, skills and code comments cite a type or member by name. A `file:line` belongs only where it is rechecked before use and then deleted: plans, review findings, hand-backs and commits.
- **A plan holds only open work.** The change that closes an item deletes it, after moving any lasting fact to its home. A plan that has been built, superseded or abandoned is deleted whole, and a status line such as "done" or "landed" is a deletion that has not happened yet. Evidence goes in the commit, never the plan.
- **Never write a status column.** A status claim duplicates what the code answers better; keep decisions, delete status, and generate inventories or do without them.
- **No one machine's details** in a durable page ([rule 9](../../AGENTS.md#core-rules)).
- **One fact, one home.** A second page links to the owner. A ranked list such as open items' Next names and links its packets without copying them.
- **A ruling replaces, never appends.** A new or changed ruling rewrites the text it changes, and the same change searches `docs/` and `.claude/` for text that contradicts it and fixes or deletes that text.
- **`puck docs links` runs where rot is born:** in each lane before its final commit, by the lead after each merge, and in CI's `documents` job. It checks links, anchors, paths, cited symbols, code citation bounds and quotes, dates and SHAs, scratch paths, deleted merged branch names, status table columns, done work left in plans and duplicate prose across pages, against current state only.

## Prose rules for every surface

Human narrative (READMEs and `docs/`) serves people; XML documentation serves developers reading the API; agent material (`AGENTS.md`, `.claude/`, `.codex/`, `.agents/`) serves agents mid-task. Every surface owes complete sentences, neutral confidence, task-oriented headings and concrete detail ahead of abstraction.

### Prose that fails on every surface

The items below are the default agent register. They are wrong in a README, wrong in a `<summary>`, and wrong in a `SKILL.md`.

| Purge | Write instead |
|---|---|
| Sentence-fragment punchlines used for drama | The complete sentence that states the fact |
| The "not X, THE X" repetition | One statement of what the thing is |
| Manifesto cadence — "That is the whole product." | What the product does, in a sentence with a verb |
| A command framed as a challenge — "read it before you argue back" | A plain instruction, or an invitation: "the measured evidence is in the retention gates" |
| A house metaphor dropped as unexplained jargon | Plain language, or one explicit introduction at first use |
| An external standard invoked by name to define a register — "reads like X's documentation" | The properties themselves, stated in place — or a reference to the section that lists them |
| The document describing its own construction or completeness — "this list is complete and self-contained" | Delete it and state the rule; the document's scope shows itself |
| A trailing one-word tag that repeats the heading or the sentence's opening word, or that head-then-tag shape recurring section after section | One placement, whichever carries the sentence; vary the shape across sections |
| A personal detail tying a requirement to an individual — whose students, whose habits, whose circumstances | The impersonal requirement: the audience, the floor, the constraint |

Em-dashes, direct address, and the occasional fragment are legitimate where they serve clarity — the table above bars dramatic constructions, not punctuation marks.

### Placement and scope rules

- **Separate current behavior from proposals and evidence.** Guides and references explain the current product. Plans hold open work, its dependencies and completion criteria. Decision pages hold consequential reasoning that still holds. Fold session hand-offs into those homes; delete what is done, and never discard an unresolved idea or requirement because its document is being reorganized.
- **No dates and no commit SHAs.** Docs, plans, skills and READMEs state current behavior, limitations and open work in the present tense; evidence lives in the commit message. The exemptions are legal effective dates, upstream provenance pins and external protocol version strings ([the rule](#leave-out-dates-and-commit-shas)).
- **Current references describe current behavior.** Avoid "recently added", "as of this change" and "previously this was" in reference prose and XML documentation. A decision record states the reasoning that still holds, not the states it replaced.
- **Machine-written artifacts are never hand-edited.** The generated API reference under `docs/api/api/` and `docs/api/_site/` is git-ignored output of `dotnet docfx docs/api/docfx.json`; everything else under `docs/api/` is hand-maintained.

### The register, characterized

This is the XML documentation register; `src/Puck.Vulkan` and `src/Puck.DirectX` are its reference implementation.

**Tags.** `<summary>`, `<param>`, `<typeparam>`, `<returns>`, `<exception>`, `<remarks>`, `<inheritdoc/>`, and `<para>` inside a long summary. Don't introduce `<value>`, `<seealso>` or `<example>` without a reason.

**Sentence forms.** Third-person present tense, declarative. A type says what it is or owns; a method opens with its verb (Creates, Reads, Returns); a property says "Gets the …" with its unit and post-disposal value where they matter; a constructor says `Initializes a new instance of the <see cref="T"/> class, …`; every enum member gets one short sentence.

**Parameters and returns.** Every parameter takes a `<param>` noun phrase beginning with "The", stating unit and any validity or ownership constraint:

```xml
/// <param name="sizeBytes">The size, in bytes, of the buffer.</param>
```

`<returns>` says what the value is and names the null case.

**Exceptions.** One `<exception cref="…">` per failure a caller can trigger, whose text is the condition, with no "Thrown when":

```xml
/// <exception cref="ArgumentNullException"><paramref name="device"/> is <see langword="null"/>.</exception>
```

Several conditions of one exception type collapse into one tag; a member that guards on disposal documents `ObjectDisposedException`.

**Remarks**, sparingly: provenance for a mirrored declaration, or implementation-specific behavior on an `<inheritdoc/>` member.

**Cross-references.** `<see cref="…"/>` for managed members that resolve, `<c>…</c>` for native identifiers, `<paramref name="…"/>`, and `<see langword="null"/>`.

**Completeness.** Every public member has a summary and the tags its parameters, return and throws call for. The build fails on a partial parameter list (CS1573) or an unresolved `cref` (CS1574), not on a missing summary; build in Release after any edit that changes a `cref`.

### Content shape

An agent-facing document states operational contracts, triggers, procedures and decision tables; it is not tutorial-shaped or narrative. A skill is a map: where the code lives, the few contracts that bite, and how to run or see the thing, without restating what the code or AGENTS.md already says. Skills are evidence, outranked by the current request (AGENTS.md rule 2), and are kept lean like every other document.

A skill's frontmatter carries `name` (lowercase kebab case, matching the directory) and `description`: a double-quoted string, third person, at most 200 characters, naming the capability and the words a request that should load it uses, optionally ending with a "Use for/when …" clause. A `.claude/agents/*.md` description may run longer, and an agent's body keeps only its role (model, tools, what its brief names); teaching belongs in the skill it preloads. A skill closes with a routing table to its sibling skills. After a rule change to AGENTS.md or a skill, run `/doctor prompt-audit` to check instruction files for conflicts.

## Evaluate an agent skill

Skill evals are an optional tool, like tests (AGENTS.md, "The code outranks its tests"): run them when a skill's teaching is in doubt and an eval can settle it, never as a precondition for landing a skill edit. Eval suites are pruned like tests: a case or grader that measures nothing, pins a skill's wording, or covers teaching that no longer exists is deleted.

`puck evals run <skill>` runs a skill's `evals/` suite through `claude plugin eval` against a frozen worktree, with the rules file as a fixture in every case so the baseline is the rules without the skill. `puck evals compare <a.json> <b.json>` compares two results case by case, and `puck evals graders <result.json>` lists graders that measure nothing, for pruning. `puck evals <verb> --help` holds each contract. Never run `claude plugin eval` by hand.

When an eval is worth running:

- Measure an edit by running only the cases it should move, before and after, with the same model, judge and ablation mode, then `compare`.
- Use full model IDs (`claude-sonnet-5-5`, never `sonnet`) and a judge at least as strong as the model.
- A preloaded skill (`delegate` in every writing lane) is measured with `--preload --ablation none`, since a with-arm run that never invoked it measures the rules alone.
- Write each grader as one fact the reply should contain, graded on behaviour, never on the skill's wording. Prefer a deterministic `regex` bound to the command or statement it grades; use `llm` only where meaning needs judging, with a `PASS if` and a `FAIL if` example. A sandboxed agent only advises, so a rubric says what the reply proposes.
- Cases may be cut from real lane transcripts, which come closer to real behaviour than hand-written ones (the owner's ruling). Review a transcript for sensitive content first, and inline only what the case needs.
- Read at least one passing trace before trusting a score.
- The sandbox is an empty workspace; a case inlines the source it needs and says no checkout is reachable. Add or remove no worktree while a suite runs.
