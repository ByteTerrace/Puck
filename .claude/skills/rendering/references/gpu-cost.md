# GPU cost: registers, waves, memory and sync

Read this before changing a kernel's live state, a groupshared layout, a
dispatch shape, a submission, a fence wait or a GPU allocation, or when a pass
reads slow in `world.gpu-timing`. Back to [../SKILL.md](../SKILL.md). The
[performance and cost](contracts.md#performance-and-cost) section owns
the live levers and counters; this page owns what a kernel costs on the
hardware and how to read it. Each rule names the Puck kernel or host code and
the measurement behind it; a general claim cites two public sources
([sources](#sources)).

## Attribute memory by layer

`GpuDeviceMemoryWork.IsDeviceLocal` sorts each allocation's role into one of two
disjoint backend rows: device-local bytes (aperture storage is already inside them)
and host-visible bytes (upload, staging and readback heaps). `host.memory owners 0`
appends both; neither includes driver internals or swapchain images. Device-local
plus host-visible is what the backend's counted allocations hold, and on the Deck's
unified memory both come out of the same physical pool. Those readings overlap
the account's; what adds is `host.memory`'s physical rows per pool (device
blocks, native allocator, native direct, managed, runtime and driver), each with
the part its owners name and its residual. Device memory is named by owner
family (`GpuObjectName.MemoryFamily`: the creator's owner without its `$`
instance, then the part), counted at placement by the ledger
(`GpuDeviceMemoryWork.CountPlaced`, or `CountAllocated` for a dedicated
allocation), so `host.memory`'s `family` lines name who holds a segment and who
churns it (allocated against released), and a segment's `residual` is the room
inside shared blocks. A creating member's `GpuObjectName` is therefore what its
memory is attributed to: a default name lands in the `unnamed` family. Read full
GPU node counters when per-node ownership matters: summary submission counters
omit the node's owned-byte gauge.

Keep driver residency/budget observations separate from resource allocations.
[DXGI reports process usage and an OS budget](https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_4/ns-dxgi1_4-dxgi_query_video_memory_info),
while [Vulkan's memory-budget extension](https://docs.vulkan.org/refpages/latest/refpages/source/VK_EXT_memory_budget.html)
reports estimated process heap usage and a changing budget. Neither is an owner
census or a portable conversion from process-private bytes to physical pages.
Correlate a held normal-play window with retained owners and these driver/host
observations; a replay observer's memory does not qualify the player's budget.

## Measure transfer windows

`world.counters gpu transfers --json` reads `GpuTransferTotals` from the existing
work ledgers. Unlike `summary`, these are monotonic counts at submission/discard
checkpoints, not one completed submission. The currently open record is excluded
until its checkpoint. Host writes count CPU payload bytes; buffer-copy bytes
include upload, readback and device-local carry copies once each. Image copies
have operations but no inferred bytes. None is an allocation or physical bus count.

Use submitted and completed deltas separately: accepted work between endpoints is
not necessarily the work whose completion became known there. Completion prefixes
belong to one concrete ordered queue; another node's fence proves nothing about
this ledger. `GpuWorkCounting.Wrap` binds that queue. The prefix survives bounded
sample reuse and invalidation through the counting fence's exact captured prefix.

A report reads each source once and reuses the first observation for ledger aliases.
The `gpu-transfers` signal parser deduplicates domains; a pinned route refuses
unsupported sources, changing domains or decreasing counts instead of subtracting
retired/new owners as zero. This covers stable ledger populations; churn requires
retaining terminal owner observations before claiming a complete transfer window.
External image producers on another device remain outside the render ledger's
scope. The native World registry excludes those producers rather than inventing
zero transfer counts. JSON labels the scope `registered-render-device-ledgers`:
complete coverage means those reported domains only, not every GPU operation the
host performs. Win32 capture-feed conversion/readback work is outside this scope.
The ordering premise agrees with [Direct3D queue completion timelines](https://learn.microsoft.com/en-us/windows/win32/direct3d12/user-mode-heap-synchronization)
and [Vulkan fence signal scope](https://docs.vulkan.org/spec/latest/chapters/synchronization.html#synchronization-fences-signaling);
submission order alone does not establish cross-queue completion.

## Read a kernel's registers and occupancy

The SPIR-V and DXIL the build writes beside each `*.hlsl` carry no register
count: the driver compiles them to the GPU's own instructions and allocates
registers there ([KHR-PEP], [MS-DXIL]). `spirv-dis <kernel>.spv` and
`dxc -dumpbin <kernel>.dxil` (both ship with the Vulkan SDK) show the
intermediate code only, though an `alloca` in the DXIL is a dynamically indexed
local array, which NVIDIA places in local memory (the local-array rule below):
count them over every kernel after a shader change. Read the driver's numbers
one of these ways. A reading on a device is a GPU leg under `puck lease gpu`,
windowed, after `world.wait bakes` and `[sdf.mesh-gi] done`; that leg is the
lead's, so a lane asks for it as a verification request. The offline RADV
route below opens no GPU.

**Specialized programs, live.** `world.shaders.status` prints one
`[world.shaders.kernel: ...]` line per specialized kernel of each program:
`registers`, `waves` (RADV's own occupancy figure; NVIDIA reports none, so read
its occupancy off `registers`), `spilled`, `private` (scratch or local bytes a
thread), `shared` and `subgroup`, from `IGpuComputePipeline.Statistics`. Every
Vulkan compute pipeline keeps its statistics on a device with
`VK_KHR_pipeline_executable_properties`; Direct3D 12 prints `statistics=none`.
A program whose kernel sits one occupancy step above its siblings reads at a
glance, with no capture and no specialize run.

**Kernel trees, headless.** `puck kernel-statistics [--directory <passes>]
[--kernel <stem>]` prints the same figures a kernel on standard output, and the
driver's every statistic on standard error. For one program's specialized
kernels, `puck shaders specialize <world> --target spirv --compile --tree
<Sdf tree> --output <dir>` then `kernel-statistics --directory <dir>/<program>`
(`--tree` reads a source tree; without it the deployed one).

**RADV offline, no GPU.** On Linux, Mesa's no-op DRM shim lets RADV and ACO
compile pipelines for a named AMD chip with no GPU opened, so the reading needs
no lease and a lane takes it itself: `LD_PRELOAD=/usr/lib/libamdgpu_noop_drm_shim.so
AMDGPU_GPU_ID=navi33 VK_ICD_FILENAMES=/usr/share/vulkan/icd.d/radeon_icd.x86_64.json
dotnet <cli>/Puck.Cli.dll kernel-statistics --directory <passes> --kernel <stem>`
(the shim ships with Mesa builds that enable drm-shim; `AMDGPU_GPU_ID` names the
chip). It gives the device's own figures (the Steam Machine's Navi 33 read the
same as on hardware) and takes no timing. `--directory` reads a folder of
`*.comp.spv`, so a kernel compiled by hand with the build's DXC options
(`ShaderCompiler.Identity.cs`) measures in seconds. Adding `RADV_DEBUG=nocache,shaders`
writes the NIR and ACO IR to standard error; a backward liveness pass over the
ACO IR at the `Pre-Sched VGPRs` peak lists every value held through it. What it
showed about the bake kernels' loops, each measured:

- A read-only buffer load inside a loop is hoisted or merged with an earlier
  load of the same address, so re-reading it after a walk holds it through the
  walk all the same. A value meant to be read back goes to workgroup memory.
- A workgroup-memory value read before a walk is forwarded to its reads after
  the walk unless a fence (`GroupMemoryBarrier()`) lies between them.
- A per-lane condition held through a walk costs two SGPRs on wave64, and a
  comparison computed before the walk is reused after it: a value needed on
  both sides (a tap's direction) is recomputed after the walk by a different
  expression (`sdfBakeTapTimes`) rather than compared again.
- A buffer descriptor whose first use dominates the loop stays live through it;
  a buffer read back inside the loop did the same.

**In process, every pipeline (Vulkan).** A World whose device names its objects
(`--capture-tool renderdoc` or `--debug-layers`) writes each compute pipeline's
driver statistics as one `[pipeline-statistics] <pipeline name> (...)` line on
stderr (`VulkanPipelineStatistics`): `Register Count`, `Local Memory Size` (NVIDIA sets
bit 36; the low 32 bits are the bytes) and `Shared Memory Size`, which on NVIDIA
includes private arrays the compiler moved into shared memory (the resolve's
25-float luma window shows as 6400 bytes a 64-thread group). Every
`world.shaders.reload` that builds a new pipeline prints its line, so a register
change reads in seconds: reload the edited tree, read the line, then reload an
older tree (a `git archive` of the base revision's `Sdf` and `Shared` shader
directories) to compare in the same World. A pipeline the runtime already holds
under the same key prints nothing again. Keep such trees outside `src/`: the
shader generator refuses any `*.interface.hlsli` no engine package owns, so a
copy under `src/` fails the next World build, and a copy under
`Puck.SdfVm/Assets/Shaders` would also enter the build's kernel glob. A copy
outside any checkout or deployment finds `Shared/*.hlsli` in the running
World's own `Assets/Shaders` (`ShaderIncludeDirectories`); a compile error
keeps the kernels installed before the reload.

**PIX counters (Direct3D 12).** `gpu.capture` a PIX capture, then
`pixtool open-capture <capture> save-event-list <csv> --counters=<name>` under
`puck lease gpu --kind Step` (each counter its own `--counters`, no spaces in a
pattern: `--counters=Compute*Register*`). Each pass row (`world/sdf.world$views`)
then carries `lts__throughput.avg.pct_of_peak_sustained_elapsed` and
`lts__t_bytes.sum` (L2), `dram__bytes_read.sum` and `dram__bytes_write.sum`,
`l1tex__t_sectors_pipe_lsu_mem_local_op_ld.sum` and `_st.sum` (local memory),
`sm__warps_active_shader_cs.avg.pct_of_peak_sustained_elapsed` (achieved
occupancy), `Compute Register Allocation(%)` and `sm__inst_executed.sum`. A
large world's capture runs to gigabytes and its replay can hold several times
that in memory for many minutes, so collect one capture's counters at a time.

**Nsight Graphics GPU Trace (Direct3D 12 and Vulkan).** Its Shader Profiler
supports both APIs ([NV-SHPROF]). Launch the World under the dotnet host, never
`Puck.World.exe` ([kernels](kernels.md#captures-faults-and-validation)). Leave
out `--platform`: Qt reads it as its own platform-plugin switch and `ngfx` stops
with "no Qt platform plugin could be initialized". Run under Git Bash with
`MSYS_NO_PATHCONV=1`, or an absolute path in `--args` is rewritten. The traced
World did not attach (the launcher kept "Searching for attachable processes")
on Nsight Graphics 2026.2 with the Direct3D 12 backend:

```text
<Nsight install>/host/windows-desktop-nomad-x64/ngfx.exe
  --activity "GPU Trace Profiler"
  --exe "C:/Program Files/dotnet/dotnet.exe" --dir <worktree>
  --args "src/Puck.World/bin/Release/net11.0/Puck.World.dll --world worlds/debug/gallery-root.puck --devices none --backend directx"
  --start-after-hotkey --limit-to-frames 3 --set-gpu-clocks base
  --architecture Ada --metric-set-name "Throughput Metrics" --real-time-shader-profiler
  --auto-export --output-dir <worktree>/.claude/scratch/<lane>-gputrace
```

Every flag above is listed by `ngfx --help-all`; `--architecture` names the
GPU's generation (`Ada` for an RTX 40-series card, with its metric sets listed
there) and `--auto-export` exports the metrics data after the trace. Which
metric set carries the real-time shader profiler (the UI marks compatible sets
with a flame), whether the export holds the Shader Pipelines table, and whether
the report writes without the UI open vary by Nsight version; open the capture
in `ngfx-ui` when the table is missing. Press F11 once the bake and GI have
settled. In the report:

- **Shader Pipelines table:** `# Reg` is registers per thread and `# Warp` the
  maximum theoretical warp occupancy, its tooltip naming the limiting resource
  ([NV-SHPROF]).
- **Timeline:** the `SM Warp Occupancy` row; the expert system's `Warp Launch
  Stalled by CS Register Count` (or `PS`) names a register-limited pass.
- Lock clocks (`--set-gpu-clocks base`) and record them: a GPU under Remote
  Desktop holds idle clocks that differ by backend
  ([hazards](../../../../docs/development/contributing.md#hardware-and-toolchain-cautions)).

**PIX (Direct3D 12).** Boot with `--capture-tool pix`, `gpu.capture <path>.wpix 1`,
then inspect the installed `pixtool --help save-event-list` and list available
counters with `pixtool open-capture <path>.wpix list-counters`.
`ComputeRegisterAllocation` is a percentage, not registers per thread. Register
launch stalls and warp activity help select an investigation; they do not alone
prove the pass is register-bound. Expanded indirect events are GPU commands, not
CPU recording calls: Puck already issues one counted indirect call per phase.
Large forest captures
can exhaust PIX analysis memory when exporting every hardware counter. Export
selected families instead: `--counters=*Duration* --counters=*Invocations` for timing
and work, then narrow NVIDIA patterns such as `--counters=Compute*Register*`.
Whitespace-free wildcard patterns also avoid the tool's argument parsing
failure on counter names containing spaces. A programmatic capture can contain
valid API events and named objects without a gold screenshot; inspect a presented
World frame separately. PIX analysis needs Windows developer mode
([Direct3D 12 captures](../../../../docs/rendering/directx.md#gpu-captures)).

Keep mesh settlement, lighting convergence and normal-motion timing distinct.
Lockstep can wait synchronously for GI; a run with changing lighting can wait
repeatedly for multi-second relights instead of draining to a lasting idle
state. Return to normal presentation for frame windows, inspect actual GI work,
and sample the moving interval itself. Controlled route measurements pin the clock
with startup `--lockstep` and retain ordinary asynchronous lighting using
`--budgeted-lighting`; `SdfFrame.ConvergesLighting` owns GI draining independently.
That preserves quality settings and budgets, not identical per-tick lighting
freshness or pixels. The observer must establish semantic input equivalence,
and GPU/lighting work stays a measured result. A trace started after walking can miss a
transient slowdown that has already recovered. Record the route's exact ticks
and input beside query, contact, pose and transfer counts. Region staging uses a
compute copy, so `gpu.copies.buffer-bytes` alone misses it: include
`gpu.uploads.host-visible` on the residency upload node (`sdf:world` for the root)
as well as its render node. That upload count includes staging headers, not only
payload. Exact packed-word changes are a separate CPU-work metric; bounded run
coarsening may upload unchanged words too.

**PresentMon (frame pacing, both backends).** Frame pacing is what the display
shows, which `host.frames` does not measure: present-to-present intervals and
their percentiles. Install the console build with `winget install --id
Intel.PresentMon.Console --exact` (no elevation needed); it lands on the PATH
as `presentmon`. Capture a running World with `presentmon --process_id <pid>
--timed 20 --terminate_after_timed --output_file <csv> --no_console_stats
--stop_existing_session --no_track_gpu --no_track_display`. The capture reads
ETW. Without elevation (it needs administrator rights or Performance Log Users
membership), GPU and display tracking fail silently and leave the CSV empty, so
pass the two `--no_track_*` flags. The capture then gives present-to-present
only. That is a weak proxy on Direct3D 12: it is bimodal, because each present
lands at the end of an iteration's work and alternates
with tick and non-tick frames. The time a frame reaches the display needs an
elevated capture.

**RenderDoc (Vulkan).** From a build that carries SPIR-V (a solution build, or
`-p:PuckShaderSpirvEnabled=true`; [kernels](kernels.md#building)), boot with
`--capture-tool renderdoc --backend vulkan`,
`gpu.capture`, open the `.rdc` in `qrenderdoc`, and read the pipeline's
executable statistics: registers and "Local Memory Size" (printed with bit 36
set; the low 32 bits are the bytes). This reading finds a kernel whose
dynamically indexed arrays live in local memory (the local-array rule below).

**Turn registers into occupancy.** An Ada SM holds 64K 32-bit registers and at
most 48 warps of 32 threads ([NV-ADA], [NV-CCAP]). Registers are handed out per
warp in units of 256 (8 a thread, [NV-CCAP]), and the SM's four schedulers each
own a 16,384-register slice and an equal share of the warps, so the resident
warps are a step function of the register count, not 65,536 ÷ (32 × registers):

```text
warps ≤ min(48, 4 × ⌊16,384 ÷ roundUp(32 × registers, 256)⌋)
```

| Registers a thread | Warps | Occupancy |
|---|---|---|
| ≤ 40 | 48 | 100 % |
| 41 to 48 | 40 | 83 % |
| 49 to 56 | 36 | 75 % |
| 57 to 64 | 32 | 67 % |
| 65 to 72 | 28 | 58 % |
| 73 to 80 | 24 | 50 % |
| 81 to 96 | 20 | 42 % |
| 97 to 128 | 16 | 33 % |
| 129 to 168 | 12 | 25 % |
| 169 to 255 | 8 | 17 % |

**Group memory caps resident groups too.** An Ada SM gives group memory at
most 100 KB, reserves 1 KB of it for each resident group and holds at most 24
groups ([NV-ADA], [NV-CCAP]), so a 64-thread kernel keeps
`min(24, ⌊102,400 ÷ (bytes + 1,024)⌋)` groups, two warps each, whatever its
registers allow; Turing gives 64 KB and at most 16 groups. Read a kernel's
group memory from its DXIL (`dxc -Fc`, every `addrspace(3) global`): the views
filter kernel held 16,556 bytes, five groups (10 warps) against the 36 its 54
registers allow, until its phases shared one array
([`sdf-views-tile.hlsli`](../../../../src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-views-tile.hlsli)),
5,036 bytes and 16 groups. The driver picks the SM's split between group
memory and L1 for each kernel, so a kernel holding less also leaves more L1.

Cutting registers helps only when the count crosses a row's lower edge: 140 and
168 both leave 12 warps, and 108 and 128 both leave 16. A block size that does
not divide the warps rounds them down further. The table is derived from the
unit and the split, so confirm a kernel against GPU Trace's `# Warp`. A kernel
at 168 registers allows 12 warps (25 %); GPU Trace's `SM Warp Occupancy` row is
the achieved occupancy, which falls at or under that limit.

## A wave pays for every lane's path

A pixel kernel's time follows the instructions its waves run, and a wave runs a path when any of its lanes takes it.
Count the work a change removes by lane and by wave before reading a clock.

- **Measured here.** The views pass visited 15.9 lights a pixel in the hall where 4.7 could add anything; leaving the
  rest out of each tile's mask cut the pass by a quarter to a third there, and a visit cost the same in every reading
  (`sdfViewsTileLights`). A coarser shading rate that left three lanes in four of most tiles unshaded did not move the
  pass at all: each 8×8 group still ran both its waves wherever one cell of it shaded at full rate, and one of two
  where none did ([rendering plan](../../../../docs/plans/rendering.md#gpu-submission-and-routed-worlds)).
- **Compact before you skip.** Skipping lanes saves only when the lanes left fill whole waves: a list of the samples
  to shade, a sample a lane, is the form that turns fewer samples into less time.

## Registers set occupancy; occupancy is not speed

A kernel's peak live state sets its registers, and its registers cap how many
waves an SM keeps resident to hide memory latency. More waves help only while
the kernel waits on memory.

- **Measured here.** The pixel passes were register-limited.
  Reducing live state in the views kernel (the paints draw on the albedo before
  the rest of the material goes live, `sdfMaterialPaints`) cut its registers and
  its time on both backends. The resolve summing each tap as it reads it
  (`PuckReconstructionSum`) cut registers and got faster on Direct3D 12 but
  slower on Vulkan, whose kernel then kept fewer loads in flight
  ([rendering plan](../../../../docs/plans/rendering.md#gpu-submission-and-routed-worlds)).
- **Shorten live ranges, not instruction counts.** Load a value where it is
  used, finish one stage's state before the next loads, and keep the one
  `mapCore` call site ([contracts](contracts.md#editing-kernels)): each copy adds its
  whole live state.
- **Judge by time at locked clocks beside the register count,** never the
  count alone.

Sources: occupancy limited by registers, and higher occupancy improving speed
only while it hides latency ([NV-BP], [AMD-OCC]); AMD adds that more waves can
also thrash the caches ([AMD-OCC]).

## Local memory: index arrays by constants

A dynamically indexed local array can live in per-thread local memory, which is
device memory behind the caches, as register spills are ([NV-BP], [AMD-OCC]).
[Editing kernels](contracts.md#editing-kernels) owns the rule; read "Local Memory
Size" to confirm it. On Vulkan, RenderDoc's executable statistics showed local
memory in the views kernel (the material's paint stops and weathering stages,
the volume ramp) and the sky kernel (its upper-run summaries and the star
spectrum table) until every such loop unrolled to a constant index, then none.
Read local memory on each backend separately. A runtime index into a vector,
a constant-buffer one included (`passGroup.occluderMask[i >> 5]`, a float4 of
slot visibilities), makes DXC copy the vector into a local array on every
evaluation: inside the views light walk that was PIX's 21 million local-memory
sectors a frame. Pick the component with `puckComponent`
([`Shared/component.hlsli`](../../../../src/Puck.Shaders/Assets/Shaders/Shared/component.hlsli)),
which shared and SDF kernels alike include.

The SPIR-V path needs this even where the DXIL path does not. DXC's SPIR-V
front end leaves an `[unroll]` loop rolled when its body holds another loop, a
`continue` or an early `return`, so a vector or array its counter indexes
becomes a Function-storage variable, which NVIDIA's Vulkan driver places in the
group's shared memory (`Shared Memory Size`), while the DXIL of the same loop
unrolls and holds none. The traced lights' four-slot blend
(`sdfViewsLightVisibility`) indexed its slot vectors so: seven inlined copies
were most of the binned views kernels' 16,688 bytes of shared memory and the
specialized glass kernel's 25,520. `puck shaders function-memory` compiles every
SDF kernel, and a world's specialized kernels with `--world`, to SPIR-V and
counts these variables, failing on any outside the kernels it allows
([the verb](../../../../docs/reference/cli.md#puck-shadersshader-compilation)).
Rewrite a site with `puckComponent`, or without the branch that kept the loop
rolled.

**Shared memory past the declared is the driver's spill.** With no
Function-storage variable left, NVIDIA's Vulkan `Shared Memory Size` still
exceeds the group memory a kernel declares (every `addrspace(3) global` in its
DXIL) wherever the driver capped its registers: the binned plain views kernel
read 128 registers and 8,480 bytes against 20 declared, 33 words a thread; the
plain unsplit views 128 and 10,432 against 5,028, 21 words; glass 255 and 25,440
against 1,604; glass reflections, at 138 registers, nothing past its 20. The
cure there is less live state, never the source's arrays. A live-value count of
the DXIL (`dxc -Zi -Fc`, the scalar values live at once, leaving out predicates
and the values every lane shares) tracked registers plus spilled words within
about a tenth for the views kernels and locates the peak by source line.

## Keep one copy of each heavy call

HLSL inlines every call, so a heavy function called at N sites, or inside an
unrolled loop, is N copies of its code in the kernel. The driver's `Binary
Size` on the `[pipeline-statistics]` line (Vulkan) is the native kernel; `dxc
-dumpbin` of the DXIL and a count of its instruction lines reads the same
growth without a GPU, in seconds, and is the instrument for this rule.

- **Measured here.** The resolve's tile read (`sdfResolveSampleAt`) carried a
  fallback that loaded a sample and evaluated its atmosphere, and the feature
  test called it for every neighbour of every tap: 89,000 DXIL instruction
  lines and a 641 KB native kernel. Proving the tile holds every sample a group
  reads (the render grid is never larger than the output) and reading the tile
  alone took it to 15,000 lines and 188 KB, with each sample's feature computed
  once into the tile. The views kernels carried the irradiance gather
  (`sdfMeshProbesAt`) for the pixels the probe lookup's representative could
  not serve, half their code; it now runs in the probe lookup
  ([contracts](contracts.md#which-dispatch-owns-the-code)).
- **Static size is not the cost by itself.** Compiling the views gather behind a
  branch no pixel takes kept views' size and registers and cost little; the
  gathers it executed, a quarter of foliage pixels with each warp holding one
  paying a whole gather, were the cost. Read size to find the copies; judge the
  change by the work that runs.
- **Fewer copies can cost more registers.** Folding `mapCore`'s rigid-plan leaf
  loop into the instruction loop, so one `evaluateShape` served both, cut the
  gradient bake kernel's SPIR-V by a quarter and raised RADV's `Pre-Sched VGPRs`
  from 500 to 638: two loops run one after the other keep their live sets apart,
  and a branch inside one loop does not. Read the register line before landing
  a merge.
- **Read register demand at both DXC SPIR-V levels.** The build's
  `PuckSpirvOptimization` property sets the level (`-O0` by default, on
  measurement): build with `-p:PuckSpirvOptimization=3` and run
  `puck kernel-statistics` on each build's deployed kernels to compare. DXC's
  `-O3` raises some kernels' demand: on RADV it takes the two bake kernels from
  168 VGPRs to 256. On RADV, `Pre-Sched VGPRs` above 256 is the demand ACO must spill;
  a reading of the code by ablation (stubbing a path, reloading, reading the
  line) finds where it comes from.

## Keep a wave on one path

A wave runs both sides of a branch its lanes disagree on, with the inactive
lanes masked. Control flow that ends at a barrier must be reached by every lane.

- **Done right.** The views edge search and filter run on every lane of the
  group, a lane past the render extent included, because each holds the group's
  barriers (`sdfViewsSearchEdges` and `sdfViewsFilter` in [`sdf-views-filter.hlsli`](../../../../src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-views-filter.hlsli)).
  The bake maps adjacent threads to adjacent lattice samples
  (the lattice search in [`sdf-mesh-bake-stage.hlsli`](../../../../src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-mesh-bake-stage.hlsli)),
  so a wave's instance masks and `mapCore` walks agree where the field is
  coherent.
- **One walk in `mapCore`** ([contracts](contracts.md#editing-kernels)): a second
  walk behind a uniform flag cost every bake group the whole program on Turing
  under Direct3D 12.

Sources: SIMT execution of divergent paths and masked lanes ([NV-CUDA-SIMT],
[AMD-RDNA]); a workgroup barrier in control flow that is not uniform across the
group is undefined ([KHR-SPIRV], `OpControlBarrier`; [NV-CUDA-SIMT],
`__syncthreads`).

## Coalesce memory access

Adjacent lanes reading adjacent words make one wide transaction; a stride
splits it.

- **Done right.** The region copy walks its words grid-stride: thread `i`
  copies word `i`, then `i` plus the dispatch's threads
  (the copy loop in [`region-copy.comp.hlsl`](../../../../src/Puck.Shaders/Assets/Shaders/Residency/region-copy.comp.hlsl)).
- **Measured here.** The resolve's history surface and stationary window
  (`SdfWorldPackage.HistorySurfaceWords` and `HistoryWindowWords` an output
  pixel) lie in planes (`sdfHistoryWord` in
  [`sdf-history-surface.hlsli`](../../../../src/Puck.SdfVm/Assets/Shaders/Sdf/frame/sdf-history-surface.hlsli)).
  With each pixel's words adjacent, every lane of every load and store touched
  its own sector: PIX read the resolve at 92 % of L2 throughput, 2.7 GB of L2
  traffic a 1280×900 frame against 0.5 GB of DRAM. A store moves a whole sector
  to L2 for its four bytes, so strided stores cost most.
- **Unmeasured.** The visibility record is 32 bytes a pixel, field after field
  ([`frame/sdf-visibility.hlsli`](../../../../src/Puck.SdfVm/Assets/Shaders/Sdf/frame/sdf-visibility.hlsli)),
  so one word's load across a wave strides 32 bytes. Its typed load and store
  functions own the layout, so a per-field layout is one module's change; read
  GPU Trace's L1TEX throughput for the surface and views passes before making it.

Sources: [NV-BP] (coalesced access to global memory) and [AMD-RDNA] (writes in
coalesced 256-byte blocks a wave).

## Lay groupshared out by bank

Groupshared memory is banked in 4-byte words; lanes of one access that hit
different words of one bank serialize.

- **Done right.** The views filter's window stores each field in its own
  region of the tile's group memory (positions, normals, then K and tint pairs,
  `SDF_VIEWS_FILTER_NORMAL_BASE` and `SDF_VIEWS_FILTER_SHADOW_BASE` in
  [`sdf-views-tile.hlsli`](../../../../src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-views-tile.hlsli)),
  so no region is a struct of fields a lane reads one of, and a four-word entry
  reads a quarter-warp at a time, one window row of eight consecutive entries.
- **Not conflict-free.** The window is 11 entries wide and an 8×8 group's warp
  is eight lanes by four rows, so the K and tint pair a tap reads at
  `2 * ((lane.y + y) * 11 + lane.x + x)` puts rows 0 and 1 of a half-warp on
  banks 0 to 5 together: a 2-way conflict on 16 pair reads a pixel. Unmeasured.
- **Wrong today.** The sky environment reduction stores `[28][64]` floats and
  then has each of 28 lanes read its row at the same column
  (`sdfSkyReduce` in [`sdf-sky-environment-reduce.comp.hlsl`](../../../../src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-sky-environment-reduce.comp.hlsl)):
  a 64-word stride puts every lane on one bank, a 28-way conflict on each of 64
  reads. Pad the row to 65 words. It runs one group only when the environment
  refreshes, so the cost is small.

Sources: [NV-BP] (32 banks of successive 4-byte words; padding) and
[AMD-LDS] (32 or 64 banks by architecture; padding or XOR swizzles); they
differ on bank count, and a padded stride of 65 avoids conflicts with either.

## Reduce across a wave before an atomic

A wave intrinsic sums lanes in registers; one lane then does the atomic.

- **Done right.** A compute kernel's `puckCountWork` and `puckCountShapes` sum with
  `WaveActiveSum`, reduce the waves in groupshared memory and write one global atomic a thread group
  (`puckAddGroupWork` in [`ShaderWorkCounters.AppendHlsl`](../../../../src/Puck.Shaders.Model/Interface/ShaderWorkCounters.cs));
  every thread of the group reaches the call, so a kernel never returns before it. A pass the node records
  with `GpuKernelCounters.DisabledRow` (no reading demands the counts) branches out of every counting function
  before any wave, groupshared or atomic work.
- **A wave reduction is not free either, and it holds state live.** Each one is work on every lane. Reducing the views
  light tiles' depths, box corners and kept lights across the wave (`sdfViewsTileLights`) measured a few percent of the
  filter pass under the per-lane atomics and raised the unsplit plain views kernel from 128 to 168 registers on Vulkan,
  and five more barriers in that kernel measured nothing: a tile stage's cost is the lanes' own work, wherever the stage
  runs, so the tiles keep their atomics. The filter kernel holds 54 registers with the tile stage in either form, 40
  without it.
- Wave size is the device's (32 on NVIDIA, 32 or 64 on AMD), so never size data
  by it. A float reduction's order differs by wave size; counts are integers,
  and the sky reduction sums in a fixed order so its coefficients repeat on one
  device.

Sources: [HLSL-WAVE] and [KHR-SUBGROUP] (lane count is the implementation's).

## Pack in half, compute in float unless measured

Puck packs halves for storage (the visibility record's curvature and AO, the
history surface, the probes' depth) and computes in `float`; `-enable-16bit-types`
is on ([`ShaderCompiler.StepsOf`](../../../../src/Puck.Shaders.Model/Compiler/ShaderCompiler.Identity.cs))
and no kernel declares a 16-bit arithmetic type.

- Packing is lossy at the edges: a coverage just under one rounds to 0.9995 in
  half and invents background on an opaque surface, so the resolve bounds a
  constant component before packing ([contracts](contracts.md#which-dispatch-owns-the-code)).
- 16-bit arithmetic in a register-limited pass (views, resolve) is a candidate
  to measure, not a rule.

Sources: AMD documents double-rate packed FP16 and fewer VGPRs on its GPUs
([AMD-RDNA]); the HLSL 16-bit types are opt-in and replace min-precision
([HLSL-16BIT]). Neither measures Puck's kernels, so read GPU Trace's registers
and time before and after any 16-bit arithmetic change.

## Size dispatches inside the limits

A dispatch's group count is capped per dimension, and a group's thread count
should fill whole waves.

- **Measured here.** The region copy once dispatched more groups than the
  device allows in total to stage the mesh region, and GPU-based validation
  refused it. It now caps rows at 64 and has each thread copy several words (`GpuRegion.CopyGroups`,
  [`GpuRegion`](../../../../src/Puck.Abstractions/Gpu/Residency/GpuRegion.cs)).
- The SDF compute kernels' groups are 64 threads (8×8 for the pixel passes,
  `SDF_VISIBILITY_GROUP_EDGE`), a whole number of waves on both vendors.
- The bake dispatches at most `SdfWorldPackage.MeshBakeMaxSamples` samples in
  a job. The [background allowance](../../../../docs/rendering/sdf/handbook/frame-rendering.md#what-each-pass-costs)
  can cut it further according to the selected field's price.

Sources: [MS-DISPATCH] (65,535 groups a dimension) and [VK-LIMITS]
(`maxComputeWorkGroupCount`, per device); [AMD-RDNA] (group sizes a multiple of
64).

## Keep the CPU and GPU from waiting on each other

A frame path waits for the one frame slot it reuses, never for the device to
go idle; it reads results a few frames late and binds what it allocated in
large blocks.

- **Wait for a slot, not the device.** The Direct3D 12 compositor waits on the
  fence of the back buffer it is about to reuse
  ([`DirectXSurfaceCompositor.WaitForFrameSlot`](../../../../src/Puck.DirectX.Presentation/DirectXSurfaceCompositor.cs));
  `WaitIdle` stays for a resize, a reload's install, a capture's readback and
  device loss.
- **Read back late.** The kernel counters arrive a few frames after their frame
  ([contracts](contracts.md#performance-and-cost)), and the background GPU work
  polls each slot's fence at the top of each frame and after each upload and
  never waits on one ([mesh bake](mesh-bake.md#the-library-and-the-store)).
- **Bind read-only where a pass only reads,** or Direct3D 12 keeps the buffer in
  `UNORDERED_ACCESS` and transitions before every reader
  ([kernels](kernels.md#buffer-hazards)).
- **Allocate in blocks.** Both backends bind resources at offsets of 64 MiB
  blocks (`VulkanMemoryArena`, `DirectXHeapArena`, one `GpuMemoryPool` policy), which cut the native
  allocations of a boot by an order of magnitude on both backends.
  While every Vulkan resource was its own allocation, a crossing's submissions
  could block for tens of milliseconds inside `vkQueueSubmit`; the rendering
  plan attributes that to residency paid on first reference.
- **Write descriptors only when they change.** Skipping writes a set already
  holds cut a world's per-frame descriptor writes on Vulkan by an order
  of magnitude.
- **Record only what changed.** Session and window views whose residencies
  move with the tick record on tick frames only, so `RenderFrame` is several
  times cheaper between ticks.
- **Keep rated work off the step's frame.** A `world.rates` floor updates early
  on a frame that runs no simulation step when the next one runs a step
  (`PresentationRate.Holds`, `FrameContext.StepsNext`), so rated bodies, views,
  screens and the far cascade land between ticks; a body no camera, shadow
  cascade or reader of its parts may show holds (`SdfUpdateRateTiers.HeldHertz`).
  Holding what nothing shows is look-neutral and applies everywhere. A lower
  rate for what is visible is the author's to allow (the owner's ruling):
  distant scenery may animate at a reduced tier only where its creation opts
  in (`behavior.reducedRateAtDistance`, which a package's template can expose),
  and the engine default is full rate for anything visible. An opted-in
  placement's tiers are sized for its measured part speed
  (`WorldCreationInstances.MeasurePartSpeed`, one `SdfUpdateRateTiers.BodyHertz`
  for bodies and placements), so slow wind reduces nearer than a body would.
  The items that take a tier together spread over its period: every other
  body, view and screen takes half the period as a lead (`PresentationPhases`),
  and `world.rates`' `burst` reads the most rated views and screens one frame
  updated.
  New rated work decides through the same floor rather than a schedule of its
  own, takes its phase from a `PresentationPhases` of its own, reads the frame's flags before it runs (the stamp pool takes them in
  `PresentAt`), and a new reader of a body's parts goes through the pool's part
  accessors, which record it (`NotePoseRead`).

Sources: minimal fences and no fence where a barrier serves ([NV-SYNC]); heaps
sub-allocated and residency managed per heap ([AMD-RDNA], [MS-RESIDENCY]).
They disagree on two points. NVIDIA prefers committed resources for
uncompressed resources on Direct3D 12 ([NV-MEM]) where AMD sub-allocates
everything; Puck keeps render targets and depth committed and places the rest.
NVIDIA aims for 5 to 10 `ExecuteCommandLists` a frame ([NV-CMD]) where AMD
batches into one submission ([AMD-RDNA]); `world.counters gpu.queue` counts
Puck's per frame (below).

## Count queue work and record jobs

`world.counters gpu.queue` (`GpuQueueWork`) counts every native execute, list,
signal and present the process makes, on both backends and every device. Each
execute is counted under who caused it (`graph`, `bake`, `probe`, `upload`,
`transfer`, `readback`, `present`, `drain`) and why it reached the queue then
(`unbatched`, `batch-end`, `door`, `fence-wait`, `external-wait`, `drain`,
`empty-fence`, `own-signal`); lists count under the category they were deferred with. Divide
two readings' deltas by the `frames` delta (presents). `unattributed` nonzero
past boot means a submitter that names no category: give it a
`GpuQueueWork.Attribute` scope rather than reading it as a category of work. A
Vulkan fence or timeline signal rides its `vkQueueSubmit`, so Vulkan's
`signals` are carried completions, not separate calls.

- **One frame should be about three executes plus its background jobs:** the
  residency upload's `own-signal`, the graph batch's `batch-end` and the
  presenter's own. Background `bake` and `probe` jobs pumped between frames
  submit unbatched. A fenced submission whose category answers from its own
  signal (`GpuQueueWork.OwnsSignal`: background jobs and uploads) takes one
  hand-over with whatever of the same kind follows it, counted as `own-signal`:
  the first frame submission deferred behind it hands the run to the queue
  (`GpuSubmissionBatch.Admit`), so the upload and jobs start while the frame
  records and their fences answer from that hand-over's signal rather than the
  frame's last. The upload needs it most: the next upload waits on its fence
  before rewriting a ring slot, and a fence answered from the frame's last
  signal would hold the frame thread until the GPU finished the frame it had
  just been handed, so the CPU and GPU would take turns instead of overlapping
  (read it as `host.frames`' `produce-fence`). `jobs` counts the jobs' fences batches handed over and
  `jobs.late` those still answered behind frame work, which reads zero.
  `external-wait` is the cost to watch: on Direct3D 12 an outstanding external
  wait must split the batch, since `ID3D12CommandQueue::Wait` holds everything
  after it on the queue, so every sampling node would split the frame. The
  submitters drop a wait whose fence already reached its value
  (`GpuExternalWait.IsReached`), and `waits` / `waits-reached` count both.
  An export's completion signal reads the queue door, which would split the
  batch, so the runtime completes exports after `FlushBatch`
  (`RenderGraphRuntime.SettleHandOvers`): `transfer.door` stays zero, and the
  reader's wait ends when the whole batch has run rather than after the exporting
  node's lists. Each export is published only when its own copy's submission
  reached the queue (`IGpuSubmissionFence.ReachedQueue`), never on the flush's
  result: the batch may go over in several hand-overs, and any one can fail.
- **`world.counters render.record`**'s `passes.recorded`, `passes.stood` and
  `passes.skipped` count what each frame's passes did, so their change over a
  window is how much of the graph the cadence left standing; counts, not times.
- **`world.counters render.record`** (`RenderRecordWork`) gives the host time of
  render nodes' record jobs per phase: preparation, recording and commit, the
  serial record sum, and `longest-microseconds`, each frame's longest single
  recording. Divided by `frames`, the longest is the critical path a frame keeps
  with its jobs recorded side by side, which the waves do
  ([runtime contracts](runtime-contracts.md#1-image-lifetime-is-leased-per-image-and-per-reader));
  `waves`, `partitions`, `jobs.worker` and `passes.worker` say how a frame's jobs
  spread over the pool, and `lists` the command lists they submitted. A group of
  jobs sharing one residency records on one thread, so the heaviest residency's
  views are the floor concurrency leaves. The counter is process-wide: the instance behind
  the critical path is on `world.budget`'s live-frame rows and in `pipeline.inspect`,
  which carry each node's `record-jobs`, `last-` and `mean-` `prepare`, `record` and
  `commit` microseconds and its `longest-record-us`
  (`ShaderPipelineRenderNode.AppendRecordTimes`). `packages-microseconds` is the
  frame's package preparation before any job (the SDF residency's upload and
  pump). Most of it is usually the upload's host wait on the previous upload's
  fence: the CPU waiting for the GPU, which a thread-time trace shows under
  `GpuWorkCountingFence.Wait`. Read it as GPU-bound pacing, not host work.

## Puck's open cases

- **Register-limited pixel passes.** On Vulkan (RTX 4070) the plain views
  kernel, the binned specializations and the glass kernels run at 168 registers
  (12 of the SM's 48 warps) and the binned plain views kernel at 128 (16 warps),
  so a specialized set adds registers only over the binned plain kernel, and it is the light walk that adds them: with
  the walk compiled out (`SDF_VIEWS_OMIT_LIGHTS`) the specialized binned kernel compiles to 128; the interpreter's views, binned views
  and glass run at 255 (8 warps), the probe lookup at 128 and the views filter
  at 54 (40 before it decided each tile's lights), and the specialized and plain glass keep 96 and 16 bytes of local
  memory. The interpreter costs tens of times the specialized kernels where a
  large program covers the view ([author shaders](../../../../docs/plans/author-shaders.md#the-decision-matrix)).
  The interpreter's light phase, inlined in the light walk with its sixteen
  named `uint4` registers and the whole stamp, sets its count, and less live
  probe state does not lower it; keeping the interpreter out of the pixels
  that run no program, and specialization, does
  ([frame bar](../../../../docs/plans/open-items.md#other-frame-time-findings)).
  Resolve reads 168 and composite 96 on Vulkan; PIX on Direct3D 12 once read
  the interpreted views at 98 % register allocation with 16 % of the warps
  active, and no Direct3D 12 occupancy of the specialized or binned kernels has
  been read. `world.indirect off` still removes a third of views on Vulkan:
  that share is the gather's work.
- **The main mesh pass shades several fragments a pixel,** with no
  front-to-back order and no depth prepass ([rendering plan](../../../../docs/plans/rendering.md#gpu-submission-and-routed-worlds)).
- **Growing the program region waits for the device to go idle**
  ([hot reload](../../../../docs/plans/open-items.md#edit-to-running-hot-reload-and-boot)).
- **Tick-bound views record on tick frames,** beside the tick itself
  ([simulation tick](../../../../docs/plans/open-items.md#engine-job-system)).
- **The sky reduction and the views filter tile have bank conflicts.** The
  filter tile's conflict is 2-way ([frame time](../../../../docs/plans/open-items.md#engine-job-system)).
- **Bake register pressure.** `mapCore` switches between named parent fields,
  and `sdfBakeTap` selects each stencil direction. Read the driver's register,
  local and shared memory counts on the resulting pipeline
  ([field programs](../../../../docs/plans/field-programs.md#build-order)).
- **Function-storage variables on the SPIR-V path** remain only where
  `puck shaders function-memory` allows them: the probe gathers' cage arrays
  (the probe lookups, camera sample and relight, below) and the ray-query
  kernels' query objects.
- **The views and glass kernels spill on Vulkan.** Their shared memory past the
  declared ([local memory](#local-memory-index-arrays-by-constants)) is register
  spill, so their live state, not their arrays, is what to cut.
- **The views filter's light lists set its registers, its edge search its
  group memory.** In the DXIL estimate the light-list phase holds the kernel's
  live peak and the edge search's tile is the largest phase of the shared tile
  memory (`passes/sdf-views-tile.hlsli`), so moving the lists into a pass of
  their own would lower the registers while the group memory keeps the same
  groups resident, and would add a dispatch that reads the visibility records
  again. Read the driver's register and shared memory counts before splitting
  them. A tile's lists (views' and glass's) append each chunk's kept lights with
  one atomic a wave (`PUCK_DEFINE_GROUP_APPEND`, `prefix-sum.hlsli`) and sort
  once built, where a group scan held eight barriers a chunk; past
  `SDF_MAX_CLUSTER_LIGHTS` in one box, which lights a list keeps follows the
  waves' order.
- **No pixel poses a vertex.** A skinned or displaced draw's vertices are posed
  once an upload (`sdf-mesh-pose.comp`), and every vertex stage and per-pixel
  reader fetches the posed corners (`sdfMeshWorldVertexOf`); a rigid draw's
  corners cost a pose and a carry inline. Skinning three corners was the
  surface pass's live-state peak and most of the glass kernels' code, so a new
  per-pixel reader of a mesh vertex goes through that door rather than
  posing. Read its gain where posed draws exist (`world.residency`'s
  `posed draws=`): the Moth lab has none, since the Moth's parts are rigid
  dynamic draws (`skinned-rows=0`). The climbing lab's rope net panel
  (`worlds/debug/labs/climbing.puck`, the net a displaced sheet) and the
  gallery's net panels hold displaced draws; the skinned creation the moving
  blends plan proves on is the swallow (`worlds/debug/birds.puck`, a head
  blended into its body), which no lab or gallery root imports.
- **Probe arrays leave registers.** The gather's arrays (`SdfMeshProbes`'
  sixteen weights, a stage's eight in `SdfMeshProbeCage`) live in memory rather
  than registers: shared memory on NVIDIA's Vulkan driver (`Shared Memory Size`
  against the 2.9 KB the filter tile declares), local memory on Direct3D 12.
  A gather names each stage by its cage word (`sdfMeshProbeCageWord`), never
  sixteen addresses, which spilled sixteen times the local-memory traffic; PIX
  still reads 2.6 million load and 4.2 million store sectors of local memory
  in views a frame at the teal room's floor (1280×900). Guarding the probe
  loops' `continue`s removed the Vulkan spills but raised views to 168
  registers and made it slower.

## Sources

- [NV-SHPROF] NVIDIA, [Nsight Graphics: Shader Profiler](https://docs.nvidia.com/nsight-graphics/UserGuide/shader-profiler.html).
- [NV-ADA] NVIDIA, [Ada tuning guide](https://docs.nvidia.com/cuda/ada-tuning-guide/index.html) (48 warps and 64K registers an SM, 255 registers a thread).
- [NV-CCAP] NVIDIA, [CUDA programming guide: compute capabilities](https://docs.nvidia.com/cuda/cuda-programming-guide/05-appendices/compute-capabilities.html).
- [NV-BP] NVIDIA, [CUDA C++ best practices guide](https://docs.nvidia.com/cuda/cuda-c-best-practices-guide/index.html) (occupancy, coalescing, shared memory banks).
- [NV-CUDA-SIMT] NVIDIA, [CUDA C++ programming guide](https://docs.nvidia.com/cuda/cuda-c-programming-guide/index.html) (SIMT architecture).
- [NV-SYNC] NVIDIA, [Advanced API performance: synchronization](https://developer.nvidia.com/blog/advanced-api-performance-synchronization/).
- [NV-MEM] NVIDIA, [Advanced API performance: memory and resources](https://developer.nvidia.com/blog/advanced-api-performance-memory-and-resources).
- [NV-CMD] NVIDIA, [Advanced API performance: command buffers](https://developer.nvidia.com/blog/advanced-api-performance-command-buffers/).
- [AMD-OCC] AMD GPUOpen, [Occupancy explained](https://gpuopen.com/learn/occupancy-explained/).
- [AMD-RDNA] AMD GPUOpen, [RDNA performance guide](https://gpuopen.com/learn/rdna-performance-guide/).
- [AMD-LDS] AMD ROCm, [Understanding AMD GPU LDS and bank conflicts](https://rocm.docs.amd.com/projects/composable_kernel/en/latest/conceptual/ck_tile/hardware/lds_bank_conflicts.html).
- [HLSL-WAVE] Microsoft, [Wave intrinsics](https://github.com/microsoft/DirectXShaderCompiler/wiki/Wave-Intrinsics); [HLSL-16BIT] [16-bit scalar types](https://github.com/microsoft/DirectXShaderCompiler/wiki/16-Bit-Scalar-Types).
- [KHR-SUBGROUP] Khronos, [Vulkan subgroup tutorial](https://www.khronos.org/blog/vulkan-subgroup-tutorial).
- [KHR-SPIRV] Khronos, [SPIR-V specification](https://registry.khronos.org/spir-v/specs/unified1/SPIRV.html) (`OpControlBarrier`).
- [KHR-PEP] Khronos, [`vkGetPipelineExecutableStatisticsKHR`](https://docs.vulkan.org/refpages/latest/refpages/source/vkGetPipelineExecutableStatisticsKHR.html).
- [MS-DXIL] Microsoft, [DirectX intermediate language](https://github.com/microsoft/DirectXShaderCompiler/blob/main/docs/DXIL.rst).
- [MS-DISPATCH] Microsoft Learn, [ID3D12GraphicsCommandList::Dispatch](https://learn.microsoft.com/en-us/windows/win32/api/d3d12/nf-d3d12-id3d12graphicscommandlist-dispatch).
- [VK-LIMITS] Khronos, [VkPhysicalDeviceLimits](https://docs.vulkan.org/refpages/latest/refpages/source/VkPhysicalDeviceLimits.html).
- [MS-RESIDENCY] Microsoft Learn, [Residency](https://learn.microsoft.com/en-us/windows/win32/direct3d12/residency).
