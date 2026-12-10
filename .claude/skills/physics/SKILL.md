---
name: physics
description: "Maps Puck motion, contact, the body step, sweeps, step-up and snap, rigid solving, tethers, gravity, navigation, and field lattices."
---

# Physics

| Task | Start here |
|---|---|
| Walk, jump, step up or snap to ground | The motion program and `WorldBody` step in Server. Follow the authored kit's `stepHeight` and `groundSnap` into the contact field. |
| Query static geometry or move across a seam | `IContactField`, `FixedStaticContactField`, `WorldColliderSet` and the adjacency sweep. The world's field owns its query and result. |
| Solve a rigid pair or a carried body | The fixed-point rigid solver, `FixedTwoBodyContact`, `FixedPairManifoldSlot` and `TwoBodyHandle`. |
| Report where a strike meets a body | `FixedStrike` (its path law and predicted sweep), `FixedStrikeContact` and the population's strike stage (`WorldPopulation.Strikes.cs`), read by rules through `forEach: strikes()`. The stage is the one writer of the meetings. |
| Sense overlap or neighborhood | Follow the contact overlap kernel for events. `FixedSpatialNeighborhood` supplies budgeted perception. |
| Query gravity, navigation or lattices | Their kernels in `Puck.Physics`, with document compilation and state feeds in World. |

## Contracts that bite

- Kernels return geometric results. The caller owns policy, mutation and authorization. Perception can drop candidates within a budget. Collision broadphase must preserve them.
- Preserve the body's scale on every query path. Static rigid contact uses `WorldBody.StaticContactVolumes` with the skin inset. Pair contacts and surface anchors use the full shape. Follow the current authority's arena for solid size after restore.
- Preserve round-contact core radii when producing witnesses. The solver rebuilds separation from the moving core. Carried rigid bodies contribute prescribed motion to their pair manifolds.
- Use the contact overlap predicate for overlap events. Exercise the exact-touch boundary, where the dynamic overlap query reports no positive push.
- One mechanism per question: the rigid solver, `FixedSweepGrid`, `FixedColliderGrid`, `TryRoundPush`, `FixedOrientedBox` and `FixedVector3.LimitAlong`. Every moving sweep goes through `WorldBody.SweepContact`.
- Reuse the shared Maths projections and directed bounds. Gravity and navigation workspaces are mutable and belong to their callers.

## Verify

Use the owning physics lab. Read contact and motion with `body.where`, `body.motion`, `world.kits`, `world.collision.status`, `world.fields`, the contact diagnostics and the `physics.contact`, `physics.sweep` and `physics.bodies` counters (`world.counters <source>`). [Physics reference](../../../docs/reference/physics.md). For a bounds change, replay the same poses before comparing work. For step-up or ground snap, exercise the same authored kit at the edge of the permitted height. [Labs](../../../worlds/debug/labs/README.md)

## Route adjacent work

| Skill | For |
|---|---|
| [puck-world](../puck-world/SKILL.md) | Body authority, crossings and live runs. |
| [sdf-authoring](../sdf-authoring/SKILL.md) | Contact admission for authored creations. |
| [maths-usage](../maths-usage/SKILL.md) | Fixed-point arithmetic and bounds. |
| [input](../input/SKILL.md) | Actions and modes consumed by motion. |
