---
name: physics
description: >-
  Use when modifying Puck.Physics or WorldBody motion, fixed-point contact
  fields, sweeps, step-up/snap, rigid solving, strikes, gravity, or navigation.
  Not for SDF creation authoring.
---

# Physics

## Current terrain

| Area | Primary owners |
|---|---|
| Body motion & kits | `WorldBody` step in `Puck.World.Server` (`stepHeight`, `groundSnap`, `WorldBody.SweepContact`). |
| Static contact & cross-world seams | `IContactField`, `FixedStaticContactField`, `WorldColliderSet`, adjacency sweeps. |
| Rigid pairs & carried bodies | Fixed-point rigid solver, `FixedTwoBodyContact`, `FixedPairManifoldSlot`, `TwoBodyHandle`. |
| Strikes & spatial sensing | `FixedStrike`, `FixedStrikeContact`, `WorldPopulation.Strikes.cs` (`forEach: strikes()`), `FixedSpatialNeighborhood`. |
| Gravity, navigation, lattices | Kernels in `Puck.Physics`, with document compilation and state feeds in `Puck.World.Server`. |

## Simulation & geometry invariants

- **Pure kernels, caller policy:** Physics kernels return geometric answers; callers own mutation, policy, and authorization. Perception may drop candidates under budget; collision broadphase must never drop valid contacts.
- **Scale & skin parity:** Carry body scale through every query path. Static rigid contact uses `WorldBody.StaticContactVolumes` (with skin inset), whereas pair contacts and surface anchors use full shape. Read solid size from the active authority's arena after restore.
- **Round-contact witnesses & carried bodies:** Preserve round-contact core radii when emitting witnesses so the solver reconstructs separation from the moving core. Include prescribed motion from carried rigid bodies in pair manifolds.
- **Exact-touch boundary:** Overlap events must use the contact overlap predicate and handle exact-touch where dynamic overlap reports zero positive push.
- **Shared primitives:** Route moving sweeps through `WorldBody.SweepContact`, reuse shared `Puck.Maths` projections/bounds (`FixedSweepGrid`, `FixedColliderGrid`, `TryRoundPush`, `FixedOrientedBox`, `FixedVector3.LimitAlong`), and treat gravity/navigation workspaces as caller-owned mutable buffers.

## Verify

Run focused physics tests and verify live/headless via [world-operator](../world-operator/SKILL.md) using `body.where`, `body.motion`, `world.kits`, `world.collision.status`, `world.fields`, and `world.counters` (`physics.contact`, `physics.sweep`, `physics.bodies`). Exercise step-up/snap right at the authored height boundary and replay identical poses when comparing bounds changes. See [physics reference](../../../docs/reference/physics.md) and [maths reference](../../../docs/reference/maths.md).

## Route adjacent work

| Skill | Use when the task involves |
|---|---|
| [puck-world](../puck-world/SKILL.md) | Body authority, world transfers, and server tick wiring. |
| [world-operator](../world-operator/SKILL.md) | Running Worlds, `puck motion`, `puck sweep`, and `puck reach`. |
| [sdf-authoring](../sdf-authoring/SKILL.md) | Creation geometry and contact vs. detail admission. |
| [input](../input/SKILL.md) | Actions and modes driving motion kits. |
