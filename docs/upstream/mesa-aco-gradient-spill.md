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
- AMD NAVI33 (RDNA 3) in the Steam Machine, Linux 7.2.7-valve2.
- Shaders from dxc 1.9.2609, SPIR-V for Vulkan 1.2 and 1.3.

NVIDIA's driver runs the same `-O3` module correctly, so the defect is the driver's, not the module's.

## Reproduction

The kernel replays headless from a bake capture, with no World:

1. In the Moth lab (`worlds/debug/labs/moth.puck`), with a cold mesh cache, capture group -211's bake:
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
from a newer tree may need another group if the lab's Moth changes.

## What Puck does about it

- The shader build compiles SPIR-V at `-O0` (`ShaderCompiler.StepsOf`). On RADV that keeps the bake kernels at
  168 VGPRs and 6 waves per SIMD, where `-O3` allocates 256 and spills.
- Kernels are shaped to fit the register file without spilling: the field walk evaluates its shapes at one site,
  and the generated component writes and relief helpers avoid the live ranges that pushed the gradient kernel
  past the limit (`puck kernel-statistics` reads each kernel's registers and spills).

Dropping the workaround needs a Mesa release with the scheduler fixed, confirmed by replaying the reduced module
under both scheduler settings. Even then, `-O0` against `-O3` stays a measured choice per backend: `-O3` costs
RADV occupancy on these kernels whether or not it spills correctly.

## Report

Drafted, held for the owner. The draft follows this page's sections, attaching the reduced module, its
disassembly, the 219 KB starting module and, on request, `RADV_DEBUG=shaders` dumps of both pipelines.
