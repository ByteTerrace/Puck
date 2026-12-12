using Puck.SdfVm;
using Puck.SignedDistance;
using Puck.World.Authoring;
using Puck.World.Client;

namespace Puck.World;

public sealed partial class WorldRenderSettings {
    /// <summary>Builds the frame settings a world's document and its environment decide under a presenting session's
    /// levers: the far plane and shadow reach, the occlusion profile, the screens' standby, the indirect light's sources,
    /// gains, bounces, grid and budget, the shadow map and cascades, the reflections and surface quality, the ray hardware,
    /// the awaited work's share, the tone, the shade style and the shading programs. The one place a world's frame settings
    /// are derived from its document; each presenter adds only the members that are its own (its rates and gates, a
    /// nested view's levels and share).</summary>
    /// <param name="definition">The definition of the world the frame draws, whose render settings decide what no lever
    /// does.</param>
    /// <param name="environment">The world's environment resolved at the frame's presented tick.</param>
    /// <param name="levers">The presenting session's live levers, which decide a device's row (the shadow map, the
    /// reflections, the surface quality, the rays, the shadow texels, the indirect budget) and the overrides;
    /// <see langword="null"/> takes the world's own authored values.</param>
    /// <param name="indirectTier">The irradiance volume's tier the frame asks for.</param>
    /// <param name="shadeDefault">The default shading program the frame shades with, or <see langword="null"/> for
    /// none.</param>
    /// <returns>The frame settings.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static SdfFrameSettings FrameSettingsOf(WorldDefinition definition, in WorldResolvedEnvironment environment, WorldRenderSettings? levers, SdfIndirectTier indirectTier, SdfShadeProgram? shadeDefault) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        var render = definition.Render;

        return new SdfFrameSettings {
            // The far plane every march ends at (render.farDistance off the live definition, so a world.row.set render
            // lands on the next frame), or the engine's pinned default when unauthored.
            FarDistance = WorldRenderFarDistance.Resolve(defaults: render),
            ShadowCoverage = WorldRenderFarDistance.ResolveShadowCoverage(defaults: render),
            AmbientObscurance = (render.AmbientObscurance ?? default),
            ScreenStandby = (render.ScreenStandby?.Pack() ?? default),
            IndirectTier = indirectTier,
            RayQueries = (levers?.RayQueries ?? render.RayQueries),
            AwaitedWorkShare = (render.AwaitedWorkShare ?? 0f),
            DistantShadows = WorldRenderFarDistance.ResolveDistantShadows(authored: ((levers is { } distant) ? distant.DistantShadows : render.DistantShadows)),
            FarShadows = WorldRenderFarDistance.ResolveFarShadows(authored: ((levers is { } far) ? far.FarShadows : render.FarShadows)),
            ShadowTexels = ResolveShadowTexels(row: levers?.ShadowTexels),
            Tolerance = (levers?.ToleranceOf(render: render) ?? (render.Tolerance ?? SdfTolerance.Bound)),
            Reflections = ReflectionsOf(authored: ((levers is { } reflecting) ? reflecting.Reflections : render.Reflections), reference: (levers?.Reference ?? false)),
            SurfaceQuality = SurfaceOf(authored: ((levers is { } surfacing) ? surfacing.SurfaceQuality : render.Surface), reference: (levers?.Reference ?? false)),
            Parking = ((levers is { } parking) ? parking.Parking : render.Parking),
            IndirectSources = environment.Indirect.Gains.Sources,
            IndirectGains = environment.Indirect.Gains,
            IndirectBounces = environment.Indirect.Bounces,
            IndirectBudget = ResolveIndirectBudget(authored: environment.Indirect.Budget, row: levers?.IndirectBudget),
            IndirectLightingGrid = environment.Indirect.LightingGrid,
            IndirectWindow = environment.Indirect.Window,
            IndirectApply = environment.Indirect.Apply,
            Styled = ShadeStyleDocument.ResolveDefault(styled: render.Styled, shown: levers?.StyledOverride),
            Tone = ToneOf(render: render),
            ShadePrograms = (levers?.ShadePrograms ?? true),
            ShadeDefault = shadeDefault,
            ShadeDeclared = DeclaredShades(definition: definition),
        };
    }

    // A reference render keeps what a device's row chose to draw (reflections or none) and takes each budget's most.
    private static SdfScreenReflections? ReflectionsOf(SdfScreenReflections? authored, bool reference) =>
        ((reference && (authored is not null)) ? SdfScreenReflections.Reference : authored);
    private static SdfSurfaceQuality? SurfaceOf(SdfSurfaceQuality? authored, bool reference) =>
        (reference ? (authored ?? SdfSurfaceQuality.Default).AtReference() : authored);
}
