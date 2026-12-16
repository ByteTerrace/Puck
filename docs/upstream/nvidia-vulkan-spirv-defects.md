# NVIDIA's Vulkan driver mishandles three SPIR-V forms the SDF kernels once used

## What breaks

Three forms in a kernel go wrong on NVIDIA's Vulkan driver:

- **A signed remainder of a negative operand.** DXC emits `OpSRem` for `%` on `int`. The driver answers it wrongly when an operand is negative, where Direct3D 12 answers it right.
- **A real SPIR-V function call.** A `[noinline]` function stays a call in the SPIR-V, and the driver loses the device when the kernel runs.
- **A dynamically indexed local array.** The compiler keeps it, a `static const` table included, in per-thread local memory, so the kernel spills with no sign in the source.

## Where

NVIDIA's Vulkan driver. The driver and DXC versions and the cards of each first sighting were not recorded, so none is claimed here.
## Reproduction

None is kept as a minimal module. The forms, as the kernels met them:

- **Signed remainder.** `%` on an `int` whose operand can be negative, compiled to `OpSRem`. Compare the result read back from Vulkan with the same kernel on Direct3D 12.
- **`[noinline]`.** A function marked `[noinline]` that a kernel calls, compiled with the build's SPIR-V options (`ShaderCompiler.Identity.cs`).
- **Local array.** A local array, a `static const` table included, indexed by a value the compiler cannot resolve to a constant. `puck shaders statistics --directory <passes> --kernel <stem>`, or the `[pipeline-statistics]` line a World writes under `--capture-tool renderdoc` or `--debug-layers`, shows `Local Memory Size` nonzero, its bytes in the low 32 bits.

## What Puck does about it

- Lift a possibly negative value to non-negative and wrap it as `uint`, as `sdfMeshIrradianceSlot` and `sdfMeshIrradianceWrapped` do (`shade/sdf-mesh-irradiance.hlsli`). No kernel takes a signed `%` of a value that can be negative.
- Never write `[noinline]`: the kernels reach the field walk through one inlined `mapCore` call site each, with more samples going through a rolled `[loop]`.
- Index local arrays by constants only: unroll the loop to the array's length and guard the body (`if (i < count)`), or pick the element by comparison. DXC's SPIR-V unroller leaves a loop with a `break` rolled.

The rendering skill's "Editing kernels" section holds these as rules for a kernel author. Removing any of them waits on a driver fix that every supported NVIDIA Vulkan driver carries.

## Report

Not filed yet.
