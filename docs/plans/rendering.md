# Rendering

Remaining rendering packages, colour-conversion remainders, sky vocabulary, wallpaper-fold bounds and deferred hardware observations. Settled design lives in [rendering decisions](../decisions/rendering.md) and [the frame handbook](../rendering/sdf/handbook/frame-rendering.md).

## The RTX 2060's frame

Measure the prewarmed player build on the RTX 2060 at 1920×1080 (`table=rtx2060`, both backends, local and hosted authority) over the gallery benchmark route, reading `world.device-profile`, `world.quality`, `world.iteration`, `host.frames`, `world.gpu-timing`, `world.rates`, `host.memory` and a `gc-verbose` trace. Then attribute and cut the passes the reading names:

1. **Views pass:** capture register count, spills, occupancy and light walk alongside `surface` on the 2060; only re-enable `viewsRate.maxRate > 1` once tile rate selection reads the filter pass's edge distances.
2. **Resolve pass:** capture before changing; only build a compact render-resolution views-epilogue record (read via a 12×12 shared tile) if the capture shows live registers / per-output-pixel memory ops as the limiter rather than bandwidth.
3. **Shadows:** verify `world.residency` shadow GPU time stays under 2 ms/frame and `shadow-<entry>.static`/`.live` redraw only on light turn, cell cross or motion.

## Open packages

- **P14 — SDF pass package:** keep read-only package mesh caches separate from per-version writable install caches; fix scaled-primitive true-distance evaluation so non-uniformly scaled cutters do not fray surfaces ([decision](../decisions/engine-design.md#a-scaled-primitive-keeps-its-authored-surface-at-a-true-distance)); complete remaining bake quality, glass and routed-world checks in [open items](open-items.md#bake-detail).
- **Colour conversion remainder:**
  - *Incident exposure meter:* carry arriving light (`sdfLocalAdaptationGain`'s `incoming`) from views to an authored incident-metering mode (image metering stays neutral default) so snow and rock under the same sun settle within 0.1 EV.
  - *Enforce image-encoding joins:* add nits scale and applied exposure to `ImageColorEncoding` and refuse mismatched joins between linear-light windows and working-image consumers by name.
  - *Decode remaining constants:* decode working-image sky `disc`/`panorama` sources and display-referred constants (editor grid, unbound screen glass, curvature ink in `passes/sdf-light-stage.hlsli`).
  - *Verify across all view paths:* 18% grey card reads 118 ±3 codes across single, split, filmed screen, pane, bloomed and window views.
- **P15 — Temporal reconstruction:** scale jitter period (`SdfWorldPackage.TemporalPeriod`) with squared render-scale ratio (~14 at 0.75) instead of fixed 8; emit an ink lock bit from views so moving ink lines hold width without crawl ([ink](ink.md)); pair with [temporal packet](open-items.md#temporal-shimmer-and-cadence-flicker).
- **P18 — Sky and atmosphere:**
  - *Celestial bodies (`render.sky.bodies`):* discs, crescents and rings bound to named lights and illuminated by other bodies; delete sun-specific fallbacks (`WorldRenderSkyLayer.Disc`, `SdfSkyDisc.Light`, `worldSunDirection`, `SdfSunDirection`, `DefaultSunDirection`) once migrated.
  - *Infinity views:* verify `sky-portal` rotation-only projection and angular-rect rendering, enforce the infinity-view admission cap with named refusal and `world.budget` visibility, and verify live external sources against capture fill.
- **P19 — Wallpaper-fold neighbour bounds:** extend `SdfWallpaperFold` beyond the 4 continuous groups (`PMM`, `P4M`, `P3M1`, `P6M`) to all 17 groups by storing tight neighbour-content tile boxes in a side table and certifying CPU queries and bake lattices across cell walls and sector seams.
- **P20 — Visibility observations:** isolate the 1-code lit difference between frustum and occlusion culling; observe VRR at 60+ Hz (`world.target vrr`, `world.rates`); make `WorldViewGraphHost.Rates` rate camera views filmed onto in-world screens by their glass size as session views already do.

## Deferred to the end

Hardware-, display- and OS-only observations run once at qualification on both backends:

- **P1a:** windowed boot without a usable GPU driver exits 2 cleanly with render-root teardown.
- **P1b:** reference AMD devices and driver-initiated removal/recovery with peak device-local memory and timing.
- **P10 / sky / GI:** RTX 2060 player-build worst frame <16.7 ms at 1080p high.
- **P12b-4:** real camera feeding a screen on both backends.
- **P13b-4:** real Windows passthrough click into an editor and focus-return chord.
- **P15:** Steam Deck worst frame <22.2 ms at native resolution and high quality.
- **P16:** HDR swapchain colour space, ramp past SDR white, unclipped HDR desktop capture, UI at paper white; later: HDR calibration, Steam Deck OLED Linux HDR, PipeWire DMA-BUF and V4L2 producers.

---

[Plans](README.md) · [Frame budget](frame-budget.md) · [Decisions](../decisions/rendering.md)
