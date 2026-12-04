# Render-graph runtime contracts

Trace graph realization and publication through `RenderGraphRuntime` and `ShaderPipelineRenderNode`. For SDF passes, trace `SdfWorldPassRecorder` and the generated kernel interfaces. [Shader reference](../../../../docs/reference/shaders.md)

## Image lifetime and results

- Hold each image version for every GPU reader until its fence completes. A graph replacement retires the previous generation after its outstanding submissions complete. A capture holds the exact image version or a copy of its pixels through readback.
- Resolve every required image source to the version the pass samples. Propagate the original readiness or refusal cause through the render result. Mark a render complete after its required passes submit.
- A view skipped by cadence keeps its history. Invalidate on a semantic change or an unseen view epoch using the history owner. Add changed inputs to the cadence signature wherever a retained pass reads them.
- A picture a viewer may no longer see is a trust boundary with one door, the withdrawal reset (`RenderGraphRuntime.Withdrawal.cs`, `ShaderPipelineRenderNode.Withdrawal.cs`). Each node unions the label of everything it stores; at the frame's latch a node whose label is refused drops its publication, uninitializes what it stores and advances its `Generation`, and package state stamped with an older generation fails closed. A copy that leaves the graph carries its label where it is read: lighting binds neutral until an allowed reduction is submitted, an export slot labels the probes that read it, and a comparison hold labels its capture. Label any new stored or exported product, or a cut cannot reach it.
- If an empty visibility pass skips its draw, its targets must already hold the clear value for that view. Retained hits name draw and triangle indices from the producing frame. Check `SdfWorldPassRecorder.TargetsHoldClear` before changing the skip or landing path.

## Field, shading and residency

- Generate the C# and HLSL instruction semantics from the same catalogue and shared formulas. Build layouts through `SdfKernelInterfaces` and test the reader against the producer when a packed lane moves.
- An authored shade program owns its program row and its per-program dispatches. Keep fallback output available until the program is ready. Hold a pipeline generation until the frames using it retire. Follow `SdfShadeHlsl` and `SdfWorldPasses` for lowering and pass admission.
- A field or moving blend is valid within its scope and motion owners. Preserve conservative bounds through the complete scope. Reuse the baked mesh under a pose change where its geometry stays the same.
- Keep mesh and buffer ownership with the residency. An upload or relocation publishes draw rows only after their data lands. Retire old rows when all readers complete. Charge a held region before admitting work that references it.
