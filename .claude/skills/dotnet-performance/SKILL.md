---
name: dotnet-performance
description: "Measures and tunes Puck's .NET hot paths, allocation, SIMD, tiering and first-call latency. Routes to AllocationWindow, puck bench, and the AOT and trim analyzers."
---

# .NET performance

Find effective runtime and analyzer settings in `Directory.Build.props`, the target project, and the application's runtime configuration. Check the runtime tier and collector settings before comparing the World, a benchmark and a test host.

## Measure the path that changes

- For allocations, warm the actual operation and use `Puck.Abstractions.Counting.AllocationWindow.Least` over repeated windows. Keep the workload, tier and GC configuration fixed. Heap size alone cannot show a transient allocation.
- Use `puck bench world` for the workload and read its `IWorkCounterSource.WorkKinds`. Use `puck measure request` for a lead's paired timing window. Confirm the changed path executed. [Performance changes](../../../docs/development/contributing.md#performance-changes)
- Inspect generated code at the tier where the cost occurs. A frequently entered dispatcher can reach optimized code while a rarely called helper still runs in its first tier. Separate first-call, warm-up and steady-state measurements.
- When replacing a collection or a LINQ pipeline, preserve order, short-circuiting, and enumeration semantics. Check allocations and generated code before trading readability for a specialized loop.
- A SIMD reassociation on a replayed value path needs bit-identical results. Preserve reduction order, rounding and overflow behavior. [Deterministic primitives](../maths-usage/SKILL.md)
- Test hosts run blocking server GC and some turn tiering off, while the World runs workstation GC with dynamic PGO, so counts do not compare across hosts.
- `host.memory`'s `jit methods` counts tier-up as well as first compiles.
- A long pause that is all suspension is a starved thread, not a heap. `CollectorWatch` splits each pause into suspend and work.
- A runtime or SDK change moves the baseline. Rebuild the base commit on the new SDK before comparing.
- `dotnet-trace`'s sampled stacks land only where the runtime can stop a thread, so they over-charge helpers that have loops and safe points (`Buffer.BulkMoveWithWriteBarrier`, `Buffer.Memmove`) and under-charge tight inlined arithmetic. Before acting on a sampled profile, confirm the cost by timing variants of the workload with one ingredient removed at a time.

## Read a hot method's assembly

Every wave checks the generated code of the hot methods it changed (AGENTS.md, "Performance and code health are always the top focus").

- Set `DOTNET_JitDisasm=<method>` with `DOTNET_JitStdOutFile=<file>` for a scratch process or a `puck bench` run. BenchmarkDotNet's `DisassemblyDiagnoser` cannot read the .NET 11 runtime, so the JIT's own output is the instrument.
- Read it at the tier that runs hot: warm up first, then confirm the tier with `DOTNET_JitDisasmSummary=1`, where each `JIT compiled` line carries its tier in brackets. Tier0 and FullOpts lines in a precompiled build are code the ReadyToRun image lacks (generics over another version bubble's types, `UnsafeAccessor` externs, IL stubs); the Tier1 family is tier-up. `DOTNET_ReadyToRun=0` shows what the images save.
- Look for what the source didn't ask for: bounds checks that survived, boxing, hidden allocations, calls that should have inlined, spills in the loop, missed vectorization, and redundant loads.
- Pin a timing harness to one CPU only after warm-up, since pinning starves the background tiering thread.

## AOT and trimming

Use a Release project build with `-p:PuckAotAnalysis=true` to exercise the same analysis invoked by CI. Diagnose IL2026 and IL3050 at the call site. For JSON, prefer a source-generated `JsonTypeInfo` overload with the owning context. Inspect the project before making claims about the code path in a published executable.

## Route adjacent work

| Skill | For |
|---|---|
| [maths-usage](../maths-usage/SKILL.md) | Deterministic primitives and rounding. |
| [verification](../verification/SKILL.md) | Run provenance and paired measurements. |
| [tooling](../tooling/SKILL.md) | Project properties, builds and publication. |
| [rendering](../rendering/SKILL.md) | Device allocation and shader cost. |
