# Materials, paints, surface text, glass, and volumes

All properties below are presentation-only shading or participating media (`SdfMaterial`, `CreationDocument`, `VolumeDocument`) and never affect contact geometry.

## Materials, paints, and stylization

- **PBR & soft optics (`SdfMaterial`):** Set linear non-negative `Albedo`, `Specular`, `Roughness`, `Metal`, `Coat`, `Sheen`, physical `Emissive` (nits), `EmissiveLane` (`SdfLanes`), `EmissiveAdaptation` (`[0, 1]`), `Wrap`, `Soften`, `Fill`, `Bleed`, `Receive`, `CastsNoShadow`, `Weathering`, and `Inset`.
- **Vector surface `Paints` (max 32 per slot):** Evaluated analytically per pixel in the `views` pass with zero distance-field cost or mesh rebakes (`SdfPaint`, `SdfPaintRepeat`). Always bind `parent` / `Slot` on rigged creations to the moving limb's own shape/slot—an unparented root paint stops intersecting a swung limb. Supported primitives exclude `Path`, `Glyph`, `SampledRegion`, and `ScreenSlab`.
- **Surface & math `text` paints:** Author dynamic or state-driven lettering on lit solids via `PalettePaintTextDocument` (dirty-tracked templates, uniform grid lookup, `math: true` with `@formula`, `@value`, `@select`, `@meaning`, `@color`, inspected via `world.texts`). Use `GlyphDecal` on `ScreenSlab` for dense emissive screen reading, and 3D `Glyph` only for silhouetted/engraved solids.
- **Cel & ink (`worlds/standard/styles.puck`, `shading.puck`, `ink.puck`):** Compose `celMaterial`, `celHatched`, `celPaint`, or runtime `styleSelect` atop base materials; toggle live with `world.styled on|off|toggle` and `world.shade programs|layers`.
- **Analytic `occlusion` proxies (`worlds/standard/occlusion.puck`):** Ground moving characters and range-light shadows (point/spot/line/face lights, never directional cascades) via compact 80-byte proxies; inspect live via `world.occluders`.
- **Transmissive `glass` & `flow`:** Keep `glass` shapes in glass-only bake groups (`ior`, `depth`, `roughness`, `scatter`/`scattering`, `contactReach`, `shadowDensity`, `castsColor`)—mixed opaque/glass groups fall back to opaque shading. Animate `flow` / `flowBend` via live world lanes ([scatter-flow lab](../../../../worlds/debug/labs/scatter-flow.puck)).

## Bounded volumes (`volumes[]`)

`volumes` declare up to `SdfProgramBuilder.MaxVolumes` (`64`) presentation-only participating-media boxes per live frame (`SdfWorldTables.HeldVolumesOf`), prioritized near views with `SdfMeshDemand.HeldShare` hysteresis (inspect via `world.budget`). Setting `intensityLane` to a lane `<= 0` disables a volume at zero table cost.

- **`flow`:** Advected column traveling from its box's **+Y face toward −Y** (`axis` length, `width` mouth radius, `spread` end ratio, `fade` power, `noiseScale`, `noiseDepth`). Place box center `0.5 * axis` past the mouth with −Y pointing outward; flipping it sends the plume backward inside the solid.
- **`cloud`:** Smooth ellipsoidal 3D noise volume (`coverage`, `softness`).
- **Common fields:** Required `kind` (`"flow"`|`"cloud"`), `position`, `rotation`, positive `halfExtent`, `ramp` (1–4 `{ density, color }` stops strictly increasing in `[0, 1]`), plus optional `parent`, `steps` (`[8, 64]`), `speed`, `seed`, `intensity`, `extinction`, `scatter`, `phase` (`(-1, 1)`), `pulseAmplitude`, `pulseFrequency`, `enabled`. Full contract: [Bounded volumes](../../../../docs/rendering/sdf/authoring-scenes.md#bounded-volumes-add-fire-smoke-and-clouds) and `VolumeDocument`.
