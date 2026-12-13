# Procedural rigs, IK effectors, and runtime attachments

Presentation-only animation and runtime composition for `puck.creation.v2` (`CreationDocument`, `Puck.World.Authoring`). Never alters physics colliders or deterministic simulation.

## Procedural rigs (`drivers`, `swings`, `slides`)

- **Ordered drivers (`drivers`, max 16):** Each declares a `signal` (`planarTravel`, `travel`, `time`, `speed`, `verticalSpeed`, `turnRate`, `travelDirection`, `lateralAcceleration`, `forwardAcceleration`, `state.<row>[.<key>]`, or an earlier `driver.<name>`), `cadence`, optional `when` gate (up to 4 tokens from `BodyFacts`, `moving`, `still`, `always`—never combine `moving` + `still`), and exponential easing time constants (`blendInSeconds` / `blendOutSeconds`, default `0.15 s`). Placed creations with drivers run in the animated pool using root pose / time / shared state, with no body facts, noise, distribution, or mirror facets.
- **Curves & second-order dynamics:** Modulate earlier drivers via `cadenceBy` / `weightBy` (`curves` rows must be drawn strictly left-to-right toward `+X`, no straight slanted fixed-point chords) or add overshoot/lag on setting drivers via `dynamics` (`"dynamics": "body-turn"`).
- **Joints (`swings` max 8, `slides` max 4) & parent chains:** Combine `(phase, weight)` via `wave`: `sine` (default), `constant` (blended pose), `halfSine`, `linear`, or `curve:<row>`. `parent` must name an earlier-declared shape (acyclic). A `domain`-bearing shape admits `parent` (to ride a frame) but refuses its own `swings`/`slides`/`frames`/`effectors`/`partDynamics`.

## Inverse kinematics (`effectors`)

- **Chains & solvers (`CreationRig.Effectors`):** Name root→tip descending bones in `chain` plus `tip`. Two-bone chains solve analytically in the driver-posed bend plane; 3–8 bones sweep via CCD up to `WorldEffectorSolver.ReachedTolerance`. A joint pivot comes from the bone's first swing pivot, explicit `joint`, or its position.
- **Targets & foot planting:** `target.kind` is `surface` (marches client static solid placements only—ignores bodies and render-only placements), `body` (`index` + `offset`), or `state` (`[x, y, z]` cell). Use `plant` (`driver`, `window`, `swingWeight`, `replant: { distance, seconds, height }`) to lock ground contact and avoid foot sliding, and `align` (`[0, 1]`) to flatten soles to surface normals.
- **Inspect:** Run `body.rig [body]` in console to read live driver phases/weights, `planted=yes|no|stepping`, target world coordinates, and surface-align normals.

## Runtime attachments & colorways (`attachesTo`)

- **Allowed attachment content:** Declare `attachesTo: "<baseId>"` and include only `schema`, `name`, `shapes`, `drivers`, `volumes`, `frames`, `paletteAttach`, and `colors`. Attachments append after base entries and may `parent` onto base shapes or reference base drivers (disjoint shape/driver/frame/group names between base and mutually combinable choices, validated across all reachable register combinations by `WorldDefinitionValidator.ValidateLookAttachments`).
- **Palette overrides & zero-bake colorways:** Through `paletteAttach`, layer extra `paints` on any base slot (`{ slot, paints [...] }`) or swap the full slot (`{ slot, define {...} }`) **only if the base marks that slot `open: true`**. Declare base named colors (`colors`) and reference `"@<name>"` across materials/paints; colorway-only attachments keep `WorldPrototype.FieldKey` identical and restyle in place with zero mesh rebakes.
- **Runtime path:** Look `attachments` bind `bodyState` registers to `cases` (`WorldPopulation.WearBody` → `EntitySnapshot.Wears` → `WorldBodyStampCensus` → off-thread `WorldLookCompositions` / `CreationAttachments.Compose`). Test combinations offline with `puck creation stats --prototype <base> --choose <reg>=<val>` and inspect `worlds/debug/labs/attachments.puck`.
