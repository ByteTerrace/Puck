# Shokado and P2

**Keep the direct PIR → SPIR-V emitter for P2.** Windows, Linux and the proposed EFI host share one shader target. Shokado optimization changed no SPIR-V bytes on this slice. The 4070 reported the same register counts and binary sizes for both writers. Puck still owns the cross-invocation and cross-pass proofs. The strongest reason to revisit the library is a second required shader format. All three shaders already pass Microsoft's DXIL validator.

2026-12-18. [Reproduction](README.md) and [peer commands](#peer-checks). Probe code `384394af9f750ab4be38cb2bed778617b59094f9`, [Shokado `6eceee0`](https://github.com/shokado/shokado/tree/6eceee0bb121da408050d79a5162bf80756bf925) at upstream HEAD, six commits beyond 0.1.1-alpha. Shokado C source references use that pin. The comparison implements the slice in the brief and [C §5 and §10](../claude/core.md), with [choice 17–19](../choice.md) controlling the safety rules. There is no production PIR reader in these probes.

## 1. Native build and bad inputs

Measured on USUL-CUBE, Ryzen 7 7800X3D, Windows 11 build 26300 and Ubuntu 24.04.4 in WSL. Shared machine, GPU idle at admission. CPU 2–7% at the native build admission checks and 93% just after the slower MSVC run. Free RAM 12.2–13.5 GB before those builds. Times include lease startup and platform setup. Both builds use the same 3,208,134-byte unified header, host callbacks and small [C ABI bridge](bridge.c). These are full development libraries including Bento and all targets, without link-time size tuning.

| Release x64 | Full rebuilds, wall seconds | File bytes | Managed caller |
|---|---:|---:|---|
| VS 18, MSVC 19.51.36260 `/O2 /MD` | 8.77, 10.29 | 2,991,616 DLL | [Windows .NET 11.0.1](results/windows.txt) |
| WSL GCC 13.3.0 `-O2 -fPIC -shared` on /mnt/d | 36.88, 38.72 | 3,468,288 SO | [Linux .NET 11.0.1](results/wsl.txt) |

The [upstream build](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/Makefile#L128-L140) normally produces static libraries. `make unified` generates a header. `BENTO_IMPLEMENTATION` compiles it, `SKD_SHARED` and `SKD_BUILDING` export the Windows API. The Windows build uses the dynamic MSVC runtime. `ldd` showed libc and the Linux loader. No third-party compiler library required. [skd_system.h:8–74](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_system.h#L8-L74) requires allocation, randomness and diagnostics from the host. Files, clock and exception hooks are optional.

**Four reader cases on both platforms.** Serialize the verified fragment, copy it to live 16-byte-aligned storage, call `skd_ir_image_read` and verify on success. The original returned 0. Empty and one-byte-short images returned 5 (`SKD_STATUS_INVALID`, length diagnostic). Flipping the first magic byte returned 5 with a build/image diagnostic. All runs continued through generation. This samples the reader, with no evidence about arbitrary corruption, exhaustion or time bounds. [Reader lines 717–756](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_ir_image.c#L717-L756).

The [bounty page](https://shokado.org/bounty.html) excludes alpha and says 1 MiB stack. The pinned [SECURITY.md](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/SECURITY.md) specifies head, defaults, ≥2 MiB and source or serialized IR. It excludes C API misuse and downstream rejection. We used an 8 MiB worker, as upstream does for Windows tools. Treat the claim as a test contract. Keep a compiler worker boundary.

## 2. Same slice, two emitters

[shaders.cs](shaders.cs) calls the native builder, verifier and optimizer directly. The bridge owns context, layout, bindings and streams. No Bento parsing. [spirv-emit](../claude/probes/spirv-emit/spirv.cs) supplies the original pair. [compute.cs](compute.cs) adds a direct word writer because that probe has no compute shader. Each produces a separate `main` per stage for Vulkan 1.3.

- For vertex indices 0, 1, 2 the corners are (−½,−½), (0,½), (½,½). Multiply by scale then add offset. One 32-byte push range contains float2 offset at 0, float scale at 8 and float4 colour at 16. Fragment writes that colour to location 0.
- One group of 64×1×1, set 0 binding 0, 256 writable bytes, `dst[GlobalInvocationId.x] = GlobalInvocationId.x`. The one-group contract matters for bounds and uniqueness.

| Stage | Direct B / instructions | Shokado raw B / instructions | Shokado optimized B / instructions |
|---|---:|---:|---:|
| Vertex | 908 / 54 | 1,128 / 69 | 1,128 / 69 |
| Fragment | 464 / 30 | 512 / 33 | 512 / 33 |
| Compute | 488 / 31 | 504 / 32 | 504 / 32 |

[Validation, counts and SHA-256](results/checks.txt). `spirv-val --target-env vulkan1.3` passed every variant, including WSL output. `spirv-dis --no-header` counts include declarations and debug instructions. Shokado raw and optimized matched by hash across both OSes. Disassembly shows the extra return struct, construction and extraction on fragment. Vertex also wraps Position in a block and marks five arithmetic results `NoContraction`. Do not assume identical rounding for arbitrary pushes. Compute adds one `OpName`. Compare semantics across writers and hashes within a writer.

**Warm CPU time, µs.** Three Windows processes per path, 200 samples each, CPU 2–13% at surrounding checks. Range of per-process medians for the pair was **16.3–17.4 direct, 39.1–40.5 raw, 78.2–80.0 optimized**. Compute was 2.5 direct, 16.0–16.5 raw and 27.0–27.2 optimized. WSL had more timing variation. A paired run at 10% host CPU gave median/p90 of 25.7/59.7 direct, 32.44/39.23 raw and 83.99/101.44 optimized. A separate WSL run gave 31.33 and 82.08 Shokado medians. Both writers reproduced the corresponding Windows hashes. Full min/median/p90/max in the logs above.

| Windows first recorded run | Build IR | Verify | Optimize | Generate, copy, release | Total median / p90 |
|---|---:|---:|---:|---:|---:|
| Raw vertex | 5.3 | 3.6 | — | 14.4 | 23.5 / 27.0 |
| Raw fragment | 4.5 | 1.6 | — | 9.9 | 16.1 / 18.9 |
| Raw compute | 4.2 | 1.7 | — | 10.1 | 16.1 / 17.9 |
| Optimized vertex | 5.6 | 4.0 | 15.0 | 27.4 | 52.2 / 55.8 |
| Optimized fragment | 4.4 | 1.7 | 4.8 | 14.6 | 25.5 / 27.5 |
| Optimized compute | 4.4 | 1.8 | 5.4 | 15.3 | 27.0 / 29.3 |

Phase columns are medians. Each Shokado sample rebuilds a module in a resident context. 32 warmups, pair sums by corresponding sample. Optimized follows [bto_c.c:141–165](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/bin/bto_c.c#L141-L165) including `skd_opt` before generation and [a second pass after target lowering](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_gen.c#L234-L246) charged to generation. Raw skips both. Direct graphics times the original two builders together, including its first JIT sample. Direct compute uses 32 warmups. Neither direct writer builds a general IR or runs a separate verifier. The comparison measures the incremental work for these examples, including interop. It excludes disk, external validation, pipeline creation, parsing and PIR proofs. It cannot predict whole-compiler speed or engineer-days.

[attack-gpu](../claude/probes/attack-gpu/gpu.cs) created each complete graphics pair 11 times on the RTX 4070, driver 621.47, dynamic rendering, RGBA8_UNORM, validation enabled, no VUID. [Timings](results/4070.txt) are cache-sensitive. No draw, dispatch or readback.

## 3. PIR and choice 17

Source reading against [structured SSA and shared layouts](../claude/core.md). The measured slice uses a select and straight-line code. The structured branches and loops below are source findings.

| PIR | Shokado at the pin | What Puck keeps |
|---|---|---|
| Structured `if` with merge | [Builder](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_ir.c#L2796-L2829) owns two nested blocks. `YIELD` reaches the implicit merge. [SPIR-V lowering](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_gen_spirv.c#L2014-L2048) emits `OpSelectionMerge`. | Map PIR successors to arms. One empty arm can branch to the merge directly. Two need distinct predecessors for differing values. |
| Loop, back edges, break, static bound | One `LOOP` body, numbered `CONTINUE` and `BREAK`. [Lowering](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_gen_spirv.c#L2068-L2119) builds header, continue and merge. [Block data](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_ir.h#L466-L478) counts edges. | Emit the exit test and induction. The IR has no field for a proven iteration bound. [Const loop rules](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_ir_verify.c#L687-L715) govern compile-time evaluation. Keep the bound, cost and proof in PIR. |
| Block parameters | Transpose edge arguments into one `PHI` per parameter. [Verifier](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_ir_verify.c#L551-L571) expects two arm slots with none for untaken arms, entry plus continues at loop head, breaks at exit. Multiple continues first join in the continue block. | Preserve predecessor order and reachability. [255 operands per instruction](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_ir.h#L407-L412) also limits PHI fan-in. No arbitrary CFG needed. |
| Typed SSA and layouts | Per-value type and definition, interned [types](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_type.h#L1018-L1049) with size, alignment, element shape and address space. Fast math per block. | Preserve PIR source identity, costs, stack, bounds, arithmetic semantics and access facts through rewrites. There is no automatic Puck proof transfer. |
| Shared CPU/push/uniform descriptor | [Immediate globals](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_ir.c#L3309-L3329) take byte offsets. [SPIR-V](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_gen_spirv.c#L2885-L2908) emits one decorated push block. `CONSTANT` normally uses std140, `STORAGE` std430 ([binding table](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/tab/ir_bind.inl#L6-L17)). | Drive both hosts and shaders from the PIR descriptor. Shokado [computes struct offsets](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_type.c#L1107-L1149) from a layout rule. Arbitrary prescribed offsets do not directly map. Check size, alignment, offsets, array/matrix strides and device [layout features](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_gen_spirv.c#L2825-L2842), reject disagreement. |

### What the verifier buys

[skd_ir_verify.c](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_ir_verify.c#L718-L800) checks ownership, scoped definition/use, opcode and operand typing, PHI placement and control structure. It checks [stage and call legality](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_ir_verify.c#L274-L318), [acyclic calls and binding conflicts](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_ir_verify.c#L1551-L1638). This is useful after lowering and after transformations.

**Uniformity has a trust boundary.** The IR builder supplies a scope. The verifier combines parent and [nested flags](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_ir_verify.c#L495-L520) and rejects too-divergent calls and barriers at lines 314 and 770. [Bento](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/bento/bto_sema.c#L3935-L3987) checks derivative and call requirements across functions and tracks divergent exits at 7386–7398. The [language page](https://shokado.org/uniformity.html) describes inference, but the [roadmap](https://shokado.org/roadmap.html) lists proving condition qualifiers and inferring unqualified branches as future work. A direct builder bypasses Bento. [Nonuniform propagation](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_ir.c#L894-L916) seeds non-entry parameters, calls and `NURI` for resource indexing. It cannot certify arbitrary control predicates.

**Measured counterexamples.** Both `skd_ir_verify` and `spirv-val` accepted [two offline controls](results/checks.txt). With 64 lanes, `dst[0] = x` races and `dst[x+x] = x` exceeds 63 for lanes 32–63. Neither was submitted. For the good kernel, the one-group launch makes x unique and in [0,63], the four-byte stores are disjoint and the kernel reads no destination. Puck must prove that relation with the dispatch and bound view. Keep immutable inputs separate, prove each write disjoint from other invocations' reads and writes, and derive synchronization2 dependencies from resource aliases, subranges, stages and accesses for RAW, WAR and WAW. An explicit [barrier instruction](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/tab/ir_opcode.inl#L247) cannot see another pass.

### Can we enforce the driver rules?

Yes, with PIR restrictions and final validation. The [NVIDIA history](../../../../docs/upstream/nvidia-vulkan-spirv-defects.md) lines 7–9 and [RADV spill history](../../../../docs/upstream/mesa-aco-gradient-spill.md) lines 5–13 and 48–58 motivate the rules.

- **Inline all calls in PIR.** [The inliner](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_opt_inline.c#L293-L346) can decline even `ALWAYS` for growth, depth and edge limits. [Real calls](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_gen_spirv.c#L1970) remain possible. Bound expansion, refuse excess and reject `OpFunctionCall` in the product.
- **No signed remainder.** [Vulkan lowering](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_gen.c#L63-L69) normally rewrites `IREM` as `a - b * (a / b)` ([rule](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/tab/lower_arith.inl#L32)). [vk_maintenance8](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/tab/gen_option.inl#L9) disables that rewrite, exposing [S_REM](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/tab/ir_opcode.inl#L17). The old NVIDIA attribution needs qualification. Under [Vulkan](https://docs.vulkan.org/spec/latest/appendices/spirvenv.html) negative inputs produce poison without maintenance8. Prove divisors safe, including MIN/−1, preserve the specified sign convention and reject both signed opcodes.
- **Ban dynamic local aggregate indexing before lowering.** [skd_lower_spill.c:4–44](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_lower_spill.c#L4-L44) deliberately materializes dynamically indexed arrays and matrices as locals. Its name refers to IR storage, distinct from register spilling. Prefer scalar selection or bounded unrolling. Check access-chain base, storage class and constant indices on the final blob. [The slice check](check.ps1) takes the stronger shortcut of banning all Function/Private variables. Dynamic SSBO addressing is required here.
- **Keep the prepare gate.** Even a clean instruction stream can spill after driver allocation. Query actual per-device statistics, refuse over budget and preserve the live pipeline on refusal. A small shader's register count says nothing about the old spilling kernel.

### Hot update

[The linker](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_link.h#L8-L12) clones modules, resolves named imports in either order and allows outstanding imports. [Generation rejects a reachable unresolved function](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_gen.c#L272-L289). Useful for composing partial libraries. The probe built the fragment as an independent module. A body-only edit with unchanged inputs can re-emit just that stage without a linker. We did not exercise a live switch. Cache each stage by entry, compiler, target, layout and the transitive **body** hashes of inlined helpers as well as interfaces. Recreate the affected pipeline at prepare. A helper body edit must invalidate its consumers even with unchanged signature. [Resource slots](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_ir.h#L897-L910) can depend on other binding counts. Freeze the assignment or recheck every dependent interface. Neither partial linking nor the [summary cache](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_ir.c#L728-L785) implements choice 10's atomic switch.

## 4. What ACO leaves to Puck

[Mesa's RADV pipeline](https://docs.mesa3d.org/drivers/radv.html) translates SPIR-V into NIR, optimizes and lowers it, then uses ACO by default. Results reflect that whole stack. [Microsoft's December 2 Xbox article](https://developer.microsoft.com/en-us/games/articles/2026/12/aco-shader-compiler-for-xbox-series-x-s/) reports an average 8% improvement with peaks of 20% on Xbox workloads. That compares console back ends. It gives no expected speedup for Shokado on Linux. It also describes CPU-costly runtime serialization as an option alongside offline PSOs, with serialized state tied to the GDK version.

[aco.cs](aco.cs) extends the approach of [attack-vk-env](../agy/probes/attack-vk-env/Program.cs) from one compute sample to both pipelines. It enables [KHR statistics](https://docs.vulkan.org/refpages/latest/refpages/source/VK_KHR_pipeline_executable_properties.html) and [internal representations](https://docs.vulkan.org/refpages/latest/refpages/source/vkGetPipelineExecutableInternalRepresentationsKHR.html), prints all reported names, typed values and descriptions, and saves and hashes every representation. The direct vertex stays fixed in both graphics pipelines. Both compute layouts have one SSBO. Driver ID 3 is required on Linux to avoid accidentally measuring software Vulkan.

| 4070 result, identical for both inputs | Registers | Binary bytes | Stack bytes | Subgroup |
|---|---:|---:|---:|---:|
| Vertex control | 16 | 768 | 0 | 32 |
| Fragment | 16 | 384 | 0 | 32 |
| Compute | 16 | 384 | 0 | 32 |

[Full output](results/4070.txt) matched with and without validation. No ISA, instruction count or spill counter exposed here. The driver returns `Local Memory Size` as 68,719,476,736 (0x1000000000) even for the simple fragment. The low word is zero as discussed in `docs/upstream/nvidia-vulkan-spirv-defects.md:20`. Keep the raw value and treat the byte count as unreliable. **No measurable NVIDIA resource benefit on this workload.** Equal counts do not prove equal machine code or frame time. In fact the optimizer had no effect even before the driver. The paired comparison also changes writers. It does not isolate optimizer quality on larger shaders.

No RADV run here. If the captured final ISA and resource use match, expect equal execution cost for this pair on that driver. If it differs, inspect code and spills before inferring a performance difference. Keep the proofs, precise interface, numeric semantics and known driver exclusions upstream. The driver cannot reconstruct a pass graph, buffer bounds or update budget from the blob.

## 5. Maintenance and exit cost

[Upstream](https://shokado.org/) lists 0.1.1-alpha dated 2026-12-07, [MIT with additional source notices](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/COPYRIGHT), C library, IR, verifier, linker, optimizer, generators and VM. The [target list](https://shokado.org/targets.html) includes GLSL too. The pinned [environment table](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/tab/spirv_environment.inl#L7-L12) confirms Vulkan 1.0 through 1.4. Its only OpenGL environment name is `opengl4.5`, despite advertised coverage of 4.6. The optimizer comparison on the home page is a claim without a workload there.

- **Activity measured at the pin.** `git -C out/src rev-list --count HEAD`, `shortlog -s HEAD` and `log --format=%as` give 156 commits over November 30–December 8, 151 by one author, five by two others. The [issues API](https://api.github.com/repos/shokado/shokado/issues?state=all&per_page=100) on December 18 gave 39 open and 22 closed issues after excluding seven PRs. [Invalid nested vector SPIR-V #65](https://github.com/shokado/shokado/issues/65) and [multiple entries #47](https://github.com/shokado/shokado/issues/47) were open. [Push constants #51](https://github.com/shokado/shokado/issues/51) and [optimizer crash #40](https://github.com/shokado/shokado/issues/40) were closed. I did not reproduce those reports locally.
- **Churn measured.** `git -C out/src diff --shortstat 0.1.0-alpha 0.1.1-alpha -- src/lib/shokado` gives 93 files, +11,878/−7,475 in 149 commits. Just `skd_ir.h` and `skd_type.h` account for +1,375/−426. [The changelog](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/CHANGELOG.md) and [tag diff](https://github.com/shokado/shokado/compare/0.1.0-alpha...0.1.1-alpha) show the type rewrite, new `IMMEDIATE` binding, changed enum positions, and options-first `skd_opt` and `skd_gen` APIs. The pin then changed image serialization again. [Image contract](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_ir_image.h#L8-L11) restricts reuse to the same build and machine kind. Its [layout header](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_ir_image.c#L67-L104) is no substitute for pinning by hash.
- **If adopted.** `git -C out/src ls-tree -rl HEAD src/lib/shokado` totals 140 files, 2,321,629 bytes for Shokado alone, before host glue. Keep notices including musl and SoftFloat. Budget a native tool build and distribution per compiler host, ABI checks, allocator and diagnostic integration, regression corpus, validator and upstream review on every pin. Our probe alone has 168 lines of C and 159 of C# including tests and clocks. The direct controls total 170 lines. Neither is a production PIR backend. Use those counts to judge probe scope only.
- **If removed.** Own PIR, layout, proof results, diagnostics and stage keys. Keep Shokado private to the compiler. Replace the lowering and each used generator, rerun the corpus, bump compiler identity and regenerate affected products. Avoid persisting SKD images or exposing its type IDs. Existing signed SPIR-V products remain usable. Players load no Shokado library either way.

## Cost by target

Vulkan is the sole current API. The proposed EFI host uses the existing SPIR-V path. Future costs below are engineering scope inferred from the source and the measured outputs.

| Target | Direct from PIR | Through Shokado | Still needed either way |
|---|---|---|---|
| Windows / Vulkan | One SPIR-V writer in the bootstrap compiler. Direct pair 16.3–17.4 µs. | Add PIR→SKD, native DLL/tool release and verification. Optimized pair 78.2–80.0 µs. | Win32 Vulkan host, validation and NVIDIA prepare checks including Turing. |
| Linux / Vulkan | Reuse the same writer and blobs. Zero new generators. | Same mapping, Linux native tool build. WSL reproduced the Windows SPIR-V. | Linux platform integration, real RADV/NIR/ACO pipeline compilation and checks on Steam Machine and Deck. |
| EFI / hosted RADV | Same SPIR-V where features match. Zero new generators. | Same ahead-of-time SPIR-V. No reason to port the compiler library to EFI. | Host the ICD, musl and driver closure, GPU services, firmware, queues, memory and display handoff. Budget ACO in-process compilation at prepare. Verify the Vulkan 1.3 profile there. |
| Future D3D12-class target | Add DXIL/container emission or supported HLSL and SDK toolchain lowering. | Already emits SM 6.9 and 6.10. Validate the specific SDK accepts the model, metadata and bindings. | Device API, root signatures, PSO build and cache versioning, SDK validation, device execution and release tooling. |
| Future Metal target | Add MSL and offline tools or an AIR/metallib writer. | Emits Apple-targeted metallibs. Still match platform, OS, language version, indices and layout. | Apple SDK and device validation, Metal pipelines, resource and synchronization model. |
| Console with another format | Use that SDK's accepted shader input or write another lowering. | Saves a generator only if an accepted format matches. | Platform approval, SDK, packaging and hardware tests. No generic console support follows from DXIL or AIR. |

**EFI source reading.** [AMD Vulkan Host](../../../Puck.BareMetal/docs/amd-vulkan-plan.md) lines 3–25, 60–62, 106–114 and 139–145 describe direct ICD access without the desktop loader, musl guest RADV without WSI/LLVM, and ACO in process. QEMU reached compute pipeline creation against synthetic Van Gogh. Hardware queue submission was still open in that document. The EFI path is unverified for vNext. Account for the hosted driver closure explicitly in the EFI dependency inventory.

**Measured portability option.** Same three IR recipes, fresh modules per target because lowering mutates them. [Bindings](https://shokado.org/targets.html) map immediates to D3D12 root constants at b0 space0 or Metal buffer 0. [Windows run 1](results/windows.txt), total median/p90 µs with optimization, same 200-sample method.

| Output | Vertex B, µs | Fragment B, µs | Compute B, µs | Evidence |
|---|---|---|---|---|
| DXIL SM 6.9 | 4,144 · 111.7/116.7 | 1,752 · 46.9/49.8 | 1,496 · 44.4/48.1 | `dxc -dumpbin` parsed all three and `IDxcValidator::Validate` returned success for each ([log](results/checks.txt)). No D3D or console execution. |
| AIR macos14 | 1,946 · 69.2/75.6 | 1,770 · 41.3/44.2 | 1,802 · 41.7/46.1 | All three had `MTLB` headers. No Metal validation or execution. |

For scale, [DXIL](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_gen_dxil.c) and [AIR](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_gen_air.c) are 2,459 and 1,940 lines plus the shared 2,865-line [bitcode writer](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_gen_llvmbc.c), excluding tables and lowerings. That is meaningful work to reuse if an SDK accepts the products. Microsoft's Xbox article does not establish acceptance of arbitrary desktop DXIL containers. AIR targets [Apple platforms](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/skd_gen_air.c#L304-L315).

## Ideas worth taking

1. Give structured edges stable numbers. Verify PHI arity, dominance and unreachable arms independently of emission. Merge all continue values before the loop header. Add a regression for two empty arms with different incoming values.
2. Use one opcode table for operand kinds, stage legality and effects, like [ir_opcode.inl](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/tab/ir_opcode.inl). Keep device feature lowerings separate from driver workarounds, as in [gen_option.inl](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/tab/gen_option.inl) and [gen_quirk.inl](https://github.com/shokado/shokado/blob/6eceee0bb121da408050d79a5162bf80756bf925/src/lib/shokado/tab/gen_quirk.inl). Recheck emitted instructions even after a legal transformation.
3. Cache per-function effects, callees and globals. Invalidate edited summaries locally, invalidate numbering-dependent data on renumber. Make the layout and binding map explicit compiler inputs. Keep a separate hash for every stage and backend version.
4. Give the tool bounded arenas, recoverable allocation failure, located diagnostics and an explicit malformed-input contract. Use the independent SPIRV-Tools gate until Puck covers it. Keep tiny paired fixtures for prepare-time checks on every driver family.

## Recommendation

Use the direct emitter in P2. There is one current wire format, and the slice already has a smaller validated control. The speed difference is tens of microseconds within a 100 ms compile goal. The deciding costs are a second IR, native tool release and proof integration with no demonstrated downstream gain here. Leave a clean lowering boundary after checked PIR, with target-independent types, layouts, accesses and costs. Take the edge, verifier and pass ideas now. Do not add a second compiler path to the product.

Reopen the library decision when an actual console SDK or Metal target establishes a second input format, or when representative complex shaders show a driver-level benefit. Test that SDK's validation, pipeline creation, readback, spill budget and edit latency before adopting. If that succeeds, a pinned offline tool for the affected format is a plausible first use. Keep prepared pipelines keyed by exact driver/compiler and device profile. Keep portable shader products separate.

## Peer checks

From the checkout root on the Steam Machine, with `puck` available, SDK 10 or 11 and a Vulkan 1.3 RADV device. Run after checking load and leases. Building from `/tmp` isolates SDK selection from the checkout pin. The same `dotnet build` arguments worked with WSL SDK 10.0.114. Only the driver run requires the peer.

```sh
cd experimental/vNext/design/shokado
puck lease load && puck lease list
puck lease build --holder vnext-shokado -- sh -c 'cd /tmp && dotnet build "$1/aco.cs" -c Release -p:ImportDirectoryBuildProps=false -p:ImportDirectoryBuildTargets=false -o "$1/out/linux-aco"' sh "$PWD"
puck lease gpu --holder vnext-shokado -- dotnet "$PWD/out/linux-aco/aco.dll" "$PWD/fixtures" 0
```

Retain stdout and `out/reps`. Select the RADV device index in place of 0 if needed. Compare fragment and compute separately by stages, instructions, VGPR, SGPR, spills, scratch and subgroup size. Compare the final ISA directly when present. Matching statistics or intermediate IR hashes alone cannot establish equality. If counters or disassembly are missing, repeat the GPU line with `env RADV_DEBUG=shaders,shaderstats` before `dotnet` and retain stderr ([Mesa diagnostics](https://docs.mesa3d.org/envvars.html#envvar-RADV_DEBUG)). Mark unavailable facts unknown. Repeat on the Deck only through the lead's test channel.

On the 2060 with PowerShell and the checkout SDK, no native build tools needed. `aco` uses the same fixed vertex as on the 4070. Run `attack-gpu` as well for the Shokado vertex.

```powershell
Set-Location experimental/vNext/design/shokado
puck lease load
puck lease list
puck lease build --holder vnext-shokado -- dotnet build "$PWD/aco.cs" -c Release -p:EnforceCodeStyleInBuild=false -o "$PWD/out"
puck lease build --holder vnext-shokado -- dotnet build "$PWD/../claude/probes/attack-gpu/gpu.cs" -c Release -p:EnforceCodeStyleInBuild=false -o "$PWD/out/gpu"
puck lease gpu --holder vnext-shokado -- dotnet "$PWD/out/aco.dll" "$PWD/fixtures" 0
puck lease gpu --holder vnext-shokado -- dotnet "$PWD/out/gpu/gpu.dll" "$PWD/fixtures/opt" 0
```

Confirm the printed adapter, compare registers, binary, stack and local memory against [4070](results/4070.txt). A missing extension is missing evidence. Pipeline creation alone does not settle Turing execution correctness. P2 still owes readback on real devices.
