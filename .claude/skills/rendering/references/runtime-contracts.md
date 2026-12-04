# Render-graph runtime contracts

Trace graph realization and publication through `RenderGraphRuntime` and `ShaderPipelineRenderNode`. For SDF passes, trace `SdfWorldPassRecorder` and the generated kernel interfaces. [Shader reference](../../../../docs/reference/shaders.md)

## Image lifetime and results

- Hold each image version for every GPU reader until its fence completes. A graph replacement retires the previous generation after its outstanding submissions complete. A capture holds the exact image version or a copy of its pixels through readback.
- Carry disclosure provenance with every external output, binding and hold (`DeliveryContent`, `RenderGraphExternalOutput`, `RenderGraphExternalInput`, `ShaderPipelineExternalImage`, `ShaderPipelineExternalBuffer`) through `DeliveryLabel` (unclassified by default, `DeliveryPublicSource`, `DeliverySpan` sets and `DeliveryLabel.External`), ended only by `DeliverySpanSource` and checked through `DeliveryLatch`. `RenderGraphRuntime` records outputs through `RememberOutput` (including `ConvertForCapture`), and `ShaderPipelineRenderNode.FrameBindingLabel` binds each published frame to the labels it read so an ended label unpublishes before presentation.
- Binding an unclassified value throws (`ShaderPipelineRenderNode.BindImage`, `BindBuffer`), and an unclassified producer output reads as nothing, so its readers bind the stand-in (`RenderGraphStandIns`). A frame presented again without rendering (a paused node, an output selection) keeps the label it was made under, never the route the instance has now. A frame has one latch (`FrameContext.Latch`, which `RenderGraphRuntimeNode.ProduceFrame` captures only when the host gave none), and the runtime, its nodes and package reads decide against it, so a cut accepted mid-frame changes nothing in that frame and everything in the next. A node checks every external binding against it each time it records (`ShaderPipelineRenderNode.ValidateBindingsForRecord`): an ended image binding is replaced by the stand-in and its hold released, and an ended buffer binding withholds the render until the buffer is bound again, since a buffer has no stand-in.
- Resolve every required image source to the version the pass samples. Propagate the original readiness or refusal cause through the render result. Mark a render complete after its required passes submit.
- A view skipped by cadence keeps its history. Invalidate on a semantic change or an unseen view epoch using the history owner. Add changed inputs to the cadence signature wherever a retained pass reads them.
- If an empty visibility pass skips its draw, its targets must already hold the clear value for that view. Retained hits name draw and triangle indices from the producing frame. Check `SdfWorldPassRecorder.TargetsHoldClear` before changing the skip or landing path.

## Field, shading and residency

- Generate the C# and HLSL instruction semantics from the same catalogue and shared formulas. Build layouts through `SdfKernelInterfaces` and test the reader against the producer when a packed lane moves.
- An authored shade program owns its program row and its per-program dispatches. Keep fallback output available until the program is ready. Hold a pipeline generation until the frames using it retire. Follow `SdfShadeHlsl` and `SdfWorldPasses` for lowering and pass admission.
- A field or moving blend is valid within its scope and motion owners. Preserve conservative bounds through the complete scope. Reuse the baked mesh under a pose change where its geometry stays the same.
- Keep mesh and buffer ownership with the residency. An upload or relocation publishes draw rows only after their data lands. Retire old rows when all readers complete. Charge a held region before admitting work that references it.
