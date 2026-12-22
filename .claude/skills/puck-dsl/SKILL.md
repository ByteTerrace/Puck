---
name: puck-dsl
description: >-
  Use when authoring, formatting, compiling, or debugging .puck files, or
  modifying Puck.*Transpiler, puck lsp, or editors/vscode. Not for 3D SDF shapes
  (sdf-authoring), World C# (puck-world), or Puck vNext (puck-vnext).
---

# The `.puck` authoring language

Play a vNext world from `experimental/vNext` with [puckc run](../../../experimental/vNext/spec/author.md#change-speed-during-a-crossing). For an isolated check use `--ticks n --fresh --out <scratch>` to keep the author's save intact.

For `experimental/vNext` use [its language spec](../../../experimental/vNext/spec/lang.md) and
[bootstrap compiler](../../../experimental/vNext/bootstrap/Compiler/README.md). For roots use `isqrt` on `u64` or `sqrt(max(x, 0))` on fixed values. See [Angles](../../../experimental/vNext/src/std/maths/angles.puck) for `unit64` turns,
[Vectors](../../../experimental/vNext/src/std/maths/vectors.puck) for the plane (append `3` for space) and
[Rotations](../../../experimental/vNext/src/std/maths/rotations.puck) for `unit64x4` quaternions.
Keep [rotations](../../../experimental/vNext/spec/arithmetic.md#rotations) at unit length. Use `Vectors.unit4` on an arbitrary quaternion before turning or joining.
Use `let (s, c) = Angles.sincos(turns = angle)` for both lanes, `_` to skip one.
For exact per-second motion use [Rates](../../../experimental/vNext/src/std/maths/rates.puck): keep a `Rate` (`Rate2`, `Rate3` or `Turn`) in state and assign the result of `step` (`step2`, `step3` or `turn`).
For damped motion use [Springs](../../../experimental/vNext/src/std/physics/springs.puck). Other world maths live in `Boxes`, `Headings`, `Places` and `Noise` under `experimental/vNext/src/std/`.
Use `wrap(turns + step)` to accumulate a phase. Multiply a `unit64` direction by a `fixed64` length to get a displacement. Use `Vectors.within` for a radius check without a root.
`Vectors.unit`, `Angles.of`, `Rotations.about` and `Rotations.between` give optional results. Use `let … else { return }` to handle zero directions.
Use `unit_vector(v)` for a [direction](../../../experimental/vNext/spec/lang.md#types-and-literals) when zero should stay zero.

Use `leader: u32 in 0..8` for an index into eight elements and `speed: fixed64x3 in -300..=300` for a bound on each lane.
A result may promise a range too. For `R015`, compare the proved and promised
ends. Use `clamp(expr)` at the destination or give the assignment an `else`
that leaves. `puckc check --fix` leaves both choices to the author.
Use `i32(clamp(x))` to narrow a whole number at the type limits.
When no range or integer type supplies bounds (`R018`), give both ends explicitly.
Loops and slices include the last element with `..=`. A type may omit an end, as in `hz: u32 in 1..` for Rates and Springs. Keep `bounce` in `0..=0.9`.
[Fixed formulas](../../../experimental/vNext/spec/arithmetic.md#fixed-formulas) stay exact through products of any length.
Names, fields, arguments, results, indices and variable divisors round. Write `sqrt(x * x + y * y)` or compare the sum directly.
For `R016` give a range or name a part to fit 192 bits. For `R017` name the formula before comparing it with a stored value for equality.
Name a divisor before guarding it, and name long decimal constants. Use `front/refused` and `front/examples` when changing these rules.

In a tick, index
`[T; N]` state directly or pass `field[..]` to `[T]` for reads or `&[T]` for writes.
Use `stack([T; N])` for zeroed scratch local to a tick or helper.
Draw a u32 in a tick with
`next(sea)` from `state { sea: stream }`. Streams need individual fields and no defaults. See
[shoal](../../../experimental/vNext/worlds/shoal/shoal.puck) and run `front/proofs-hold`,
`front/refused` and `node/save-life` for indexing, proofs, edits and replay.
Text defaults to a UTF-8 view. Use `\u{1F41F}` for a scalar or triple quotes on separate lines for literal lines.
In raw code write `let s: ptr = "..."` for a zero-terminated address.
Worlds have no bare addresses. Use views. When a system module no longer needs `raw`,
remove it from the entry module's `takes` list too. Check `front/refused` and compose or link
the entry to check the whole import graph.
Supply imported modules alongside the world to `puckc compose`. An `example` can call another
module's pure functions from those sources. See [marks](../../../experimental/vNext/worlds/marks/marks.puck).

| Task | Owner |
|---|---|
| Syntax, lexer/parser, canonical printer, diagnostics | `Puck.Transpiler`: `PuckParser`, `PuckPrinter`, `PuckDiagnosticCodes`, `UnitConversion`. |
| AST child traversal, scopes, source rewrites | `SyntaxChildrenGenerator`, `SyntaxScopes.Binds`, `SyntaxWalk.PathAt`, `QualifiedName`, `PuckSyntaxRewriter`. |
| World compilation, staging, source index | `Puck.World.Transpiler`: `WorldCompileSession`, `WorldCompiler`, `WorldSourceIndex`, `WorldStaging`, `WorldDocumentEmitter`. |
| World vocabulary, linter, semantic validation | `WorldConstructs`, `WorldDocumentMembers`, `PuckLinter`, `WorldSemanticValidator`, `puck generate vocabulary`. |
| Decompiler & legacy frame/syntax upgrades | `WorldDecompiler`, `CartridgeDecompiler`, `puck decompile`, `puck migrate`. |
| Editor LSP & VS Code extension | `PuckLanguageServer`, `PuckSymbolResolver`, `LspJson`, `DocumentSymbolUses`; VS Code client lives in `editors/vscode` (`npm ci`, `npm run build`, `npm test`, `npm run package`—not run in CI; see [`editors/vscode/README.md`](../../../editors/vscode/README.md)). |
| Cartridge vocabulary (`puck.cartridge.v1`) | `Puck.GamingBricks.Transpiler` (`CartridgeDocumentEmitter`, `CartridgeOperand`). |

## Language and composition rules that bite

- **Syntax conventions:** Scalar fields use `key: value`; named blocks and collections use `{ }` or `[ ]` directly; `let` names evaluate bare. Prefer compile-time `map(range(...), ...)` or `for` over hand-unrolled repetitive data. Check `worlds/standard` via `puck_library` (MCP) or `puck library <words>` before duplicating helpers.
- **State sugar & kinds:** Declare authored state using `table`, `slot`, `pile`, and `grid` (`WorldConstructs`) with explicit kinds `: Int`, `: Fixed`, `: Bool`, `: Text`, `: Vector`, or `: Enum` (`StateRowKinds`) rather than verbose `row { }`. See [row declarations](../../../docs/reference/dsl.md#row-declarations-tableslotpilegrid).
- **Compile-time vs. runtime `for`/`if`:** `DocumentLowering.ExpandBody` expands rule-body `for` and compile-time `if` (constant condition) in source order; `if` reading runtime state lowers as a runtime effect conditional—putting `local`, `when`, `decision`, or rule properties inside a runtime `if` raises `PUCK147`, and nesting rule forms inside rule-body `for` raises `PUCK114`. `PUCK037` signals an unlowerable parsed form in the active vocabulary.
- **Typed `module` & `use`:** `import` exposes modules and `let`s without instantiating them; `use name as alias(...)` stamps an independent copy, prefixing declarations and internal references as `alias$name` (read outside as `alias.name` via `DocumentScope.TryQualify`). Module parameter kinds (`Point`, `Angle`, `Asset`, `Module exporting ...`, `Pool`, `Row`, `Gate`) validate at expansion time.
- **Multi-world composition & inline `test`s:** Composition files emit multiple `world name = module(...)` outputs and wire them via `ground`, `spawn`, `border a.east, b.west`, and `door a.arch1, b.arrival`. Inline `test` blocks (including `test ... with module(...)` and sibling-world `expect` blocks) compile beside—never inside—shipped world JSONs (`WorldCompilation.TestWorlds`).
- **Asset & embedding pins:** `asset "path"` checks the `<stem>.assets.json` lock (refresh via `puck compile --update-assets`); vector text checks `.embeddings.json` (`puck embed lock` / `puck embed probe`).

## Verbs

```text
puck format <file> --check
puck lint <file> --strict
puck compile <file> [--budget <lines>] [--measure] [--profile <n>]
puck decompile <source.json> --output <out.puck>
puck symbol <file> <name> [--uses]
puck eval <file> "<expression>"
puck library <words>
```

Keep `.puck` sources as hand-authored truth (`puck assemble worlds <entry> --output <folder>` lays the packages an entry reads out as a bootable folder's `worlds/`; bare `puck compile <file>` validates and writes derived adjacent `.world.json`, which is never committed for `.puck`-backed worlds, and `puck lint <file>` checks without writing). Inspect MCP equivalents (`puck_compile`, `puck_library`, `puck_test`) in `world-operator`.

Assembly binds the shipped documents after writing the tree. Its PWLD
products add an `ADMT` chunk to the ordinary compile output. The
[installed player](../../../docs/reference/world-folder-trust.md#installed-world-admission)
checks every recorded source digest before using that evidence.

## Deep-dive references and docs

- Compiler internals, origin tracing, and `CompileInputs` caching: [Compiler internals](references/compiler-internals.md).
- Reference manuals: [Puck DSL](../../../docs/reference/dsl.md), [Diagnostics (`PUCKnnn`)](../../../docs/reference/diagnostics.md), [World vocabulary](../../../docs/reference/world-vocabulary.md), [Standard library](../../../docs/reference/standard-library.md), [CLI DSL verbs](../../../docs/reference/cli.md#the-puck-dsl-verbs), [`Puck.Transpiler`](../../../src/Puck.Transpiler/README.md), [`Puck.World.Transpiler`](../../../src/Puck.World.Transpiler/README.md).

## Route adjacent work

| Skill | Use when the task involves |
|---|---|
| [sdf-authoring](../sdf-authoring/SKILL.md) | Creation shapes, profiles, materials, paints, rigs, and volumes. |
| [puck-world](../puck-world/SKILL.md) | Document schema sections, runtime reloads, server/client, and addons. |
| [world-operator](../world-operator/SKILL.md) | Running `puck_compile`, `puck_test`, `puck_library`, or live Worlds. |
| [state](../state/SKILL.md) | State expressions, rules, transforms, boards, and generators. |
| [input](../input/SKILL.md) | Authored input channels, contexts, and bindings syntax. |
| [gaming-bricks](../gaming-bricks/SKILL.md) | Cartridge `puck.cartridge.v1` authoring, native compilation, and emulator cores. |
