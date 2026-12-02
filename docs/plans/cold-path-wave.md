# Cold path wave

This wave cuts what an author and a player wait for between a change and a settled frame. That means a cold boot's
shader and pipeline work, the cold bake, and how far one edit's rebake reaches. It also asks whether the field should become one canonical expression graph.
The owner chose it as a leap across all three machines. Each track below has one owner. Proof runs on
`worlds/debug/gallery-root.puck` and the labs only (AGENTS.md, the quarantine).

The evidence it starts from:

- **A cold bake is not bound by its kernel.** The kernel is a few percent of the wall time
  ([where a cold bake's wall time goes](field-programs/research-bake-time.md)). The rest goes to:
  - the CPU stages, whose work keeps the bake's pool busy (the research also found about 130 GB of allocation and
    contention on the bake's lock, which did not hold on the gallery tip: see the `bake-pool` row);
  - floor bakes, about a quarter of the pool's work;
  - an opening wait until every pipeline exists;
  - a background GPU budget that starves the bake in a free-running boot.
- **Per-creation bake specialization was measured and decided against.** It saves too little to repay its compile
  ([field programs](field-programs.md#decided-against-for-now)). This wave does not reopen it.
- **The RTX 2060's cold Vulkan boot waited up to 193 s on authored-shade specializations.** A warm boot hits both
  the compile cache and the driver's pipeline cache. The 14 identities are distinct programs: one shade used with
  different constants. On a cold boot, each Vulkan specialization took 100 to 193 s of SPIR-V compilation, because
  each one compiles a whole views kernel, plus 9 to 22 s of pipeline creation.
- **Bake grouping still depends on spelling** ([open items](open-items.md#bake-proportional-to-change)). That goes
  against "ergonomic is optimal".

## Tracks

| Track | Owner | Outcome |
|---|---|---|
| `cold-shade` | RTX 2060 partner | A cold Vulkan specialization costs a fraction of what it does now, with the cost found in DXC, the compile turns or the driver. A warm boot provably runs no DXC (counted, not timed). Shade units start compiling at plan time on both backends (Vulkan queues them only after the up-front pipelines). The on-demand views kernels stop forming a serial wave before the first frame. The bake already waits only for its own kernels. Tier-2 shade arms carry their constants as literals. `world prepare` ships the units, so a player install's first boot runs no DXC. |
| `bake-shape` | Steam Machine partner, lane 1 | GPU sampling takes one round trip a stage: root search and gradients run on the GPU from one source shared with `SdfSampledLattice`'s CPU root search ([the cold bake's steps](iteration.md#the-cold-bakes-steps), step 3, first candidate). |
| `bake-pool` | Steam Machine partner, lane 2 | The land stage costs a fraction of what it did and runs on the bake's pool, and the serial tail shrinks ([the cold bake's steps](iteration.md#the-cold-bakes-steps), step 3, second candidate). Stays out of the sampling path `bake-shape` reshapes. The plan's first premises did not hold on the gallery tip (a held and a free-running cold bake of the gallery root on RADV, 12 logical processors): a cold bake allocated 1.4 to 1.5 GB of managed memory, not about 130 GB, with collections pausing 0.6 % of it; the bake's gate waits summed to about 4 seconds against 657 worker CPU-seconds; and the free-running bake took 87 seconds against the held one's 71, not three times as long. The pool is CPU-bound instead, about 9.2 of 12 processors busy, with land (154 CPU-seconds) and crossings (166) half its work, so the lane took land and its collapse, and crossings stay with `bake-shape`. |
| `hashing` | Lead, next free lane (Codex first) | One hashing rule, written in maths-usage, with purpose-named helpers in `Puck.Maths`, and every caller migrated (the owner agreed):<br>• Trust uses SHA-256 or HMAC.<br>• A persisted identity or cache key uses XxHash128, streamed when its input comes in pieces.<br>• A deterministic probe, replay hash or 64-bit checksum uses XxHash3, in one call over spans. FNV-1a is retired, and replay hashes are re-recorded.<br>• Change detection compares revisions or stamps before it hashes anything.<br>• An order-free aggregate uses `MultisetDigest`, updated per element.<br>• `HashCode` is for in-memory tables only.<br>A narrow analyzer flags `SHA256` outside the trust projects and FNV over spans. Stored caches re-derive. `OccluderRecordsSignature` stops re-hashing records every frame. |
| `field-ir` | Lead | The research round is done, and its synthesis is [one canonical field graph](field-programs.md#one-canonical-field-graph). It asked whether the field becomes one canonical, hash-consed expression graph. The graph would be built through one door, as shade programs already are, with the GPU words, the CPU fixed-point, interval, affine and dual readings, and the single-source root search as lowerings. What it would buy: bake identity and grouping that follow meaning rather than spelling, authored field functions whose Lipschitz bound is certified automatically, and no op written twice. The build follows the synthesis, after the scatter rework that folds spatial programs into the shade IR lands. |

The Steam Machine partner first fixes the two instrument defects every reading of this wave depends on:
- a cold route that arms at boot can never settle;
- a summary's worst frame can read below its p99.

Its remote-play defects stay queued for the networked-play work.
