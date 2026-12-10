---
name: puck-dsl
description: "Maps the .puck parser, lowering, modules, let, template, for, map and range, world and cartridge vocabularies, compile, decompile, format, and PUCK diagnostics. Shapes: sdf-authoring."
---

# The .puck authoring language

| Task | Owner |
|---|---|
| Syntax, spans, printing or diagnostics | `Puck.Transpiler`: `PuckParser`, `PuckPrinter`, `SourceLexemes` and `PuckDiagnosticCodes`. |
| AST children and bindings | `SyntaxChildrenGenerator` generates child traversal. `SyntaxScopes.Binds` defines the names visible to child nodes. |
| Compile-time evaluation and imports | `DocumentLowering`, `DocumentScope`, `DocumentKeptEvaluations` and `PuckSourceTable`. |
| Rule operands and kinded folds | `OperandBinder` resolves document bindings, `ExpressionSpelling.TryCompileSyntax` emits the bound tree, and `RuleCompiler` resolves each runtime let read in its consumer's kind. `ProgramClosures` caches each kind's result on first read. An inlined function body's nodes carry their origin (`DocumentLowering.InlineFunctions` with `traceOrigins`, `ExpressionNode.Origin`, `SyntaxNode.Origin`); `WorldDocumentEmitter.ProgramNode` registers each instruction's origin at its pointer, and a `RuleException` names its instruction, so a rule refusal lands on the authored line. |
| Host composition and vocabulary | `WorldCompileSession`, `WorldDocumentMembers`, the world vocabulary and `Puck.GamingBricks.Transpiler` for cartridge forms. |
| Editor analysis | `Puck.World.Transpiler/Lsp` shares the compiler's scopes and source spans. |

## Grammar that bites

- Scalar members use a colon. A named block or bracketed collection uses its block or array directly. A `let` reference in a value position uses the name itself. Prefer a compile-time `map(range(...), ...)` or `for` for repeated authored data.
- A row kind (`: Int`, `: Fixed`, `: Bool`, `: Text`, `: Vector`, `: Enum`, or a template text binding) is always allowed in a declaration header; `StateRowKinds` owns the canonical spelling. State sugar (`table`, `slot`, `pile`, `grid`) covers every authored `WorldStateRow` and `StateCell` member via `WorldConstructs`, so authored sources write declarations rather than `row { }`. See [row declarations](../../../docs/reference/dsl.md#row-declarations-tableslotpilegrid).
- A compile-time `for` or `if` in a rule body expands through `DocumentLowering.ExpandBody` before rules run. A rule-body `if` expands at compile time when its condition depends only on compile-time names (splicing `local`, `when`, effects, `for`, nested `if`, and rule templates in source order), and stays a runtime conditional over effects when its condition reads state; a `local`, `when`, `decision`, or rule property inside a runtime `if` raises `PUCK147`. Nested rule forms inside a rule-body `for` raise `PUCK114`.
- PUCK037 means the vocabulary cannot lower a parsed form there. World rules use the admitted rule and effect forms for iteration and expiry. Cartridge control flow has its own lowering.
- Kept evaluations prove lexical reads in the declaration scope and argument reads in the invocation. A member read can prove the selected value of a binding. `ExpandTemplateOverlay` records declaration renaming, source entries, member origins and catalog writes. Its parent can prove a child expansion by opening the child's door again at the same position. Read scoped inputs through their owning accessors so an edit invalidates every expansion it reaches. State outside the bindings lives in `DocumentAnnotations` and is read only through a `DocumentAnnotation<T>` key or a `DocumentCatalog`: an `Input` read is a fact, a `Context` position held before the evaluation began is a fact, and a `Ledger` key's readers prove what they read themselves (a cache stamps its entries for `DocumentKeptEvaluations.NoteMadeAt`). Every file read through `CompileInputs` while an evaluation records is a fact too (`CompileInputs.Observe`), whichever reader made it. `DocumentEvaluationBudget` checks memoized and served evaluations against the same nesting limits as fresh evaluation. A document let's program for places of a kind (`DocumentLowering.ClosedArithmetic`) and the elements it is written as are kept beside its value in its `DocumentBindingMemo` (`DocumentWritten`, each element in its own scope marked `DocumentScope.Written`); a reader notes a `Program` read that its proof closes again, and a let bound by need is closed where it is read. Pass values through `DocumentEvaluationBudget.Take` to preserve ownership and charging.
- A persistent `WorldCompileSession` publishes a successful compile's kept evaluations in indexed packs. The background writer runs between compiles. When the pending weight reaches the in-memory cache's weight cap, new compiles wait for publication and any compiles already in flight finish. `puck compile` drains its packs at the end, with the same backpressure for multi-source runs. The compile cache verifies the index and each selected record, then `DocumentKeptEvaluations` proves its reads before serving it and marking the pack used. A vocabulary catalog's `DocumentCatalogEncoding` gives its writes a disk spelling and reconstructs them for that proof.

## The verbs

```text
puck format <file> --check
puck lint <file> --strict
puck compile <file> --validate
puck symbol <file> <name>
puck symbol <file> <name> --uses
puck eval <file> "<expression>"
```

Run `puck decompile` to import a JSON document, then edit the source. A bare `puck compile <file>` writes derived JSON beside the source, which is never committed; a cartridge source still writes its JSON under `--validate`. Use `--output` for a disposable cartridge or world compile product where you need the artifact. Keep the working directory and imports consistent with the authored package.

## Other pages that own the detail

- [The `.puck` language](../../../docs/reference/dsl.md), [diagnostics](../../../docs/reference/diagnostics.md) and [world vocabulary](../../../docs/reference/world-vocabulary.md).
- [CLI reference](../../../docs/reference/cli.md) for the DSL verbs.
- [`Puck.Transpiler`](../../../src/Puck.Transpiler/README.md) and [`Puck.World.Transpiler`](../../../src/Puck.World.Transpiler/README.md) READMEs.

## Route adjacent work

| Skill | For |
|---|---|
| [puck-world](../puck-world/SKILL.md) | Document composition, mutations and running a World. |
| [sdf-authoring](../sdf-authoring/SKILL.md) | Creation shapes, rigs and materials. |
| [input](../input/SKILL.md) | Channels, modes and bindings. |
| [state](../state/SKILL.md) | Expression, rule and state execution. |
| [rom-forge](../rom-forge/SKILL.md) | Cartridge-specific lowering and native compilation. |
| [dashboard](../dashboard/SKILL.md) | Editor and browser integration. |
