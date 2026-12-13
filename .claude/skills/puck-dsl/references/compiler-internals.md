# Compiler internals and caching

Details for modifying `Puck.Transpiler` or `Puck.World.Transpiler`. Docs: [`Puck.World.Transpiler` README](../../../../src/Puck.World.Transpiler/README.md).

## Single compile session (`WorldCompileSession`)

- **One pipeline entry point:** Every host (`puck compile`, `puck lint`, `puck embed`, `PuckLanguageServer`, `Puck.World` boot/reload, `Puck.World.Browser`) runs through `WorldCompileSession` (`Compile`, `CompileFile`, `TryCompile`, `CompileBuffer`)—never instantiate a parallel lowering order. Shared parses reuse `PuckSourceTable` by file digest (`world.boot.puck-parses`).
- **Parse-only world index (`WorldSourceIndex`):** `WorldSourceDeclaration` determines which world names a source emits strictly from its parse tree (`let`/`template`/`module`/`import`/`test`-only files emit none), preventing circular compile dependencies during import resolution.
- **Package staging (`WorldStaging`):** Relocates multi-world compositions and generated `test` worlds beside their source, copying cross-drive font assets into a local store while preserving declared content hashes and tracing winning origins via `WorldDocumentOrigins`.

## AST invariants, operands, and origin tracing

- **Generated child walkers:** `SyntaxNode.Children` and `SyntaxNode.MapChildren` are generated from node properties by `SyntaxChildrenGenerator`; any node storing children outside standard properties must override both by hand so `PuckSyntaxRewriter` (formatter/rewriter) and `SyntaxWalk.PathAt` stay consistent.
- **Operands & rule provenance:** `OperandBinder` binds document symbols, `ExpressionSpelling.TryCompileSyntax` emits state expression IR, and `RuleCompiler` / `ProgramClosures` cache kinded closure results. `DocumentLowering.InlineFunctions` preserves `ExpressionNode.Origin` and `SyntaxNode.Origin`, and `WorldDocumentEmitter.ProgramNode` registers each compiled instruction pointer so `RuleException` pinpoints the authored source line.

## Sound memoization (`CompileInputs` & `DocumentKeptEvaluations`)

- **Every read goes through `Puck.Assets.CompileInputs`:** Inside a `Record` scope, file bytes, absent/present probes, and directory listings (spelled with exact filesystem casing) are logged so held/persisted compiles invalidate precisely when an imported module or lock changes (`world.boot.compiles`, `world.boot.puck-cache-hits`).
- **Proven kept evaluations:** `DocumentKeptEvaluations` tracks lexical and invocation reads (`ExpandTemplateOverlay`, `DocumentBindingMemo`, `DocumentWritten` under `DocumentScope.Written`). Ambient context must pass through `DocumentAnnotation<T>` (`Input`, `Context`, or `Ledger` keys stamped via `DocumentKeptEvaluations.NoteMadeAt`) and budget charges go through `DocumentEvaluationBudget.Take`.
- **Persisted cache & backpressure:** `WorldCompileSession` persists valid kept evaluations asynchronously (`DocumentCatalogEncoding`), applying backpressure at memory caps (`puck compile` drains at exit), and validates every recorded file fact up front before trusting cached payloads.

## Language server (`PuckLanguageServer`)

- Shares `CompileBuffer` per open file, `DocumentSymbolUses` (`puck symbol --uses`), `PuckSemanticTokens`, and `LspJson`. Top-level `let` inlay hints carry a 250 ms budget; state-row kind hints read the buffer's latest valid compile; rename updates `let`/`template`/`function` identifiers across open buffers and `worlds/` while refusing partial string-based state-row or prototype renames.
