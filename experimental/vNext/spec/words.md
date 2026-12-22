# Messages and comments

## Tests

- **Message:** An engineer who knows only [`spec/lang.md`](lang.md) and reads only the diagnostic can name what failed, why the rule refused it, and what edit or choice fixes it—without reading compiler source.
- **Comment:** An engineer opening the file for the first time can verify the comment from today's code alone—without history, design notes, or slang—and cannot already read that fact from the code or signature.

## Messages

Write for an author at save time and an agent with only the message.

```text
court.puck:19:27: error R002: Divisor `x` can be zero
   19 |   let share = 1 / x
      |                   ^
  note: `x < limit` still holds when `x` is zero.
  help: Check `x != 0` before dividing and handle zero separately.
```

1. **Standard terms only.** Keep [`spec/lang.md`](lang.md) terms; replace team slang and metaphors ([Terms](#terms)).
2. **Author over checker.** State the violated rule and a fix, not internal passes or passive refusals.
3. **Direct, complete English.** Active voice, present tense, normal word order—no clipped shorthand. Keep each pronoun's noun unambiguous in the same sentence; repeat the noun when two match. Reserve "you" for `help`.
4. **Prove, never guess.** Use "cannot prove" or "may" for missing proof and "is" for known fact; never guess intent.
5. **Standalone headline.** Name operation, object, and mismatch in <=100 characters; capitalize start; omit final period.
6. **Evidence in `note`, action in `help`.** Put rule, proof, or consequence in `note`; one action (or choice if intent matters) in `help`. Complete sentences; no repetition.
7. **Consistent values.** Backtick names, types, keywords, operators, and values; add kind ("parameter `seat`") if unclear. Use `0..=7`, `8`, "any `u64`" (`Bounds.Show`), and exact plurals (`1 byte`, `4 bytes`).
8. **Edits and severities.** `fix` preserves meaning; `suggestion` shows likely intent; `placeholder` only satisfies the checker (JSON only). Never suggest values, permissions, overflow modes, or data loss only the author can decide. `error` stops builds; `info` continues them.
9. **Players vs. logs.** Tell players what happened to the game and last save and what to do; log engineering details.

## Comments

Write for an engineer opening the file for the first time.

1. **Present code only.** Omit dates, commits, fuzz seeds, prior bugs, milestones, design-note nicknames, and praise.
2. **Caller-first `///`.** Sentence one stands alone in `puckc ask`, reference pages, and editors. Start functions with a third-person verb ("Returns", "Copies", "Checks"). State each field's meaning, unit, and special values; cover omitted units, ranges, rounding, capacity, side effects, and failures.
3. **Reasons in `//`.** Explain invariants, bounds, thread order, driver quirks, or algorithm sources; skip what code says.
4. **C# XML.** Keep `<summary>` to 1–2 sentences (verb-first for methods); use `<remarks>`, `<param>`, `<returns>`, and `<inheritdoc/>`.

## Before and after

Paths are under `experimental/vNext/bootstrap/Compiler/` unless noted. Every "after" matches current code.

1. **Team slang (`Program.cs`):** `puckc: the board is the low end's; --upper goes with --weave or ask --code` → `puckc: --upper requires --weave or ask --code (puckc prices targets Zen 2).`
2. **Loop slang (`Front/Checker.Draws.cs`):** `` `{said}` takes one index in more than one turn of {turn} `` → `` `{said}` reuses the same index across iterations of {turn} ``
3. **Passive refusal (`Products/Usual.cs`):** `` `workload` block of `{Function}` is refused because {why} `` / `help: Draw from narrower ranges, so that fewer cases are returned from.` → `` `workload` block of `{Function}` rejected too many inputs `` / `help: Narrow parameter ranges so at least half reach the call.`
4. **Pronouns and metaphors (`Products/CodeListing.cs`):** `The worlds call it {calls:0.00} times a tick; its replay parts from their run, so the records do not price it:` → `` Worlds call `{m.Name}.{function}` {calls:0.00} times/tick; replay diverged, so recorded timing is omitted: ``
5. **Clipped `<summary>` (`Front/Formula.cs`):** `/// <summary>The bits, with a sign, of the longest count.</summary>` → `/// <summary>Gets the signed bit width for both step bounds.</summary>`
6. **Change history (`Front/Checker.Expressions.cs`):** `` // A constant part of the tree that leaves the type, as `32 - 72` in `u32`, is T002 today; standing, it is exact as the rest is. `` → `` // Allow constant subexpressions overflowing the operand type (`32 - 72` in `u32`); deferred `let` expressions use exact width. ``
7. **Inverted `.puck` `///` (`src/std/physics/boxes.puck`):** `/// Of faces as near, x comes before y and y before z, and on one axis the greater face before the lesser.` → `` /// Ties prefer `x`, then `y`, then `z`, and the greater face over the lesser. ``

## Names in the language and in `src/std`

Name the mechanism, never a game that uses it. This holds for keywords, built-ins, exports of `src/std`, options of `puckc` and the names that a message proposes: `reach_straight`, not `rook_attacks`; `task`, not `knock`. A game names its own modules, worlds and keys as it likes, and examples may come from games. An algorithm that comes from a game is welcome in `src/std` under the name of what it computes.

## Terms

Use one term per concept. [`spec/lang.md`](lang.md) terms stay (including angle `turns`).

|Say|For|
|---|---|
|variant, payload|enum alternative, value|
|numbered enum|enum with integer type (`enum Place: u8`)|
|flag set, flag|`flags`, one name|
|state field, member|`state` field, struct member|
|integer, fixed-point, floating-point|`u32`, `fixed64`, `float32`|
|character literal|single-quoted ASCII (`'0'`, `'\t'`)|
|optional value, `none`|`T?`, absence|
|view, slice|`[T]`, `v[a..b]`|
|array, table, buffer|fixed storage, constant array, `stack` memory|
|length, size, capacity, stride|elements, bytes, max elements, spacing|
|parameter, argument, returns|declaration, call site, action|
|match arm, branch, iteration|`match`, `if`, loop|
|iteration limit|`bound`|
|declared range, inferred range|written range, proved range|
|round, saturate, wrap, clamp|nearest step, type ends, modulo width, given ends|
|random source|`random sea` (`next`/`draw`)|
|module instance, owner input|world module, input naming another instance|
|tick, frame|simulation step, display frame|
|estimated time, timing baseline|`puckc prices` output, `spec/prices.txt`/`times.txt`|
|baseline target, upper target|`Tier.Low` (Zen 2), `Tier.Upper` (Zen 4)|
|content digest|SHA-256 of bytes|

**Forbidden in messages and public `///`** (avoid in `//` too):

|Avoid|Say instead|
|---|---|
|`turn` (loop)|iteration|
|`board`, `price` (timing)|baseline, estimated time, measure|
|`low end`, `upper end`, `the Deck`|baseline target (Zen 2), upper target (Zen 4), Steam Deck|
|`woven`, `written in`/`into`|inlined, inlining|
|`letter` (`'a'`, `'\t'`)|character literal|
|`law`, `plant`/`planted`, `judge`|test, fault injection, injected fault, oracle|
|`shelf`, `kept products`|build cache, cached artifacts|
|`question` (`if`), `parts from`/`departed`|branch condition, diverges from, diverged|
|`stands for`/`standing`, `ring tree`, `spine`|deferred binding, arithmetic expression, comparison operand|
|`gives`, `told`/`said`, `mended`, `leaves` (type)|returns, reported, fixed, overflows/exceeds|
|`accepted twin`, `side by side`, `flow` (thread), `random stream`|fixed example, in parallel, thread/async context, random source|

## Prior art

Adapted from rustc Diagnostics Guide and Error Index, Elm's *Compiler Errors for Humans*, Swift `Diagnostics.md`, Roslyn Analyzer Design Guidelines, TypeScript diagnostics, Microsoft Writing Style Guide (*Error messages*), .NET XML docs, Go Doc Comments (`go.dev/doc/comment`), and Google Developer Style Guide (*Error messages*).
