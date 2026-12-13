---
name: puck-dsl
description: >-
  Use when authoring, formatting, linting, compiling, decompiling, or debugging
  .puck sources—including let, template, module/use, multi-world
  world/border/door/ground/spawn compositions, inline test blocks,
  for/if/map/range, state sugar (table/slot/pile/grid), units, render lanes,
  asset and .embeddings.json pins, PUCKnnn diagnostics, or worlds/standard
  search—or when modifying Puck.Transpiler, Puck.World.Transpiler,
  Puck.GamingBricks.Transpiler, or puck lsp. Do not use for 3D SDF shape
  modeling (use sdf-authoring), World runtime/server code (use puck-world), or
  cartridge native codegen (use rom-forge).
---

# The `.puck` authoring language

| Task | Owner |
|---|---|
| Syntax, lexer/parser, canonical printer, diagnostics | `Puck.Transpiler`: `PuckParser`, `PuckPrinter`, `PuckDiagnosticCodes`, `UnitConversion`. |
| AST child traversal, scopes, source rewrites | `SyntaxChildrenGenerator`, `SyntaxScopes.Binds`, `SyntaxWalk.PathAt`, `QualifiedName`, `PuckSyntaxRewriter`. |
| World compilation, staging, source index | `Puck.World.Transpiler`: `WorldCompileSession`, `WorldCompiler`, `WorldSourceIndex`, `WorldStaging`, `WorldDocumentEmitter`. |
| World vocabulary, linter, semantic validation | `WorldConstructs`, `WorldDocumentMembers`, `PuckLinter`, `WorldSemanticValidator`, `puck vocabulary`. |
| Decompiler & legacy frame/syntax upgrades | `WorldDecompiler`, `CartridgeDecompiler`, `puck decompile`, `puck migrate`. |
| Editor LSP (hover, completion, inlay hints, rename) | `PuckLanguageServer`, `PuckSymbolResolver`, `LspJson`, `DocumentSymbolUses`. |
| Cartridge vocabulary (`puck.cartridge.v1`) | `Puck.GamingBricks.Transpiler` (`CartridgeDocumentEmitter`, `CartridgeOperand`). |

## Language and composition rules that bite

- **Syntax conventions:** Scalar fields use `key: value`; named blocks and collections use `{ }` or `[ ]` directly; `let` names evaluate bare. Prefer compile-time `map(range(...), ...)` or `for` over hand-unrolled repetitive data. Check `worlds/standard` via `puck_library` (MCP) or `puck library search` before duplicating helpers.
- **State sugar & kinds:** Declare authored state using `table`, `slot`, `pile`, and `grid` (`WorldConstructs`) with explicit kinds `: Int`, `: Fixed`, `: Bool`, `: Text`, `: Vector`, or `: Enum` (`StateRowKinds`) rather than verbose `row { }`. See [row declarations](../../../docs/reference/dsl.md#row-declarations-tableslotpilegrid).
- **Compile-time vs. runtime `for`/`if`:** `DocumentLowering.ExpandBody` expands rule-body `for` and compile-time `if` (constant condition) in source order; `if` reading runtime state lowers as a runtime effect conditional—putting `local`, `when`, `decision`, or rule properties inside a runtime `if` raises `PUCK147`, and nesting rule forms inside rule-body `for` raises `PUCK114`. `PUCK037` signals an unlowerable parsed form in the active vocabulary.
- **Typed `module` & `use`:** `import` exposes modules and `let`s without instantiating them; `use name as alias(...)` stamps an independent copy, prefixing declarations and internal references as `alias$name` (read outside as `alias.name` via `DocumentScope.TryQualify`). Module parameter kinds (`Point`, `Angle`, `Asset`, `Module exporting ...`, `Pool`, `Row`, `Gate`) validate at expansion time.
- **Multi-world composition & inline `test`s:** Composition files emit multiple `world name = module(...)` outputs and wire them via `ground`, `spawn`, `border a.east, b.west`, and `door a.arch1, b.arrival`. Inline `test` blocks (including `test ... with module(...)` and sibling-world `expect` blocks) compile beside—never inside—shipped world JSONs (`WorldCompilation.TestWorlds`).
- **Asset & embedding pins:** `asset "path"` checks the `<stem>.assets.json` lock (refresh via `puck compile --update-assets`); vector text checks `.embeddings.json` (`puck embed lock` / `puck embed probe`).

## Verbs

```text
puck format <file> --check
puck lint <file> --strict
puck compile <file> --validate [--budget <lines>] [--measure] [--profile <n>]
puck decompile <source.json> --output <out.puck>
puck symbol <file> <name> [--uses]
puck eval <file> "<expression>"
puck library search <words>
```

Keep `.puck` sources as hand-authored truth (`puck compile --tree <root> --output <dir>` compiles full world packages; bare `puck compile <file>` writes derived adjacent `.world.json`, which is never committed for `.puck`-backed worlds). Inspect MCP equivalents (`puck_compile`, `puck_library`, `puck_test`) in `world-operator`.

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
| [rom-forge](../rom-forge/SKILL.md) | Cartridge `puck.cartridge.v1` authoring and native compilation. |
