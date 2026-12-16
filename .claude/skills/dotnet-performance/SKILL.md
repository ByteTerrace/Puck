---
name: dotnet-performance
description: >-
  Use when measuring or tuning .NET hot paths, AllocationWindow, SIMD, JIT
  disassembly, GC/tiering, or AOT/trim analysis. Not for GPU shader/pass
  profiling (rendering).
---

# .NET performance

Check effective runtime and analyzer settings in `Directory.Build.props`, the target project, and `*.runtimeconfig.json`. Keep collector and tiering settings consistent before comparing World, benchmark, and test hosts.

## Measurement traps that bite

- **Allocations:** Warm the real operation and measure with `Puck.Abstractions.Counting.AllocationWindow.Least` across repeated windows at fixed workload, tier, and GC settings; heap size alone hides transient allocations.
- **Host mismatch:** Test hosts run blocking Server GC (and some disable tiering), whereas `Puck.World` runs Workstation GC with dynamic PGO—never compare raw counts across different host shapes.
- **Pauses vs. starvation:** A long pause that is mostly suspension indicates thread starvation, not heap work; `CollectorWatch` splits suspend time from GC work.
- **Another process:** `puck profile heap|allocations|samples --pid <pid>` names a running World's heap tenants, allocation sites and thread time through its diagnostics port; read them as attribution, never as timings.
- **Sampled profiler bias:** `dotnet-trace` only lands at GC safe points, over-charging helpers with loops/safe points (`Buffer.BulkMoveWithWriteBarrier`, `Buffer.Memmove`) and under-charging tight inlined math. Confirm sampled suspects by timing targeted ablations.
- **Workload counters:** Run `puck bench world` and read `IWorkCounterSource.WorkKinds`; confirm the modified path actually ran (`host.memory` `jit methods` includes tier-ups alongside first compiles). Rebuild the base commit after any SDK or runtime change.
- **Simulation SIMD:** SIMD reassociation inside deterministic simulation paths must preserve bit-identical reduction order, rounding, and overflow behavior (`docs/reference/maths.md`).

## Reading JIT assembly on .NET 11

- BenchmarkDotNet's `DisassemblyDiagnoser` cannot read the .NET 11 runtime. Use the JIT directly: set `DOTNET_JitDisasm=<method>` and `DOTNET_JitStdOutFile=<file>` on a scratch process or `puck bench` run.
- Confirm the tier actually running hot with `DOTNET_JitDisasmSummary=1` (each `JIT compiled` line prints its tier in brackets; `DOTNET_ReadyToRun=0` isolates what R2R images save).
- Pin a timing harness to one core only *after* warm-up, otherwise pinning starves background tiering.
- Inspect for surviving bounds checks, boxing, hidden allocations, missed inlines, loop spills, missed vectorization, and redundant loads.

## AOT and trimming

Run a Release build with `-p:PuckAotAnalysis=true` to match CI's AOT/trim analyzers. Fix `IL2026`/`IL3050` at the call site and prefer source-generated `JsonTypeInfo` overloads for JSON. See [contributing](../../../docs/contributing.md).

## Route adjacent work

| Skill | Use when the task involves |
|---|---|
| [rendering](../rendering/SKILL.md) | GPU frame cost, shader occupancy, and device allocations. |
| [world-operator](../world-operator/SKILL.md) | Running `puck bench` lanes (`route`, `counters` and the rest) or live World measurements. |
| [tooling](../tooling/SKILL.md) | MSBuild properties, build identity, and packaging. |
