# Replace presentation residency

A seat, a window, and a sky layer can show the same world. They should pay for one delivered scene on a device. They may need separate images, different cameras, and different access to that scene. The presenter must keep those distinctions through camera mapping, product derivation, and publication. The [residency decision](../decisions/residency.md) owns the rules for play and the [streaming and memory plan](streaming-and-memory.md) owns the device budgets and seam walk.

## Ownership and invariants

| Invariant | Enforcement |
|---|---|
| A delivered scene lives once per authority and device. | The binder's routed scene registry acquires the scene before registering any view. Compatible consumers join that entry. An instance name, projection, or number of readers alone cannot split it. |
| A reader can draw only the rows its delivery allows. | The route admits sharing through the existing delivery proof and audience checks. Fitting a sky or window changes the projection, not the proof. An incompatible delivered scene has its own rows and may still share content-addressed geometry. When access narrows, the old image is withdrawn immediately. |
| Observers supply presentation demand. | Each scene publishes one immutable snapshot of mapped cameras, projected pixel heights, and output roles at capture. Seats, portal cameras, sky cameras, and anticipations read the same scale. Probe placement and mesh selection project their own support margins from it. Simulation and replay consume none of it. |
| A content key has one derivation. | The mesh library admits one transferable ticket with CPU completion, placement, upload, row publication, and an outcome. A waiter can take ownership before launch or after release. The library keeps a running key registered until its attempt ends. |
| A replacement can take over only when its rows can draw or it is successfully empty. | The product handoff checks staged meshes through the current region before replacing the previous rows. A refusal or failed result leaves the prior surface or authored fallback in place. |
| Every new table receives its own bindings. Every bake has one kernel generation. | Table creation binds resources to the new generation. Kernel replacement invalidates the bake plan and keeps earlier draw products until their successors stand. Shared pipeline publication advances independently of table parking. |
| Room is charged until it actually returns. | Use the existing bake slots and memory account. The GPU retirement door releases table bytes after the last submission. Selector policy governs priority and bias and reads the same account for room. |

## What the existing systems become

| System | Replacement and check |
|---|---|
| Routing and client composition | Route seat, window, camera and full-scene sky through one device registry. Keep an independently scoped scene with its proved delivery. Equivalent readers join the live entry. An endpoint scene keeps its source as readers come and go. A scoped scene still depends on the mirror supplying its frame and must be rebuilt if that mirror goes away. Check routed scene count, independent view indices, and image withdrawal after narrowing. |
| View demand, tier selection and bake order | Publish mapped display demand once. Reduce all observers to the measurements needed by each spatial group. Share its visibility, projected error and priority across tier choice, bake order and hole reports. Retire the tier board for views already sharing the scene. Check that adding equivalent cameras adds no per-group lane storage. |
| Far product demand | Attach far-tier work to the demanded destination and its own set of geometry inputs. Collect it at CPU completion. Other detail, field slices, and shared uploads cannot hold it. Release its claim, source mirror, and temporary work when its last request leaves. Check completion with unrelated bake work active and trace ownership through successive destinations, including a disabled host request. |
| Landing and replacement | The existing mesh library and region own the ticket and physical placement. A staged form or tier retains the previous draw until the successor has its words. Empty is a successful result and failure is a distinct outcome. Check the lowered-budget leg and retry when the account can supply room. |
| Bake, upload, and settled waits | Read the same milestones with the requirement for each consumer. Far preparation needs CPU results, drawing needs usable rows, and a settled capture needs current demanded rows. A parked retained image can satisfy display. Count failed first products separately from landed and empty products. Check the reported reason at each transition. |
| Content hold and change history | Read source and dresser revisions from their producers. A newer product revision invalidates the hold even with stationary cameras. Retain periodic capture for time-driven content. Check that a product publishes while the scene and eye stay still. |
| Table parking | Retire device tables through their existing submission fences, keep the scene and its tickets while demanded, and rebuild bindings on wake. Track in-flight bytes with the retirements that return them. Check glyphs and current generations after parking and returning. |
| Shading and specialization | Keep screen, decal and emitter slots local to the published frame and use visible demand to rank them. Keep interpreter fallback, the existing submission pins, and narrowly held loss evidence. Limit pending compilation and retained units. Check that two independent seats can see their visible glass under slot pressure. |
| Shader reload | The device publishes completed kernel batches once. Parked entries take the newest installed generation on wake. Bake plans use the generation they were built for and replacements stage alongside usable draws. Check two successive reloads while a destination is parked. |
| Indirect lighting | Probe lighting reads the immutable demand and static-geometry readiness from the scene. Use the static row journal for changes and preserve the frame's captured lighting publication and exposure. The probe-lighting lane owns placement and trace policy. Check that a live animated or glass product has no bearing on static convergence. |
| Bake admission | Keep the slot pool, dispatch client, and physical account. Residency supplies work priority and holds a ticket through the existing admission door. The bake-memory lane owns the account and overrun model. Check that a refusal changes the reported outcome and never counts as landed. |

## Bounds

- Retain registry entries only for live delivery routes, active preparation, or the existing bounded retirement window. Retire far claims with their last demand and keep the reusable disk product under the existing mesh-store eviction policy.
- Store active mapped observers once per scene. Keep fixed-size retained measurements per spatial group and service changes with the existing per-frame measurement budget. Match observer identity by source and cut. Use temporary projection storage proportional to observers rather than retained storage proportional to observers times groups.
- Keep one live attempt per content key and at most the current and staged representation for each replacement. Charge both through the existing host and device memory pools. When the account refuses overlap, keep drawing the current representation and let the selector lower other demand or wait for room.
- Use the graph's extent, recursion and feed limits for output. Use the bake scheduler's slot and readback limits for jobs. Bound queued shade compilation before starting units, and use the store's byte limits for retained products.
- Preserve fence-driven retirement for tables, placements and submission pins. Count pending table release only while its retirement owns the bytes.

## Readings that decide the change

1. Park a text-bearing routed world and confirm the park in `world.residency`. Apply two kernel reloads before reopening. Read `world.shaders.status`, wait for `world.wait residency`, and capture the same text. The reopened view binds its glyph atlas and uses the current geometry and kernel generations.
2. Walk the debug world's authored crossing route on the ordinary prewarmed player path. Inspect `world.nesting`, `world.residency`, `host.memory owners`, and the reason from `world.wait residency` after the route. A seat, window, and full-scene sky with equivalent delivery share the destination, while the route's image and controls remain seamless on the outward and return crossings.
3. Run the lowered-budget leg from the streaming and memory plan. Confirm an actual refusal and account retirement. Each presented frame keeps a usable coarse surface while the replacement is pending. A cold run can expose the same transitions independently of the normal-play verdict.
4. Inspect the gallery's existing portal exhibits after settling and boot the windowed Vulkan build. Read GPU resource diagnostics during replacement, reopening, and shutdown.
