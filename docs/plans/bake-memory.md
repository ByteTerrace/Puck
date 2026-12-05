# Bake memory

A cold bake runs machines out of memory, refuses work it has admitted, and throws away GPU work it already did. The owner has made this the first priority on every machine. It gets one engineered fix, built from the diagnosis below, under one owner on the lead machine. Partner lanes change no memory admission code until this design lands.

## What was measured

**RTX 4070 machine** (31 GB), a windowed D3D12 cold bake of `worlds/debug/debug.puck` into an empty store, with the machine otherwise clear. Readings are `host.memory` at three points:

| | 43 s, before the bake starts | 118 s, mid-bake | 179 s, bake settled |
|---|---|---|---|
| Working set | 10.4 GB | 14.8 GB (peak 16.0) | 13.9 GB (peak 16.9) |
| Our private resident memory | 2.7 GB | 7.2 GB | 6.2 GB (peak 9.5) |
| Account: live / held / peak | 0.13 / 0.30 / 0.34 GB | 2.47 / 1.10 / 4.19 GB | 1.26 / 1.80 / 5.06 GB |
| Private memory the account can't see (`private-beyond-held`) | 2.5 GB | 4.6 GB | 4.6 GB |
| Native allocator: committed / peak | 0.15 / 0.15 GB | 4.09 / 5.49 GB | 2.79 / 6.49 GB |
| Managed heap: committed / named | 1.94 GB / 0 | 1.76 GB / 0.4 MB | 1.74 GB / 0.7 MB |
| NVIDIA's DirectX shader cache, mapped (`host.mapped`) | 8.13 GB | 8.19 GB | 8.19 GB |
| Refusals / forced jobs | 0 / 0 | 2,401 / 1,599 | 3,761 / 2,345 |
| OS available memory | 18.3 GB at boot | 5.3 GB | |

The bake had no `work failed` lines and 11 `readmitted` lines, and finished in about three minutes. The full `host.memory` lines are in the commit that adds this page.

**RTX 2060 machine** (6 GB of VRAM), a cold bake of the debug world:
- 94 `work failed` lines, each a `HostMemoryRefusedException` in `FinalLattice.Values` → `OwnedBuffer.Grow` (49 KB or 186 KB), inside `Decode`/`Complete` from `SdfMeshBakeGpuWork.Read`;
- each catch calls `Abandon(batch, sampled: true)`, so GPU work already sampled is thrown away;
- host pool `refusals=5409`, `play-refused:3408`;
- `host.mapped` was 0.55 GB, a small driver cache.

**Steam Machine** (Linux, RADV): the official world's whole-world CPU audit was once killed by earlyoom. Freed workspace stayed in glibc's arenas until the CLI installed mimalloc. Its audit peak reached admission only as a fixed fallback (`HostLoadThresholds.DefaultPeakGb`), because a hold never teaches `HostStartTracker` a learned window.

## What the measurements say

1. **The driver's shader cache is mapped whole when the device opens.** It is 8 GB resident here before any bake work, and its size follows the cache's accumulated size, not this run's compiles. It is memory the process does not own and cannot refuse, so it can only be read from the OS's available memory, and every budget has to start from that.
2. **The account sees about half of what the bake holds.** At its peak the bake's private resident memory was 9.5 GB against an account peak of 5.06 GB. Three things make up the difference:
   - the native allocator's committed pages beyond what its owners hold (up to 1.5 GB of slack, freed pages not yet returned);
   - a 1.7 GB managed heap with almost nothing named;
   - runtime and driver private memory of about 0.7–1.0 GB.
3. **Admission thrashes instead of scheduling.** In one three-minute bake there were 3,761 refusals and 2,345 forced jobs. Work asks, is refused, and is forced through, so the account's answer is neither a budget the bake plans to nor a limit it keeps.
4. **Admitted work can still be refused.** On the RTX 2060, a job admitted before its GPU submit asks for its decode memory after the GPU work is done, and a refusal there discards the work. Admission does not reserve what an admitted job needs to finish.
5. **Other admissions are blind to the same memory.** The CLI's start admission (`HostProbe`) reads private resident bytes only, and an audit's peak reaches admission only as a fixed fallback.

## Questions the design answers

- What is the one budget a bake plans to, starting from the OS's available memory less a margin, with the memory the process cannot refuse (driver caches, mapped files, code) taken first?
- How does every byte the bake holds reach the account, so that live plus slack equals what the process holds within a stated tolerance? This covers the native allocator's slack and the managed heap.
- How is a job admitted once for everything it needs through to completion, decode included, so that nothing past admission can be refused and no GPU work is discarded? What does a job do when it cannot be admitted: wait, or step to a cheaper tier, with no force path?
- How do the CLI's start admission and the audit read the same answer?
- What does the bake degrade to when the machine has less memory than the scene wants, and how does it say so?

## Systems that answer these today

The design names which of these become one, and deletes the rest:
- `MemoryAccount` and its rows;
- `HostMemory.HeldBytes` and `PrivateResidentBytes`;
- `AuthoringMargin` and `AuthoringFloor`;
- `HostLoadThresholds` and `HostStartTracker`;
- `HostProbe`;
- `OwnedBuffer.Grow`;
- the bake's readmission and forced-job paths;
- `SdfMeshPathBakeRoom`.
