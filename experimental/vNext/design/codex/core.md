# Puck vNext core proposal

**Replace a whole compiled plan at a recorded tick.** A plan binds code, layout, resources, schedule and bounds. Each world holds one pointer to its active generation. Mutable state lives outside executable pages. This makes an engine edit subject to the same admission, migration and replay rules as a change to movement.

Limits and targets are proposals. Evidence comes from `8f255bfb1b`, primary specifications and the experiments below. The supplied charter defines the slice. Its historical performance figures remain unverified.

**Notation.** H = [SHA-256](https://csrc.nist.gov/pubs/fips/180-4/upd1/final). D is a 32-byte digest, I a 16-byte opaque identity. File records concatenate fields without padding. Integers are little-endian, unsigned 32-bit unless marked, strings are length then UTF-8, lists count then elements. Reject noncanonical encodings, unknown versions, duplicate keys, arithmetic overflow and trailing bytes. Sort keys by unsigned number or bytewise lexicographic order. Domain tags in quotes are literal ASCII. Zero digest means absent where optional.

## 1. World

A world is an independently authorized state machine. `World{I id, D plan, u64 tick, u64 term, D writer, Arena state, Port[] links}`. Genesis fixes a unique ID, seed and initial owner key. IDs survive moves and edits. One writer per term seals a chained input log. Trusted replicas execute that log. Guests get only granted projections. The node hosts as many authorities and replicas as its admitted slots and summed budgets allow. The slice admits one.

- `export pose#1: Pose to residents`, `import home#2: Pose from zone.pose`. A binding pins producer ID, port, structural type digest, maximum count and grant. `Sample{I source,u64 term,tick,seq,u32 port,D type,bytes payload}` is a value copy. Check authenticated origin, grant, epoch, increasing sequence, length and type on ingress. Recheck grants at use, clear withdrawn mirrors. The compiler traces disclosure through calls and control dependencies. Reject widening audiences without an explicit owner-approved release function. “home contains private inventory via equip. Export PublicPose to residents instead.”
- All worlds use numbered 60 Hz ticks. A synchronous edge reads the sealed projection after n−1 at n, including an initial value at zero. Missing cut stalls that group. A distant asynchronous edge explicitly takes an optional sample with source tick at a receiver-log tick. Replay uses that assignment. Local delivery follows identical rules. Within each synchronous component order by tick then ID. Independently ready components can interleave freely because cross-component inputs are sealed. No remote calls within a step.
- Player P owns inventory and emits intent. Zone A owns the resident body `(P,localId,custodyEpoch)` and returns its pose. At T, crossing A→B locks that body, reserves B's slot against its exact plan and freezes P's routing. The three authorities prepare from T−1, pin a typed transfer value, transform and new grants, and record one transaction ID. P's writer durably decides commit after all votes, or abort. Before stepping T consume the same decision, atomically fencing epoch e and binding B at e+1, or retaining A. Seed B's first input and P's mirror explicitly in that record. Retry by ID, reject stale epochs, block on unknown decision. Serialize conflicting transfers or edits by log order. Reservations are bounded. No timeout invents ownership.
- Moving writer authority instead seals the last old cut with successor key, checkpoint digest (including outstanding decisions, cursors and grants), first tick and term+1. Successor verifies and resumes there. Persist the fence before handing off. Deduplicate durable outbox entries by (world,term,tick,effect index). Retire them only on logged acknowledgments. A partition can stall progress. This assumes honest, non-equivocating authorities and durable logs.

Precedents for adoption and pinned custody are `src/Puck.World.Schema/WorldStateFollow.cs:7`, `src/Puck.World.Server/WorldTransferEscrow.cs:1241` and `worlds/standard/visitors.puck:11`. The cost is one tick of feedback even inside a process.

## 2. Module

A module is a separately checked template of types, typed ports, state, rules and passes. A use creates a stable instance and a private state range. The import/use distinction follows `src/Puck.World.Transpiler/README.md:3` and `src/Puck.Transpiler/README.md:3`. A compiler worker links the locked graph once per distinct composition, producing a portable plan plus target images. Publish the release closure (§11) and activate a complete plan. No string lookups or adapter code per tick.

```
Interface = "API1" [exportId,kind,D type,effects,accesses,Cost]
Module    = "MOD1" D sourceTree,D compiler,D options,[slot,D requiredAPI],
            D offeredAPI,D checkedIR
Plan      = "PLN1" [instanceId,D Module,bindings],[orderedRule],[orderedPass],
            D Layout,D Cost,D simClosure,[D shader],[target,D image]
```

Lists in these schemas contain records. Hash each product's exact bytes. Source trees pin sorted relative paths and original bytes. Compiler identity hashes executable closure including runtime version and builtin tables. An action key hashes stage, compiler, options, target, and all input digests. Output identity hashes emitted bytes alone. Record action→outputs separately. No self-hash. `use mover as dot#1` resolves through a lock mapping symbolic names to module and API hashes. Link requires exact port shape, directions, effects and instance cardinality. Reject cycles except delayed ports. “dot.axis expects Stick#1. Bind controls.stick or declare a typed conversion.” Sum instance costs even when code is shared, then account for plan lifetimes (§6). Whole-plan relinking buys simple atomicity at the price of larger downloads.

## 3. State

Each generation has a fixed CPU arena. Compiler assigns offsets by stable numeric instance path then field tag, with natural alignment capped at eight, arrays at rounded element stride, structs rounded to maximum alignment. No pointer-sized fields. `Layout = "LAY1" size,align,[path,tag,D type,offset,count,stride,D default]`. Type records include scale, signedness, nested tags and capacities. Digest versions the physical layout. Display names live in debug data. Deleted tags stay retired in the lineage.

Two state banks per generation hold current and trial bytes. Copy before stepping, commit by index. Scratch and presentation have separate lifetimes. A bounded pool stores occupation bits, generation per slot and fixed rows, takes the lowest free index and retires exhausted generations. Check all offsets, initialization and handle domains. “state.target stores a view borrow. Store Handle<Body> and match lookup each tick.” This trades copying and spare capacity for predictable failure and cheap abort. Compare moving rows in `src/Puck.State/Arena/StateArena.Growth.cs:5`.

After tick n hash `H("SIM1" || id || u64(n) || D simClosure || D Layout || encode(state))`. simClosure pins shared simulation IR, constants, order, semantic version and input schema across targets. Encode recursively in tag order, arrays in ascending index, signed integers as two's complement, bool as one 0/1 byte, enums as assigned u32, handles as u32 index then u32 generation. Emit zeros for unused payload, omit padding. Include seed, stream counters, term, grants, pending events, transfer records, outbox and retained input cursors in a reserved instance zero. No addresses, process handles, presentation caches or clocks. Validate canonical bytes on restore. Slice user payload starts at local offset zero with a pair of i64s. GPU data is disposable output, never read by simulation.

## 4. Tick rule

`step(read Cut[n], read State[n−1], unique State[n], scratch) -> Digest` executes deterministic CPU rules. Simulation effects exclude floats, presentation, addresses, clocks, OS calls, atomics, unseeded entropy and unrecorded observations. Rules read the common previous image, sealed inputs and explicitly ordered current results. Declare `prev`, `read` (current) and `write` sets. Infer actual accesses through aliases and callees, require containment. One current writer per field or proven disjoint range. Current reads depend on its producer. Add explicit after edges, topologically sort with (instance path,rule tag) ties. “motion ↔ aim reads current results cyclically. Use prev(pose) in aim.” No scheduling by completion time.

`fx` is signed Q48.16. Parse decimal as rational, round once nearest with ties to even. Add/subtract saturate. Multiply in i128 and divide by 65536, divide by scaling numerator in i128 first. Round both identically then saturate. Division by zero requires handling. This deliberately changes wrapping multiplication (`src/Puck.Maths/FixedPoint/FixedQ4816.cs:393`). `draw(stream#k)` returns the first eight digest bytes as LE u64 of `H("RNG1" || seed:D || instancePath || k || counter:u64)`, then increments that exclusive counter. Reject lifetime wrap by limiting ticks × draws. Portable but relatively expensive.

`Cut = id,term:u64,n:u64,D previousLog,[control],[samples],[seat,seq:u64,x:i16,y:i16]`. Chain H("LOG1" || Cut || D decision) with zero for no decision. This records the authority boundary as in `.claude/skills/puck-world/references/authority.md:16`. Authority admits one focused sample per seat, last sequence wins, absent is neutral. Clamp −32768 to −32767, positive Y up. Sort seats, samples by binding then sequence. Seal before execution and record every cut. Windows uses [XInput](https://learn.microsoft.com/en-us/windows/win32/api/xinput/nf-xinput-xinputgetstate), Linux [evdev](https://docs.kernel.org/input/event-codes.html) normalized by axis range, Deck only Steam's virtual pad under Steam (`docs/reference/input.md:113`). Input runs off-frame.

Publish a copy of declared view fields with tick and generation into three fixed slots. Under a short atomic lock, pin latest or claim a free nonlatest slot, fill privately, then publish with release/acquire ordering. Frame copies under pin then releases. Skip publication on contention. Simulation never waits for display.

## 5. Pass

A pass is a bounded operation on versioned resources. `Pass{tag,kind,extent,[resource,version,range,mode,stage,layout],entry,Cost}`. Compiler orders producers before consumers, proves initialization and exclusive writes, then emits dependencies for intersecting read/write, write/read and write/write ranges including alias reuse. Reject unordered writes. Use one graphics/present queue, Vulkan 1.3 with synchronization2 and dynamic rendering enabled. Simpler proof costs potential overlap.

Placement follows types. Control, state projection and submission are CPU. Raster stages are GPU. A pure bounded map may run on either. Filter by operation support, residency, transfer volume and remaining budgets. Minimize modeled serial time including copies, CPU wins ties. Record the decision for a fixed signed profile. Shared pure functions specialize into both targets. No migration of live work.

**Frame.** Frame code consists entirely of declared passes. The compiler expands `raster` into acquire, record, submit and present CPU passes around the GPU pass. Collect a pinned view, try a free command slot, acquire with timeout zero, record clear/draw with 16 push bytes, submit and present. No compilation, pipeline creation, Puck allocation, input polling, telemetry processing, bake completion or fence waits. Skip if unavailable. Consume successful suboptimal acquires. Send resize/out-of-date to the owner thread. Report driver blocking inside submit/present separately.

Wait on acquire at color output. Discard old contents via UNDEFINED→COLOR_ATTACHMENT_OPTIMAL with destination color write. Clear, store, transition from color write to PRESENT_SRC_KHR, signal after all commands. Two command slots recycle after submission fences. Present waits on a binary semaphore per image. Require present fences ([VK_EXT_swapchain_maintenance1](https://docs.vulkan.org/refpages/latest/refpages/source/VK_EXT_swapchain_maintenance1.html)) for retirement. See [synchronization](https://docs.vulkan.org/spec/latest/chapters/synchronization.html), [WSI](https://docs.vulkan.org/spec/latest/chapters/VK_KHR_surface/wsi.html), [semaphore lifetime](https://docs.vulkan.org/guide/latest/swapchain_semaphore_reuse.html), `src/Puck.Vulkan/VulkanFramePresenter.cs:12` and `src/Puck.Shaders/Graph/RenderGraphCompiler.cs:35`.

**Proof boundary.** Emit [SPIR-V](https://registry.khronos.org/SPIR-V/specs/unified1/SPIRV.html) 1.5 Shader/Logical/GLSL450 under the [Vulkan environment](https://docs.vulkan.org/spec/latest/appendices/spirvenv.html). Closed opcode list, structured dominance and definite assignment, exact stage IO and offsets. Propagate intervals from draw/dispatch dimensions, loop ranges and guards. Check full byte footprint including strides, overflow and alignment against actual bindings before dispatch. No speculative address formation. “lane 64 can index 64 elements. Guard i < 64 before forming the address.” Reject invalid shifts, zero divisors, signed division overflow, unbounded float conversions, undefined operands and unknown aliasing. No storage writes in raster. For compute require injective writes over the dispatch, immutable inputs, uniform barrier paths and iteration counts by divergence analysis. No subgroups or atomics initially. Slice needs only straight-line finite float math, selection and builtins.

Inline GPU calls, forbid signed remainder and dynamic local tables. Track live temporaries. These restrictions respond to `docs/upstream/nvidia-vulkan-spirv-defects.md:7` and `docs/upstream/mesa-aco-gradient-spill.md:5`. No compiler proof covers a driver miscompile.

## 6. Budget

Linking checks costs including core overhead. `Cost{cpuBytes,gpuBytes,bakeBytes,stackBytes,tickUnits,[passId,cpuUnits,gpuUnits],migrationUnits}` uses u64 maxima. Bake is a sublimit inside CPU/GPU totals. Declare bytes, work and target microseconds. The compiler proves bytes and work. A versioned profile prices opcodes, bytes touched, native calls and raster coverage in integer units. Check the modeled time against each target. **No wall-time guarantee** follows on preemptible CPUs or opaque GPUs. Count actual overruns. Never cut simulation short on a clock.

- Sum sequences and call expansions, take branch maxima (both sides for divergent lanes), multiply by proven loop, invocation and instance bounds. Charge full clipped target per primitive plus helper coverage. For the slice one CPU unit counts one emitted instruction or byte copied, one GPU unit one SPIR-V instruction per logical invocation. Charge a 2×2 quad per covered pixel for helper work. Use explicit tariffs for host calls. These are logical charges independent of physical wave scheduling. Price initialization, copying, hashing, admission and maximum queues. Reject unbounded loops, recursive calls, unknown foreign costs and bound arithmetic overflow. Recheck lowered spills, stack paths and final instruction counts.
- Reserve node base + admitted world envelopes. Within each include both generations, their images, two state banks each, three view slots each, inboxes, staging, stacks, alignment, per-flight resources, retirement and migration scratch. Prove reuse only across disjoint lifetimes. Example slice ceilings per generation are 8 MiB CPU and 8 MiB device, plus 4 MiB shared CPU transition space. Thus 20 MiB CPU and 16 MiB device per world, zero bake. Node declares its own fixed host pools separately. “candidate needs 9 MiB of 8 MiB CPU including view[3]. Reduce view capacity by 349526 bytes each.”
- At admission verify actual Vulkan memory requirements, dedicated constraints, memory types and alignments against reserved slots. Precommit pools and bind resources before voting ready. Only typed offsets, fixed stack and bounded pool capabilities reach world code. No malloc, VM, host allocator or device creation capability. Full pool returns a required result, never grows. A worker process gets a fixed tile workspace and bounded view-priority queue. Refuse oversized tiles, defer excess demand. Zero bake workers for the slice.
- Include Puck-owned GPU allocations and capped host callbacks. Track swapchain image count/extent and logical bytes separately. [Vulkan internal allocation](https://docs.vulkan.org/spec/latest/chapters/memory.html), display storage, external stacks and driver residency preclude proving total RSS/VRAM. Report process and device peaks alongside owned peaks. If M3 requires an absolute bound on external memory it remains open.

## 7. Hot update

A replacement is an immutable candidate generation plus a typed transition from one exact active plan. Constants, code, shaders, assets, graph and layouts travel together. `prepare(old,new) -> Ticket | Refusal`, `trial(ticket,cut) -> Digest | Refusal`, `decide(ticket,Commit | Abort)`. Never patch instructions or mutate an active arena.

**Carry.** Compile from archived layout descriptors. Same digest copies canonical state. Otherwise match stable paths and tags, recursively copy unchanged types, widen exact integers, initialize added fields or instances from total defaults. Carry pending queues, stream IDs and handle generations. Revalidate references, port contracts and grants. Removing data requires explicit consumption or discard. No inferred scaling, narrowing, slot renumbering or tag reuse. For example `migrate from D(old: Old) -> Result<New,Refusal>` must handle every old field. “dot.pos#1 changed fx2 → i16x2. Supply migrate(oldLayout,newLayout) with a range check and refusal, or keep fx2.” An authored migration borrows old read-only and builds fresh state, returns complete new value or typed refusal. Prove assignment on every success path, bounded deterministic effects and no escaping old references. Reject divergent connected schemas unless all endpoints participate.

**One cut.** Publication offers bytes. Authority fixes all running replicas, active plan and release. TRN1 must start at that active plan even when REL1's publication parent failed. Stage in parallel while old ticks continue. Verify products, proof tables, ABI, budgets and capabilities. Build pipelines on workers and exercise candidate rendering offscreen. Once ready, writer fences a future tick T. Finish T−1 under the old plan and withhold T's public input. Freeze admissions. Retain raw inputs for either schema. Everyone stages migration from the identical T−1 hash and privately executes T including core startup checks with effects buffered. Compare migrated and trial hashes per world. Record one durable decision containing parent, release, T, migration digest, membership, inputs and votes. No tick T escapes before that decision.

On rejection or precommit failure issue abort and execute T once on old state. On commit publish trial banks and buffered outputs once. A disconnected voter must recover the decision before advancing. A lost decision authority stalls the cut. Keep rendering the old snapshot. Compare logical ticks across machines, never wall clocks. Log decisions for replay. After publication a rollback is another coordinated release with checked reverse migration. Never silently rewind external effects. A crash after commit recovers from checkpoint and log. Arbitrary native crashes cannot promise uninterrupted service.

**Core.** The same language builds the node and a tiny resident stub. Keep only boot, mapping, call gates and return trampolines resident. Long-lived OS callbacks target resident gates. Core threads return to those gates at bounded job boundaries. Quiesce dispatch, drain old callbacks and worker references, transfer typed handle ownership through a stable slot registry and switch a generation root with release/acquire. A core change groups every affected local world and its replicas in one decision with a vector of per-world cuts. Prepare new core state once per node. Leave native handles outside simulation. Incompatible gates need a signed stub restart, so keep ABI 1 fixed for live edits.

Close admission under the pin lock, release it, then await zero pins. Retain old pipelines, command buffers and resources through submission and presentation fences. Close workers and callbacks before deregistering unwind tables and unmapping code. Defer the next candidate until the spare generation is free. Keep the loader and window libraries resident (`docs/upstream/mangohud-logger-thread-unload.md:10`).

## 8. Code loader

Use native executables just for boot. The bootstrap back end emits their final bytes directly. Windows [PE32+](https://learn.microsoft.com/en-us/windows/win32/debug/pe-format) has RX text, read-only constants, kernel32 imports/IAT, unwind data and base relocations for absolute image addresses. Linux [ELF64](https://gabi.xinuos.com/elf/07-pheader.html) ET_DYN has separate RX/R/RW loads, NX stack, PT_INTERP `/lib64/ld-linux-x86-64.so.2`, [dynamic tables](https://gabi.xinuos.com/elf/08-dynamic.html), libc.so.6 and eager GOT GLOB_DAT relocations. No CRT startup, C++ tools, SDK headers or system linker. Stub is a signed target product (§11).

Hot code is a small closed position-independent image. One per linked CPU plan and target, same format for the node. No static mutable globals, TLS, initializers, runtime relocations or symbol interposition.

```
"PIC1" abi=1 target(1 Windows,2 Linux) textBytes roBytes
       nExports nImports unwindOffset unwindCount
       [id,rva,D signature]×nExports [hostSlot,D signature]×nImports
       text ro
```

Here counts are in the header only. RVAs start at mapped text, ro starts at next 4096 boundary. unwindOffset is an RVA to sorted RUNTIME_FUNCTION rows, both unwind fields zero on Linux. Require 4 KiB pages, nonempty text, total mapped extent <2 GiB. Entries sorted, unique, 16-aligned in text. Compiler fixes RIP-relative loads and rel32 calls, checks every displacement and verifies branch targets against instruction boundaries. “call exceeds rel32. Split this plan at a typed port.” No unconstrained indirect calls. Imports index an immutable host table filtered by role. Unknown slot, signature or capability refuses admission. Signed native code trusts the compiler. The mapper cannot prove arbitrary x86 safe.

1. Check signed descriptor, lengths, header, ABI and hashes over private bytes. Map anonymous RW via [VirtualAlloc](https://learn.microsoft.com/en-us/windows/win32/api/memoryapi/nf-memoryapi-virtualalloc) or [mmap](https://man7.org/linux/man-pages/man2/mmap.2.html), copy sections, recheck against verified bytes. Seal constants R and text RX via [VirtualProtect plus FlushInstructionCache](https://learn.microsoft.com/en-us/windows/win32/api/memoryapi/nf-memoryapi-virtualprotect) or [mprotect](https://man7.org/linux/man-pages/man2/mprotect.2.html). No writable alias. Refuse denied dynamic code. Register Windows nonleaf [unwind tables](https://learn.microsoft.com/en-us/windows/win32/api/winnt/nf-winnt-rtladdfunctiontable) from ro before publishing. Reverse on failure. Retire by §7 then VirtualFree/munmap.
2. All boundaries use native `u32 invoke(Call*)`. Status 0 OK, 1 retry, 2 refusal (UTF-8 output), 3 fatal. Call is aligned 8, `u32 abi,op; u64 generation; ptr host,context; Span in,out,scratch`. Span is pointer plus u64 byte length. Output length becomes used bytes. Context is an generation-scoped pointer. Only scoped borrows. Internal calls can specialize after linking. Host table = count, reserved zero, then pointers indexed by stable slot. Signature hashes identify a frozen type and effect contract (§12).
3. [Windows x64](https://learn.microsoft.com/en-us/cpp/build/x64-calling-convention) passes Call in RCX with 32-byte home area. [System V AMD64 §§3.2,3.4](https://course.ccs.neu.edu/cs3650sp22/l/02/x86-64-sysv-abi.pdf) uses RDI. Return EAX, align RSP to 16 before call, preserve platform nonvolatiles, no red zone or exceptions. Lower OS prototypes separately including float registers, stack arguments and callbacks. Use baseline x86-64/SSE2, explicit wide integer sequences ([Intel SDM volumes 1–3](https://www.intel.com/content/www/us/en/developer/articles/technical/intel-sdm.html)).
4. `host import system#3 resolve(Library, Symbol) -> Result<Function,Refusal>` requires a signed platform role. Reject a world import with “resolve requires platform. Request a typed surface port.” Use System32 LoadLibraryExW/GetProcAddress or dlopen/dlsym on an admitted system install. Direct runtime list includes OS, kernel32/user32/ws2_32/xinput1_4 or Linux loader/libc ([glibc ≥2.34](https://sourceware.org/pipermail/libc-announce/2021/000032.html)), libxcb.so.1 with X11/XWayland and evdev, plus vulkan-1.dll/libvulkan.so.1, ICD and system dependencies. Log actual transitive modules/layers for M6. Resolve [vkGetInstanceProcAddr](https://docs.vulkan.org/spec/latest/chapters/initialization.html), globals with null instance, instance calls with instance, device commands via vkGetDeviceProcAddr. Require surface + win32_surface/xcb_surface and swapchain. Verify features and every pointer before use.

## 9. Language

Fixed-width i/u8,16,32,64, bool, fx, presentation f32, vectors, tagged sums, structs, `[T;N]`, bounded slices and generational handles. No implicit numeric conversions. Integer overflow, indexing and partial operations require a proof or exhaustive Result/Option handling. Wrapping is explicit. Values own storage. Lexical borrowing permits multiple readers or one writer. Disjoint fields can split. No borrow may outlive its region. No collector. Infer effects transitively over a closed call graph. Pure shared functions use the intersection of target capabilities. Simulation, migration, view, shader, worker and privileged host entries restrict reachable effects. Only trusted host bindings have pointer operations. “move reads f32 via camera.zoom. Pass a quantized command or move zoom into view.”

```puck
module Drift {
  command stick#1 : i16x2
  state pos#1 : fx2 = (0fx, 0fx)
  const speed = 0.008fx
  const red = 0.9f

  tick move#1 prev(pos) write(pos) {
    let drive = axis(stick) * speed + (0.002fx, 0fx)
    pos = wrap(prev.pos + drive, -0.9fx, 0.9fx)
  }

  view center#1 read(pos) = float2(pos)
  pass paint#1 raster(vertices=3, samples=1)
       read(center) write(surface.clear(0f, 0f, 0f, 1f)) {
    vertex(i) {
      let p = if i == 0 { (-0.08f, 0.08f) }
              else if i == 1 { (0.08f, 0.08f) }
              else { (0f, -0.08f) }
      return clip(p + center * (1f, -1f), 0f, 1f)
    }
    fragment() = (red, 0.6f, 0.2f, 1f)
  }
}
world First {
  use Drift as dot#1
  bind seat[0].left -> dot.stick
  surface main(640,360)
  budget {
    cpu 20MiB gpu 16MiB bake 0B
    tick 500000 units target 1000us
    frame 2000000 units target 2000us
    dot.paint 32000000 units target 4000us
    migration 500000 units
  }
}
```

One surface binds implicitly. `axis` rounds component/32767 to fx. `wrap` uses Euclidean reduction into a half-open interval. Edit `red` to `0.1f` for visible proof even at rest. Then add `state laps#2 : u32 = 0`. Position survives, laps starts zero, local stride grows 16→24. Tags, units, explicit effects, bounds and totality matter. Braces, spelling and inference defaults go to M8.

## 10. Bootstrap compiler

C# SDK/BCL only. First implement fixed records, byte arrays, checked arithmetic, bounded loops, result branches, direct calls and trusted fixed-prototype externs. These suffice for the stub, hashing, gates and print before adding raster or tick syntax. `compile(tree:D, lock:D, previous:D?, profile:D) -> products | [span,instancePath,code,cause,fix]`. Scan UTF-8 once, recursive descent plus precedence parser into immutable indexed syntax, bind symbols per instance, type and effect check, compose, derive migrations, lower to typed structured SSA with block parameters, explicit region accesses, source spans and loop bounds. Analyze ranges, ownership, divergence, placement and cost before lowering. Repeat checks that depend on actual lowering.

- CPU selects instructions, allocates registers by linear scan, emits stack maps for unwind, resolves labels and packs PIC1 or boot images. GPU preserves structured merges, assigns deterministic IDs, decorates IO and emits words directly. Verify def/use, type and CFG invariants at both exits. No outside shader compiler (old path in `src/Puck.Shaders.Model/Compiler/ShaderCompiler.cs:15`).
- Keep a warm builder. Hash-cons declarations. Cache parse by source, checks by body + imported APIs, lowering by checked digest + used constants/layouts, target fragments by IR + profile, composition by lock + summaries + predecessor. Include compiler identity in every action. Coalesce concurrent misses and consult the publisher-authenticated action index before building. Verify cached bytes against those outputs. A color edit should re-emit only fragment and dependent records. Aim for 10 ms parse/bind, 20 analyses, 40 both CPU targets plus shaders, 20 packing and hashing. Measure save→binary separately from signing and delivery, cold and warm. Unproven.
- Keep single-read imports and dependency tracking (`src/Puck.Transpiler/Modules/ModuleResolver.cs:21`, `src/Puck.World.Transpiler/WorldCompileSession.cs:23`), module contracts (`docs/reference/dsl.md:1265`) and span origins. Avoid generated name rewriting and JSON (`src/Puck.Transpiler/Lowering/DocumentLowering.Reads.cs:80`, `src/Puck.World.Transpiler/WorldCompiler.cs:30`). Keep typed operands and checked fixups from `src/Puck.AdvancedGamingBrick.Forge/ThumbEmitter.cs:5,90` and `src/Puck.HumbleGamingBrick/Sm83Emitter.cs:336`. Replace ROM-specific literal pools and absolute addresses with relative references.
- After the slice, express compiler stages in the language using bounded worker arenas. Bootstrap with C#, rebuild twice, compare normalized IR, target bytes excluding provenance, diagnostics and replay corpus, then promote the signed self-hosted tool.

## 11. Release interface

```
body = "REL1" channel:I seq:u64 parent:D keyId:D minGate
       plan:D transition:D [role,target,id,size:u64,D bytesHash]
release = body || signature[384]
```

H(release) names the product. Pinned channel trust maps keyId to a 3072-bit RSA public key. Sign exact body with [RSASSA-PKCS1-v1_5 SHA-256](https://www.rfc-editor.org/rfc/rfc8017#section-8.2), exponent 65537. Use .NET signing on a protected publisher. Stub verifies fixed length, representative range and full encoded block including exact DER. Bound manifest to 1 MiB and 4096 sorted entries. Signature covers every product through its size, role and digest, including both stubs, source tree, compiler identity, plans, profiles, assets, shaders and node images.

`submit(channel,base,activePlan,tree) -> diagnostics | release:D`, `head(channel) -> D`, `get(D,offset,count) -> bytes`. Authenticated editors on any machine submit immutable source snapshots to a compiler tool. Serialize channel advances by compare-and-swap. Sign after proofs, upload missing products before advancing head. Deck subscribes only to test. No local execution shortcut. No background service on players.

Provision the first stub and channel key through a trusted install verifying a pinned genesis release. Stub and node check channel, signature, parent chain and persistent sequence high-water before accepting offers. Pin active separately from highest seen. Never let a rejected offer evict active. Rehash cached objects too, verify exact-sized private bytes before use, atomically install under digest, cap staging and evict only unpinned objects. Running node stages a new stub under a new name. Verified old stub launches it on next start with a health handshake, retaining last good on failure. Preserve old log-pinned releases for recovery only. Compare `docs/reference/install-record.md:316`, `src/Puck.Launcher/Release/ContentAddressedUpdateStager.cs:5` and the old explicit stub exemption in `src/Puck.Launcher.Stub/Program.cs:5`.

Join asks authority for active signed release digest, authenticated checkpoint and bounded log suffix. Verify, restore matching layout, replay each recorded cut and transition without external effects, compare hashes, enter voting membership at next agreed cut. Request a newer checkpoint if the suffix expires. Channel head alone never selects simulation history.

## Decisions

| Choose | Reject | Deciding cost |
|---|---|---|
| Per-world log, delayed ports, fenced transfers | Shared mutable scene | Extra tick and coordination buy movable authority |
| Template check, whole-plan link | Late symbol resolution, module-at-a-time swaps | More relinking, one atomic compatibility check |
| Tagged CPU banks and canonical encoding | Native struct dumps, GPU authority | Copy and hash bandwidth buy portable checkpoints |
| Previous/current rule DAG | Registration order | Explicit feedback delays remove load-order effects |
| Typed placement and single queue | Independent shader language, speculative parallel queues | Fewer scheduling options, one access proof |
| Static work plus measured deadlines | Timer-based simulation cutoff | Conservative rejection preserves replays |
| Trial generation with durable decision | In-place patches | Double residency preserves abort |
| Native stub and PIC1 | System DLL per edit, JIT on players | Own mapper and unwind work, explicit lifetimes |
| Closed effects and region borrows | GC, unconstrained pointers | More explicit failure handling, bounded storage |
| Shared SSA, direct emitters | JSON handoff and DXC | Own validation and code quality |
| Signed immutable release graph | Local dev bypass, mutable install | Signing latency buys identical provenance |

## 12. Slice pieces and interfaces

Write negative fixtures against v1 first. Only the publisher has release signing authority. The 4070 node owns the slice world. Relay sealed inputs from its selected seat to all replicas. Other devices can take that seat by a logged grant. The 4070 owner supplies the cut log, decision coordinator and replay CLI. Tool runs and builds happen outside player processes.

| Owner | Delivers | First independent law |
|---|---|---|
| 4070 Windows | C# compiler, binary schemas and generated readers, product store action index, signed publication tool, world entries and node scheduler in the language | Compile §9 twice, assert identical bytes and zero second-run misses. Reject a sim→clock edge and divergent barrier. Both target images yield raw (655,0) on first full-right tick |
| Steam Machine | Linux platform module, XCB and evdev, shared Vulkan module for both targets | On RADV run clear-only then triangle with zero center. Probe background black and interior nonblack. Recreate surface with submissions pending under validation |
| 2060 Windows | Resident stub source for both targets, shared release verifier, mapper and transition gates, Win32 window and XInput | Without build tools launch signed print on Windows. Flip one image byte, wrong channel, stale seq, corrupt lengths and unavailable required import must each prevent entry. Run same launch fixtures on Linux |
| Deck Desktop Mode | Authored First world, stick trace, edits, migration refusal and measurement suite using the signed node's record/replay interface | Submit through test channel only. Disconnect on prepare, rejoin by checkpoint, compare all 10,000 hashes and verify actual focused stick, lost focus and menu behavior |

**Compiler → boot.** `puckc publish --tree D --base D --active D --channel I` prints release hex on success, exits 2 with diagnostics on refusal. Test artifacts travel through the same channel. REL1 roles 1 stub, 2 node, 3 world, 4 vertex, 5 fragment, 6 plan, 7 layout, 8 cost, 9 transition, 10 source, 11 compiler, 12 trace, 13 other. Target 0 portable. IDs start at one per role/target. Order by (role,target,id). Boot needs roles 1–9 when present for target or portable. keyId = H(384-byte big-endian modulus). The stub passes a validated trace digest (zero for live) after REL1 to 2/1. A stub starts with `--channel I --origin URL`, gets raw D at `/head/<hex I>` and bytes at `/objects/<hex D>` (lowercase hex, HTTP GET with ranges). Verify before dispatch. First signed build already exercises this with one node. Step 5 adds the remaining subscribers.

**Gate ABI.** PIC1 IDs equal Call.op. Signature is H of ASCII `Call1/<role>/<op>` with unsigned decimal numbers, fixing the following complete contracts. Role zero denotes gate imports. Absent optional imports have null slots. Slot 0 reserved. Library IDs 1–7 denote kernel32, user32, ws2_32, xinput1_4, libc, xcb, Vulkan respectively. Use C ABI bindings generated from the node's signed extern declarations. Input length is exact. Output and scratch lengths are capacities. Empty = null/zero. No implicit padding on payloads.

| Role/op | Input → output |
|---|---|
| 0/1 log | UTF-8 → empty. Step 1 node prints `puck 1\n` |
| 0/2 object | D → verified bytes from pinned closure |
| 0/3 resolve | library enum, symbol string → native pointer. Trusted node only, allowlist locked to target |
| 0/4 world | nested Call selecting pinned world by generation → nested status/output. No host table exposed to world |
| 0/5 stage | release D → pinned candidate generation u64 or refusal |
| 0/6 decide | generation u64, decision u32 (0 abort, 1 commit) → empty. Apply after yield at quiescence |
| 0/7 trial | candidate generation u64 → invoke 2/1 in trial phase with candidate manifest, return its status/output. No public effects |
| 2/1 enter | verified REL1 bytes + D trace → u32 exit request (0 resume, 1 stop). Resident gate re-enters active generation after a yield |
| 3/1 initialize | D seed → initial bank |
| 3/2 step | length-prefixed bank, Cut → fixed-size next bank then D state hash |
| 3/3 project | bank → push bytes |
| 3/4 migrate | old layout D, old bank → candidate bank or refusal |

Compiler generates arena wrappers and manifest accessors. TRN1 stores old plan D, new plan D, old layout D, new layout D and migration op. Candidate has its own generation pin. Stage preallocates context storage. Role 2 context exposes `Span persistent, Span previous, u32 phase` (0 boot, 1 trial, 2 running), previous read-only during trial only. The scheduler invokes candidate entries through a pin before deciding. For the first slice, sealed cuts have empty control and sample lists and exactly seat zero. Use `--trace D` for a signed `TRC1` plus counted (x:i16,y:i16) pairs. Emit `tick hashHex` lines off-frame. Genesis term 1, previous log zero, first tick 1. Replay fixture uses zero ID and seed, seq=n and x cycles 32767,0,−32767,0 with y one position behind. Edit red at tick 5001, add laps at 7501.

**Platform → node.** Link typed modules into role 2. `open(width,height) -> Window`, `poll(Window) -> {close,focused,x:i16,y:i16}`, `surface(Window,Instance) -> Surface`, `prepare(Surface,vertex:D?,fragment:D?) -> Pipeline`, `draw(Pipeline,push:[f32;4]) -> submitted | busy | rebuild`, `retire(Pipeline)`. Fallible operations add typed refusal. Handles are registry slots. Absent stages together mean declared clear-only pass. SPIR-V entries `main`, triangle list, positive viewport, culling off, BGRA8 sRGB, one sample, no descriptors, vertex push offset 0 = center.xy plus two zero floats, fragment output location 0. Compare regions, never exact colors.

**Integration order and measurements.** Print → clear → shape → movement/hash → four subscribers → commit and refusal → live stick. Record M1 ten saves per origin to all observers, median/max including LAN clock uncertainty, compile separated. M2 compare tick digests including both edits. M3 log high-water marks for an hour including swaps. M4 inject failed pipeline and rejected migration. M5 verify manifest and tamper traces. M6 enumerate loaded dependencies and build commands. M7 record CPU thread spans, GPU timestamps, missed frames and frame distribution. M8 give fresh agents one page and the constant, field and speed edits, count attempts and errors. Deck figures are Desktop Mode.

## Experiments

Measured at `07a2ea1a41` on shared 4070 Windows build 26300 (.NET 10.0.16) and its Ubuntu 24.04 WSL (.NET 10.0.14). SDK 11.0.101 built one portable probe targeting the installed WSL runtime. Before rerun `puck lease load --json` reported 13.7 GB free and 5.9% CPU. From checkout root in PowerShell run

```powershell
$p = 'experimental/vNext/design/probes/load'
$b = "$p/bin/Release/net10.0"
puck lease build --holder vnext-core-codex -- dotnet build "$p/Load.csproj" -c Release
dotnet "$b/Load.dll" images
& "./$b/exit42.exe"
$LASTEXITCODE
wsl.exe --exec "./$b/exit42.elf"
$LASTEXITCODE
puck lease gpu --holder vnext-core-codex -- dotnet "$b/Load.dll"
puck lease gpu --holder vnext-core-codex -- wsl.exe --exec dotnet "$b/Load.dll"
```

See the [mapping probe](probes/load/Program.cs) and [image writer](probes/load/Images.cs). Both hand-emitted executables exited 42 via imports (ExitProcess, libc _exit). Both hosts resolved vkCreateInstance through the loader, enumerated 1.4.363 and 1.3.275 respectively. No instance/device created. RW allocation, copy, SHA-256, RX seal, pointer call (41→42) and free took the following microseconds per cycle. Min/median/max of 21 batch means of 32 after 20 warmups, nine-byte leaf plus zero fill.

| Bytes | Windows | WSL |
|---:|---:|---:|
| 4096 | 6.11 / 6.17 / 6.94 | 12.40 / 12.52 / 18.03 |
| 65536 | 51.03 / 51.67 / 52.90 | 62.87 / 63.58 / 66.21 |
| 1048576 | 557.73 / 566.36 / 580.42 | 754.74 / 760.69 / 789.88 |

An earlier same-workload run at `7777e4b7a5` (15.1 GB free, 6.6% CPU) gave Windows medians 7.49/50.66/558.58 and WSL 12.21/67.94/786.57 µs in size order. I infer a small sealed image looks affordable off-frame. This excludes signature, disk, network, unwind, pipeline and rendering costs.

## Risks and cheapest deciding tests

- **Linux host assumptions.** On Steam Machine run the same emitted ELF directly (`./exit42.elf`, expect 42), then signed clear with validation. On both Linux machines query interpreter, glibc, XCB, WSI formats, present fences and timing support through the signed node. On Deck start under Steam and test the virtual stick in Desktop Mode.
- **Trust and native lifetime.** Before accepting real releases compare verifier against SDK signatures and malformed padding vectors. On 2060 exercise policy denial and repeated core swaps while windows dispatch callbacks. Instrument outstanding pins.
- **Atomicity versus availability.** Kill the coordinator after votes and after durable commit. Replay twice and verify one owner and one emitted effect per ID. A partition can miss M1.
- **Proof quality.** Differentially run negative rounding ties, extrema, state padding poison and adversarial bound cases against exact arithmetic. Run emitted shaders with validation on Turing and RADV. Check actual coverage and driver memory against modeled charges.
- **Throughput.** Time cold and warm edits before adding optimizations. On Deck measure one hour with repeated swaps and bounded queues. Compare p99 frame spans and memory peaks to admission. These remain targets until measured.
