# Engine duplicates outside the GPU, the world and rendering

This page lists places where two or more parts of the engine answer the same question with different code. It covers simulation and the tick, networking and the wire, hosting and the release channel, the `.puck` language, and the CLI. The world and rendering systems are mapped in [the system map](../system-map.md). The GPU is out of scope for now (the owner's ruling).

The owner's framing: the hard part of deduplication is detecting it and weeding out the false positives; fixing a confirmed duplicate should be easy. So each entry is one of three kinds:

- **Confirmed duplicate:** the same question answered the same way, more than once. The entry names one home, what each caller switches to, and what is deleted.
- **Disagreement:** the same question answered differently. That is a bug, so the entry gives inputs that make the two answers differ.
- **False positive:** code that looks alike but answers a different question, or needs different freshness or placement. These entries save the next person from checking them again.

Entries are ranked by payoff: bugs closed, lines deleted, and what they unblock in [the current wave](../wave.md). "Reproduced" means a command showed the failing case; "argued" means the failing case comes from reading the code. The change that fixes an entry deletes it from this page.

## Summary

| Rank | Question | Kind | Payoff |
|---|---|---|---|
| 1 | What does `7 / 2` mean in a document? | Disagreement, reproduced | Moving an expression from a rule into a `let` changes its value or refuses it, against the owner's "ergonomic is optimal" ruling. Fixed: a constant folds once, in the kind of the place it lands (`RuleCompiler.TryFoldConstant`). |
| 2 | Is this build current with its checkout? | Disagreement, argued | Three answers (git, revision only, file times). Closes a false "restart owed" in the edit loop and deletes about 60 lines, including three of four repository-root searches. |
| 3 | Were these stored bytes written in the layout I read? | Disagreement in mechanism, argued | The wire format's identity is generated; checkpoint, replay, journal, root and compiled-world formats use hand-bumped numbers nothing enforces. Matters to the wave's checkpoint-restore work. |
| 4 | Is the process that wrote this still the same process? | Disagreement, argued | Three readings of a process's start time, two against the rule `ProcessInspection` documents. |
| 5 | What does the uncommitted tree hold? | Duplicate with a disagreement, argued | Two `git status` readers; the World artifact key's exclusion of generated shader files is undone by the build stamp it also folds in. |
| 6 | Which running World is this id? | Confirmed duplicate | The CLI and the MCP adapter each find Operator attachments with their own copy. About 40 lines. |
| 7 | Fetch and verify a set of release objects | Duplicate with a disagreement, argued | Two parallel fetch loops, one retrying three times with no wait, one never retrying; a third fetch-and-verify in `PinnedReleaseSource`. Ship path, wave goal 1. |
| 8 | What file does an import or basis name? | Disagreement, argued | The editor resolves `name.world.puck`, which the compiler never does. |
| 9 | Empty a tally or window row | Confirmed duplicate, small | Two effect classes that differ only in a constant name, both equal to `RuleWorkBudget.DoorUnits`. |
| 10 | Time left before a deadline; timestamps to engine ticks | Confirmed duplicates, small | `WaitDeadline` and `TextAnswerDeadline`; `TickClock` and `InputClock`. |

## 1. Division means two things in one document (disagreement, reproduced)

The `.puck` language evaluates expressions in two places. A `let` and other compile-time values are folded by `DocumentLowering`, which treats numbers as reals. A rule's expression is kept as a program and run by `ExpressionArithmetic` in the destination cell's kind, where integer division truncates toward zero. So `7 / 2` means 3.5 in one place and 3 in the other. The rule compiler refuses a fractional value in an integer cell, so moving an expression from a rule into a `let` either refuses the document or changes its value.

A `DocumentLowering` comment says integer division is spelled `floor(a / b)`, "the rule language's own `floor`… the same rounding", which reads as if both evaluators treat `/` as real division. The runtime does not.

Failing case, slots of `kind: Int`:

```text
let half = 7 / 2
rule "div" { when req == 1  mode: Edge
  a = 7 / 2      // compiles to a runtime Divide over Int: a becomes 3
  c = half       // folded to 3.5: PUCK030 EffectSourceKindMismatch, "requires kind=Int but found kind=Fixed"
}
```

Evidence:
- `src/Puck.Transpiler/Lowering/DocumentLowering.cs:1417-1427`: compile-time `/` is `lNum / rNum` on reals.
- `src/Puck.State/Expressions/Runtime/ExpressionArithmetic.cs:9-10`: "Integer division truncates toward zero".
- `src/Puck.State.Rules/Compiler/RuleCompiler.Conversions.cs:6-14`: Fixed into Int is refused.

**The ruling:** a `let` is a spelling, so it lowers to the form written in place. It carries its expression, and the one run-time arithmetic evaluates it in the kind of the place it lands. Fixed through `RuleCompiler.TryFoldConstant`; the document's own places (counts, indices, bounds) stay real arithmetic and refuse a fraction rather than truncate it.

## 2. Three answers to "is this build current with its checkout?" (disagreement, argued)

- `BuildStamp.MismatchWith` compares the commit and a fingerprint of the uncommitted build inputs (`SourceTreeStamp`). The World artifact store uses it.
- `CliRevision.StaleWarningAsync` compares the commit alone, with its own `git rev-parse`. `puck --version`, the MCP adapter and unknown-member refusals use it.
- `WorldBuildCurrency.NewestPastBuild` compares file modification times of `src/<assembly>/` sources against each `Puck*.dll` beside the World, and explains a refused reload with "restart owed".

Failing cases:
- **A stale CLI stays silent:** a CLI built from a dirty tree at commit X, then more edits at X. `BuildStamp` reports a mismatch; `CliRevision` says nothing.
- **A false "restart owed":** a World built at X, then `git switch other && git switch X`. The bytes equal what was built, so `BuildStamp` matches; git rewrote file times, so `WorldBuildCurrency` reports a restart owed.
- **A missed edit:** an edit to `build/`, `Directory.Build.*` or `src/Puck.Analyzers/` changes the build's output, but no `Puck*.dll` of that name sits beside the World, so `WorldBuildCurrency` never sees it.

Each also finds the checkout root its own way: Puck.slnx alone (`RepositoryPaths.FindRootAbove`), Puck.slnx and `.git` (`SourceTreeStamp.CheckoutAbove`), Puck.slnx and `src` (`WorldBuildCurrency.CheckoutOf`), and an inline walk in `CliRevision`.

**Home:** `BuildStamp`, with `SourceTreeStamp.CheckoutAbove` as the one root search. `WorldBuildCurrency.RestartOwed` and `CliRevision.StaleWarningAsync` both become `BuildStamp.Running.MismatchWith(directory)`; the former runs only after a refused reload, so the git call costs nothing on a hot path. Delete `WorldBuildCurrency.NewestPastBuild`, `CheckoutOf`, the `Sources` walk and the inline root search in `CliRevision`.

Evidence:
- `src/Puck.Hosting/BuildStamp.cs:50-54, 70-72`
- `src/Puck.Cli.Core/CliRevision.cs:51-58, 66-90` (its own `Ascend` probe at line 71)
- `src/Puck.World/WorldBuildCurrency.cs:28-46` (`written > built` at line 40) and `:67-73`
- `build/SourceTreeStamp.cs:54-64, 195-200`
- `build/RepositoryPaths.cs:40-48`

## 3. Stored-format identity: generated for the wire, hand-bumped for storage (disagreement in mechanism, argued)

For the live wire, `WireIdentityGenerator` derives `WorldWire.Identity` and `PeerWireProtocol.ProtocolKey` from source, so nobody maintains them. For stored bytes, the answer is a hand-bumped integer: checkpoints `WorldAuthorityCheckpointCodec.SupportedVersion`, replay tapes `WorldReplaySnapshot.Version`, the store journal `JournalVersion`, the authority root `CurrentVersion`, and `CompiledWorld.FormatVersion`. A hand-bumped number is a recorded ledger, which AGENTS.md keeps deleted.

The checkpoint body is made of generated wire sections (`WorldPopulationEntryCheckpoint.Walk`). Its content pin proves the bytes intact, not that their layout matches this build's.

Failing case (argued): a change adds a field to a section that checkpoints carry, without bumping `SupportedVersion`. A checkpoint written before the change passes the version and pin checks, then decodes under the new layout: it fails partway through the body or reads shifted values.

**The ruling (the lead):** a narrower generated identity per format, made by the wire's own generator, so there is one implementation and no second hasher. Each stored format's identity is generated from the definition that format serializes (the checkpoint's sections, the replay's records, the journal's entries, the root's and `CompiledWorld`'s shape), so it changes exactly when that format's bytes would. A mismatch refuses the stored file and the derived data is made again (AGENTS.md rule 5: no migration, no shim). Delete the five constants and their bump discipline.

Evidence:
- `src/Puck.Analyzers/WireIdentityGenerator.cs:1-11`
- `src/Puck.World.Server/WorldWire.cs:8`
- `src/Puck.Networking/Peers/PeerWireProtocol.cs:23`
- `src/Puck.World.Server/WorldAuthorityCheckpointCodec.cs:67, 152`
- `src/Puck.World.Server/WorldReplaySnapshot.cs:330`
- `src/Puck.World.Protocol/Codecs/WorldAuthorityStoreWireCodec.cs:35, 85`
- `src/Puck.World.Server/WorldAuthorityRoot.cs:116`
- `src/Puck.World.Schema/CompiledWorld.cs:49`

## 4. Three readings of a process's identity (disagreement, argued)

`ProcessInspection.StartTicks` documents the rule: every holder file, mark and ancestry check compares one reading of a process's start, and "none may read the start time another way". On Linux, `Process.StartTime` is the wall clock minus uptime and differs between readers. Two places read it anyway:
- `AtomicFile.WriterClaim` compares `Process.StartTime` in Unix seconds within ±2 s.
- `LocalEndpointInfo.IsHostRunning` compares `Process.StartTime` within 2 s.

Failing case (argued): on Linux, a process id reused within two seconds of the old process's start, as can happen under load when ids wrap. Both tolerant checks pass; `StartTicks`, which reads `/proc/<pid>/stat` field 22 exactly, fails. A temporary file's writer, or a stale endpoint descriptor, is taken for a live one.

**Home:** move `ProcessInspection.StartTicks` down into `Puck.Confinement`, which Hosting, Networking and Confinement all reach. `AtomicFile` and `LocalEndpointCapability` stamp and compare those ticks. Delete both tolerance constants and both `StartTime` readers. `ProcessClock.StartTimestamp` and the uptime in `HostMemoryCommandModule` use `StartTime` for display only, which is fine.

Evidence:
- `src/Puck.Hosting/ProcessInspection.cs:102-127`
- `src/Puck.Confinement/AtomicFile.cs:74-100`
- `src/Puck.Networking/LocalEndpointCapability.cs:60-64, 327-331`

## 5. Two readers of "what does the uncommitted tree hold" (duplicate with a disagreement, argued)

`SourceTreeStamp.TryRead` runs `git status` over the whole checkout, keeps the changes `IsBuildInput` accepts (everything but Markdown, `docs/`, `worlds/` and `.claude/`) and fingerprints them with `git hash-object`. `CheckoutContent.TryRead` runs its own `git status` over closure roots and records each changed file's on-disk identity.

`WorldArtifactKey.TryCompute` folds both: the expected `BuildStamp`, then the `CheckoutContent` snapshot. It skips generated shader declaration files in the snapshot because "their on-disk drift is output, not a source edit", but the build stamp it also folds in still counts them, since they live under `src/`.

Failing case (argued): a checkout whose only change is a regenerated shader declaration file. The snapshot ignores it, the stamp's fingerprint changes, so the artifact key changes and the World is rebuilt. Settle it by changing one generated interface file and computing the key twice.

**Home:** `SourceTreeStamp.ReadChanges` as the one `git status` reader (it must stay BCL-only for the build task). `CheckoutContent` keeps its root filter and its no-`.git` archive path. Generated outputs are excluded in `SourceTreeStamp.IsBuildInput`, so the stamp and the key agree.

Evidence:
- `build/SourceTreeStamp.cs:72-101, 147-152`
- `src/Puck.Cli.Core/CheckoutContent.cs:194, 203`
- `src/Puck.Cli.Harness/WorldArtifactKey.cs:54-56, 67-73`

## 6. Two Operator-attachment finders (confirmed duplicate)

`OperatorAttachment.Discover` and `Names` in the MCP adapter, and `SweepWorld.Find` in the CLI, both spell `puck-control-*.json` themselves (while `LocalControlServer` writes `puck-control-{host}.json`), list it in the temporary directory, keep the descriptors `IsHostRunning` accepts, and match a world by attachment id or process id. They agree today, but `SweepWorld` hard-codes `Path.GetTempPath()` while `LocalControlServer` takes a directory, so a World given another directory would be found by one and not the other.

**Home:** a static on `LocalEndpointCapability` or `LocalControlServer` that owns the file name, the pattern, `Discover(directory)` and `Find(directory, world)`. Delete the two pattern constants, `SweepWorld.Find` and `OperatorAttachment.Names`. About 40 lines.

Evidence:
- `src/Puck.Cli.Runs/Sweep/SweepWorld.cs:19, 282-296`
- `src/Puck.Mcp/OperatorAttachment.cs:19, 84-120`
- `src/Puck.Hosting/Control/LocalControlServer.cs:55-59`

## 7. Release objects are fetched by two loops and verified three times (duplicate with a disagreement, argued)

`ContentAddressedUpdateStager.StageAsync` (the installer) and `WorldCachesCommand.TakeAsync` (`puck world caches fetch`) run the same parallel loop over `ReleaseObjectFetch.TryFetchAsync` at `ReleaseObjectFetch.Parallelism`, stopping the batch on the first refusal. The caches verb retries each object up to three times back to back with no wait; the installer never retries. `PinnedReleaseSource.TryGetLatestManifestAsync` has a third copy of fetch, compute `ContentPin`, compare.

Failing case (argued): a transient edge-cache miss on one object. `puck world caches` gets it on the second immediate try; a player install refuses the whole update. An immediate retry also does not wait out the throttling it is meant to survive.

**Home:** `ReleaseObjectFetch`, with a `TryFetchAllAsync` that owns the loop and one retry policy built on `Puck.Abstractions.Retry` or `ExponentialBackoff`. The stager and the caches verb call it; `PinnedReleaseSource` calls `TryFetchAsync`. Delete one loop, the private attempt loop and the duplicated verify. This is on the ship path (wave goal 1).

Evidence:
- `src/Puck.Launcher/Release/ContentAddressedUpdateStager.cs:58-73`
- `src/Puck.Cli.Release/Automation/WorldCachesCommand.cs:36, 359-381` (attempt loop at line 370)
- `src/Puck.Launcher/Release/PinnedReleaseSource.cs:28-35`
- `src/Puck.Launcher/Release/ReleaseObjectFetch.cs:21-32`

## 8. The editor resolves import names the compiler does not (disagreement, argued)

The compiler resolves an `import` or `basis` name through `IDocumentVocabulary.TryResolveImport`, which uses `WorldDefinitionFileSource.TryResolveDocumentIn` and `WorldDocumentName`: a name maps to `name.puck` or `name.world.json` only. The editor's `PuckSymbolResolver.ResolveImportOrBasisFile` asks the vocabulary first, and when that gives no library it also probes `.puck`, `.world.puck` and `.world.json`, spelled as literals rather than through `WorldDocumentName.SourceSuffix` and `DocumentSuffix`.

Failing case: a directory holding only `shard.world.puck`, and a document with `basis "shard"`. Go-to-definition opens `shard.world.puck`; the compiler refuses with "has neither a source nor a document".

**Home:** the vocabulary. For a document import, the editor uses `TryResolveDocumentIn`'s `sourcePath` or `documentPath`, whichever exists. Delete the suffix loop.

Evidence:
- `src/Puck.World.Transpiler/Lsp/PuckSymbolResolver.cs:60-84`
- `src/Puck.World.Transpiler/Lowering/WorldDocumentVocabulary.cs:241-283`
- `src/Puck.World.Schema/WorldDocumentName.cs:32, 39, 141`

## 9. Two row-reset effects (confirmed duplicate, small)

`TallyResetEffect` and `WindowResetEffect` have the same constructor, reads, writes, cost and door count. The cost names `TallyWork.CellWrite` or `WindowWork.CellWrite`, both equal to `RuleWorkBudget.DoorUnits`. Their firings are not symmetric: the tally reset is written inside `RuleEvaluator.FireTallyReset`, while the window reset calls `StateWindow.TryReset`.

**Home:** one `RowResetEffect` carrying the row's domain, with a tally reset on `StateTally` beside `StateWindow.TryReset`, so the evaluator dispatches both the same way. Delete one class and the inline tally logic.

Evidence:
- `src/Puck.State.Rules/Tally.cs:6, 145-174`
- `src/Puck.State.Rules/Window.cs:7, 152-178`
- `src/Puck.State.Rules/Evaluation/RuleEvaluator.Effects.cs:611-616, 1123-1146, 1186-1202`

## 10. Deadlines and timestamp conversions (confirmed duplicates, small)

- **Time left before a deadline.** `WaitDeadline` reads `Stopwatch` directly and turns a `TimeSpan` into ticks through `double`; `TextAnswerDeadline` reads a `TimeProvider`. A deadline on the first cannot be driven by a test clock; one on the second cannot join `WaitDeadline.Earliest`. **Home:** `WaitDeadline` on a `TimeProvider`. Delete `TextAnswerDeadline`.
- **Timestamps to engine ticks.** `TickClock.Sample` (a delta that carries its remainder) and `InputClock.NowTicks` (from an origin, splitting whole seconds) each turn timestamps into `FixedTickConversion` ticks with their own arithmetic. Both are exact today. **Home:** one `FixedTickConversion` method from elapsed time and frequency to ticks and remainder.
- **A wider lead, not checked case by case:** about 106 hand conversions use `Stopwatch.Frequency` or `TimestampFrequency` in these projects. `Stopwatch.GetElapsedTime` or the provider's `GetElapsedTime` would serve most of them.

Evidence: `WaitDeadline.TicksOf` (`src/Puck.Abstractions/Waiting/WaitDeadline.cs`), `src/Puck.Commands/TextAnswerDeadline.cs`, `TickClock.Sample` (`src/Puck.Hosting/TickClock.cs`), `InputClock.NowTicks` (`src/Puck.Hosting/InputClock.cs`).

## False positives

| Looks like | Why it is not a duplicate |
|---|---|
| `ContentDigest`, `ContentPin`, `AssetContentHash` | One home already: both pin types compute through `ContentDigest`. The direct `SHA256` calls left in `IWorldDocumentSource` and `WorldDefinitionFileSource.HashLengthPrefixedParts` hash a different message shape. |
| Retry loops in `WorldAuthorityBlobStore` and `WorldExternalOperationJournal` | Compare-and-swap conflict loops with no wait, not retries. `Retry` and `ExponentialBackoff` are the homes for real retries. |
| `WireFrame`, `HandshakeWireFormat`, `ControlWire`, `LspFraming` | The first three share `WireFrame.TryReadPrefixedBodyAsync`. `LspFraming` implements LSP's own `Content-Length` framing. |
| Free-memory readers in Hosting and the CLI harness | All read through `HostMemory`. `AvailablePhysicalBytes` and `AdmissibleBytes` answer different questions: free memory, and the smaller of that and commit headroom. |
| File watching | `DirectoryChangeSignal` is the only `FileSystemWatcher`; `CompileInputWatch` and `WorldSourceWatch` build on it. |
| Process launching | `ChildProcess` owns it. The private `Git` helpers in `LawProof`, `WorktreeReport` and `RevisionExport` wrap `CliGit` or `ChildProcess`. |
| Continuation digests (`WorldContinuationMemo.DigestTail`, `WorldAuthorityCheckpointCodec.ContinuationTailDigest`) | The memo caches the codec's digest and samples it fresh against the cache. |
| State hashes (`WorldStateHashComposition`, `WorldReplaySnapshot.HashState`) | One composition: the `Pose` scope calls `HashState`, and the other scopes are folds of their own. |
| Custody epoch and mobility epoch | Kept in step on a hop, but a recall advances the custody epoch with no body moving, so they count different things. |
| `AssemblyReach` and `CodeClosure` / `CodeIdentity` | `AssemblyReach` is used only by `WorldCodeWarmer` to warm code, not as an identity. |
| `WorldRuleTimePricing` and `RuleCostCalibration` | Layered: the pricing applies the calibration to the work sheet. |
| `WorldAccountSignIn.Encode` and `WorldFederationCodec.EncodeAuthentication` | The clone scan matched their shape; the payloads differ. |
| Admission re-decided (`WorldGrants.EligibleOperator`, `SiloControlAdmission.Allows`, `AdmittingArrivalRow`) | The first and third match by the retained row identity; the silo matches an OAuth row by issuer and subject. Both find the same row unless two OAuth rows share issuer and subject. Unverified: whether validation forbids that. |

## Leads not followed

- The clone scan's cross-file groups in scope are mostly constructor and accessor shapes. `CellSetSpelling` against `PatternSpelling` (two `TryRead*` parsers in `Puck.State`) is worth one reading.
- The eight `*Store` classes in `Puck.Overlays` look like a hand-written family; they are presentation, outside this page.
- `puck lease quiet` and `WorldBenchmarkCommandModule` fall back to the temporary directory for their output; not checked against `PuckUserDirectory`.
