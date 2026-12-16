# ACO's scheduler miscompiles a spilling compute kernel

## What breaks

On RADV, a compute kernel that needs more than the 256 VGPRs a wave can hold spills to scratch, and ACO's
instruction scheduler then makes it compute wrong answers. Puck meets it in the mesh bake's gradient kernel
(`sdf-mesh-bake-gradient`) compiled at dxc `-O3`: some samples come back with distances far outside float
rounding and gradients pointing the wrong way, and the wrong samples are the same on every run, so it is not a
race. With `ACO_DEBUG=nosched` the same module agrees with the CPU field within rounding, and two runs agree bit
for bit. The same kernel at dxc `-O0` allocates 168 VGPRs, does not spill, and is correct with the scheduler on.

The cause inside ACO is not pinned down. The likeliest reading, unverified, is that the scheduler moves a
scratch reload or a spill store across a write to the same slot.

## Where

- Mesa 26.2.0-devel, git `5c65d4fc31`, RADV and ACO.
- AMD NAVI33 (RDNA 3) in a Steam Machine, Linux 7.2.7-valve2.
- Shaders from dxc 1.9.2609, SPIR-V for Vulkan 1.2 and 1.3.

NVIDIA's driver runs the same `-O3` module correctly, so the defect is the driver's, not the module's.

## Reproduction

The kernel replays headless from a bake capture, with no World:

1. In the humanoid lab (`worlds/debug/labs/humanoid.puck`), with a cold mesh cache, capture group -211's bake:
   `world.shaders.bake-capture <file> lattice -211`.
2. Compile `sdf-mesh-bake-gradient.comp.hlsl` at `-O3` (the shader build's SPIR-V options with `-O0` replaced).
3. Replay it on RADV under each scheduler setting and compare the samples:
   `puck mesh replay-bake <capture> --kernel <module.spv> --samples-out <file>`, once with `ACO_DEBUG=nosched` and
   once without, both with `RADV_DEBUG=nocache`.

The reduction so far:

- The `-O3` module was first cut by hand, replacing the shapes the capture never reaches with stubs, to a
  219 KB module that still differs.
- `spirv-reduce` then ran against an interestingness test that holds when the module passes
  `spirv-val --target-env vulkan1.2`, two `nosched` runs give identical samples, and the default scheduler's
  samples differ from them. It stopped at its 3000-step limit with a 170 KB module that still differs.
  That is not minimal; a longer run, or reducing from a smaller hand-cut start, should get further.

The modules and the 24 MB capture are not kept in the repository. The steps above regenerate them; a capture
from a newer tree may need another group if the lab's avatar changes.

## What Puck does about it

Puck keeps its kernels from spilling on RADV, which keeps them off the defective path. The field walk evaluates
its shapes at one site, and the generated component writes and relief helpers avoid the live ranges that pushed
the gradient kernel past the register file. With that reshape the gradient kernel at `-O3` allocates 256 VGPRs
without spilling, and a replay of group -211 gives bit-identical samples at `-O0` and `-O3`, with and without the
scheduler, with no misses against the CPU field (`puck shaders statistics`, `puck mesh replay-bake`).

The build's `PuckSpirvOptimization` property sets the SPIR-V optimization level. It defaults to `-O0`: on RADV,
`-O3` drops the two bake kernels from six waves per SIMD to four, and it gains nothing on RADV or NVIDIA.

Any kernel that spills on RADV can still hit the defect. `puck shaders statistics` reports spills for every kernel.
Three render kernels still spill: `sdf-world-views`, `sdf-world-views-shade` and `sdf-glass`. Reshaping them is
open work.

This page is deleted when a Mesa release fixes the scheduler, confirmed by replaying the reduced module under both
scheduler settings.

## Report

Not filed, by the owner's choice. A report, if one is ever filed, follows this page's sections and attaches the
reduced module, its disassembly, the 219 KB starting module and, on request, `RADV_DEBUG=shaders` dumps of both
pipelines.
