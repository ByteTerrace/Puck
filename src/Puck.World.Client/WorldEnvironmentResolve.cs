using System.Numerics;
using Puck.Hosting;
using Puck.Maths;
using Puck.SignedDistance;
using Puck.SdfVm;

namespace Puck.World.Client;

/// <summary>
/// Resolves a definition's environment for a frame: <c>render.lighting</c>, <c>render.sky</c>, <c>render.atmosphere</c>
/// and <c>render.environment</c> written into the frame's <see cref="SdfLights"/> and <see cref="SdfSky"/> (the atmosphere
/// as <see cref="SdfSky.Atmosphere"/>), every value read
/// through the client's
/// <see cref="WorldStateMirror"/>, the one binding path: a literal as authored, a binding as its slot presents it, and
/// keys at their clock's presented phase (<see cref="WorldKeyResolver"/>). A keyed section is expanded once per
/// definition revision (<see cref="WorldRenderKeys.Expand(WorldRenderSky)"/>), so a section key resolves as the value
/// keys it lands in. Each cloud rate and the star twinkle's rate are integrated to the presented tick
/// (<see cref="WorldStateMirror.Integrate(in BindableScalar, double)"/>), keyed or literal, so the environment carries
/// offsets and a phase that never jump where a key changes a rate.
/// The same bindings resolve <c>render.indirect</c>'s source gains and receiver application controls.
/// <para>
/// The environment re-resolves only when its definition moves, a slot one of its bindings or state clocks reads
/// moves; every other frame copies the last resolution, and <see cref="Resolutions"/> counts the ones it made. When only the
/// presented tick moves, the literal rates the sky integrates (a cloud layer's drift, shear and spin, the star twinkle's
/// phase) are integrated again in place, which is not a resolution. A point light's anchor is resolved fresh
/// every frame.
/// </para>
/// </summary>
public sealed partial class WorldEnvironmentResolve : IDisposable {
    private static readonly SdfLights Empty = new();
    private static readonly SdfSky EmptySky = new();
    // How many of its radii an occluder row darkens out to.
    private const float OccluderRowReachRadii = 3f;
    private readonly List<(int Slot, double Value)> m_bound = [];
    private readonly WorldClockReads m_clocks = new();
    // The literal rates the last resolution wrote into the stack, which a moved presented tick advances in place.
    private readonly List<LiveIntegral> m_integrals = [];
    // The literal rates the layer being written has integrated so far, which WriteLayer files under the layer's index.
    private readonly List<LiveIntegral> m_layerIntegrals = [];

    private readonly WorldValueDomainGuard m_domains;

    private readonly SdfLights[] m_outputLights = [new SdfLights(), new SdfLights()];
    private readonly SdfSky[] m_outputSky = [new SdfSky(), new SdfSky()];
    private readonly SdfLights m_resolvedLights = new();
    private readonly SdfSky m_resolvedSky = new();
    // The occluders render.lighting's occluder rows author, each with the anchor it rides (null for none), and the two
    // tables the resolutions hand out in turn, as the lights are.
    private readonly SdfOccluders m_resolvedOccluders = new();
    private readonly List<WorldAnchor?> m_occluderAnchors = [];
    private readonly SdfOccluders[] m_outputOccluders = [new SdfOccluders(), new SdfOccluders()];

    private WorldDefinition? m_definition;
    private int m_generation;
    private WorldRenderLighting? m_lighting;
    private WorldStateMirror? m_mirror;
    private int m_outputIndex;
    private int m_resolutions;
    private int m_resolvedAt;

    private int m_revision = -1;

    private WorldRenderSky? m_sky;
    private WorldSkyAudition? m_layers;
    private int m_layersRevision;
    // The particles the last full resolution shared out among the emitters (SdfParticleQuality.Budget).
    private int m_particleBudget = SdfParticles.MaxParticles;

    // Each expanded layer's label (WorldSkyLayers.LabelsOf), and where the last resolution wrote it in the stack.
    private string?[] m_skyLabels = [];
    private int[] m_skyLayerIndex = [];

    private PresentedTick m_tick;
    private IReadOnlyList<SdfParticleEmitter> m_particles = [];
    private SdfExposure m_exposure = SdfExposure.Default;
    private Vector4 m_lanes;

    /// <summary>Initializes a new instance of the <see cref="WorldEnvironmentResolve"/> class.</summary>
    /// <param name="domains">The guard that holds the last valid value of a bound value and reports its transitions.</param>
    public WorldEnvironmentResolve(WorldValueDomainGuard domains) => m_domains = (domains ?? throw new ArgumentNullException(paramName: nameof(domains)));

    private enum LiveField { Drift, Shear, Spin, Twinkle }

    // A literal rate a sky layer's record carries as an integral, with the rate itself, so the integral is taken again at
    // another presented tick without the document read. Layer is the stack index once WriteLayer has filed it.
    private readonly record struct LiveIntegral(LiveField Field, int Layer, double Modulus, BindableScalar Scalar, BindableVector2 Vector);

    /// <summary>Gets how many times this resolver has resolved the environment rather than copying its last
    /// resolution.</summary>
    public int Resolutions => m_resolutions;

    /// <summary>Resolves this frame's lights and sky. The returned instances are reused every other call; a consumer
    /// that must hold them across frames copies them.</summary>
    /// <param name="definition">The live definition.</param>
    /// <param name="revision">The definition revision; a keyed section is expanded once per revision.</param>
    /// <param name="mirror">The state mirror every binding and keyed value reads through.</param>
    /// <param name="resolveLightAnchor">Resolves a positional light anchor to its current pose. Missing targets
    /// return null and disable the light for this frame.</param>
    /// <param name="shadows">The live policy, or the definition's boot policy.</param>
    /// <param name="shadowSelection">A session's complete delivered selection, or this resolver's own subscription.</param>
    /// <param name="skyQuality">The sky's quality tier (<c>world.sky-quality</c>), or <see langword="null"/> for the
    /// definition's boot tier (<c>render.skyQuality</c>).</param>
    /// <param name="layers">Session-only solo and mute controls for the authored sky rows. Atmosphere remains separate.</param>
    /// <param name="particleBudget">The most particles the frame's emitters generate together in a view (the device's
    /// <see cref="SdfParticleQuality.Budget"/>), or <see langword="null"/> for <see cref="SdfParticles.MaxParticles"/>.</param>
    /// <returns>The lights, sky and immutable indirect controls.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> or <paramref name="mirror"/> is
    /// <see langword="null"/>.</exception>
    public WorldResolvedEnvironment Resolve(WorldDefinition definition, int revision, WorldStateMirror mirror, Func<WorldAnchor, SdfAnchor?>? resolveLightAnchor = null, WorldShadowSettings? shadows = null, WorldShadowSelection? shadowSelection = null, SdfSkyTier? skyQuality = null, WorldSkyAudition? layers = null, int? particleBudget = null) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: mirror);

        var moved = false;
        var lightingMoved = false;

        // The lights are the render section's and its creations' (WorldCreationLights), so a delivery that hands over the
        // same lights (a state write, a response swap that only moves which creation a row shows) keeps them; the
        // delivery still writes the environment again below.
        if (!ReferenceEquals(objA: definition, objB: m_definition)) {
            var lighting = WorldCreationLights.Expand(definition: definition);

            if (!SameLighting(left: lighting, right: m_lighting)) {
                m_lighting = lighting;
                m_sources = SourcesOf(lighting: m_lighting);
                lightingMoved = true;
            }
        }
        if (!ReferenceEquals(
            objA: definition.Render,
            objB: m_definition?.Render
        )) {
            m_sky = WorldRenderKeys.Expand(sky: definition.Render.Sky);
            m_skyLabels = WorldSkyLayers.LabelsOf(layers: (m_sky?.Layers ?? []));
        }
        if ((revision != m_revision) || !ReferenceEquals(objA: definition, objB: m_definition)) {
            moved = (revision != m_revision) || lightingMoved || !ReferenceEquals(objA: definition.Render, objB: m_definition?.Render);
            m_definition = definition;
            m_revision = revision;
        }

        var budget = Math.Clamp(value: (particleBudget ?? SdfParticles.MaxParticles), min: SdfParticleQuality.MinBudget, max: SdfParticles.MaxParticles);

        if (
            moved || (budget != m_particleBudget) || !ReferenceEquals(objA: layers, objB: m_layers) || ((layers?.Revision ?? 0) != m_layersRevision) ||
            !ReferenceEquals(
            objA: mirror,
            objB: m_mirror
        ) ||
            (mirror.Generation != m_generation) ||
            m_clocks.Moved(mirror: mirror) ||
            BoundSlotMoved(mirror: mirror)
        ) {
            m_particleBudget = budget;
            ResolveAgain(definition: definition, layers: layers, mirror: mirror);
        } else if ((m_integrals.Count > 0) && (mirror.Presented != m_tick)) {
            AdvanceIntegrals(mirror: mirror);
            m_tick = mirror.Presented;
        }

        PrepareShadows(mirror, (shadows ?? WorldShadowSettings.From(render: definition.Render)), shadowSelection);

        var lights = m_outputLights[m_outputIndex];
        var sky = m_outputSky[m_outputIndex];
        var occluders = m_outputOccluders[m_outputIndex];

        m_outputIndex ^= 1;
        lights.CopyFrom(source: m_resolvedLights);
        sky.CopyFrom(source: m_resolvedSky);
        sky.Quality = (skyQuality ?? WorldSkyLayers.TierOf(tier: definition.Render.SkyQuality));
        ApplyAnchors(
            definition: definition,
            lighting: m_lighting,
            output: lights,
            resolveLightAnchor: resolveLightAnchor
        );
        ApplyOccluderAnchors(output: occluders, resolveLightAnchor: resolveLightAnchor);

        ApplyShadows(lights: lights, mirror: mirror);
        ApplyDiscLight(lights: lights, sky: sky);
        ApplySources(lights: lights, mirror: mirror, sky: sky);
        return new WorldResolvedEnvironment(Indirect: m_indirect, Lights: lights, Sky: sky, Exposure: m_exposure, Lanes: m_lanes) { Occluders = occluders, Particles = m_particles };
    }
    // An occluder row's place among the lights, which lights nothing (its pinned light's weight is zero), and its sphere,
    // which joins the occluders: the old row's radius and weight, darkening out to three of its radii.
    private SdfLight OccluderRow(WorldRenderLight.Occluder occluder, SdfLight pinned, WorldStateMirror mirror, in WorldValueSite lightSite) {
        var radius = Scalar(fallback: 1f, field: WorldValueFields.OccluderRadius, mirror: mirror, scalar: occluder.Radius, site: lightSite);
        var weight = Scalar(fallback: 0f, field: WorldValueFields.OccluderWeight, mirror: mirror, scalar: occluder.Weight, site: lightSite);

        if (m_resolvedOccluders.TryAdd(occluder: new SdfOccluder {
            Center = Position(fallback: Vector3.Zero, mirror: mirror, position: occluder.Position),
            Radius = radius,
            Reach = (OccluderRowReachRadii * radius),
            Shadow = weight,
            Shape = SdfOccluderShape.Sphere,
            Strength = weight,
        })) {
            m_occluderAnchors.Add(item: occluder.Anchor);
        }

        return pinned;
    }
    // The authored occluders, each anchored one riding its anchor's pose this frame, or dropped where the anchor resolves
    // nothing, as an anchored light goes dark.
    private void ApplyOccluderAnchors(SdfOccluders output, Func<WorldAnchor, SdfAnchor?>? resolveLightAnchor) {
        output.Clear();
        for (var index = 0; (index < m_resolvedOccluders.Count); index++) {
            var occluder = m_resolvedOccluders[index];

            if (m_occluderAnchors[index] is { } anchor) {
                if (resolveLightAnchor?.Invoke(anchor) is not { } pose) {
                    continue;
                }

                occluder = occluder.Placed(orientation: pose.Orientation, position: pose.Position, scale: 1f);
            }

            _ = output.TryAdd(occluder: in occluder, source: AuthoredOccluderSource);
        }
    }
    // The source an authored render.lighting occluder row reads as in a read-back (SdfOccluders.SourceOf).
    private const string AuthoredOccluderSource = "render.lighting occluder";

    // Two lighting sections that light alike: the same section, or sections whose members and lights compare equal, as a
    // definition rebuilt around the same render section and prototypes composes them.
    private static bool SameLighting(WorldRenderLighting? left, WorldRenderLighting? right) => (
        ReferenceEquals(objA: left, objB: right) ||
        ((left is not null) && (right is not null) &&
        (left with { Lights = null }).Equals(other: (right with { Lights = null })) &&
        (left.Lights ?? []).SequenceEqual(second: (right.Lights ?? [])))
    );
    // The full resolution, apart from Resolve so that the closure over the exposure's mirror is built only when one runs.
    private void ResolveAgain(WorldDefinition definition, WorldSkyAudition? layers, WorldStateMirror mirror) {
        m_mirror = mirror;
        m_layers = layers;
        m_layersRevision = (layers?.Revision ?? 0);
        m_bound.Clear();
        m_clocks.Clear();
        m_integrals.Clear();
        Write(
            atmosphere: definition.Render.Atmosphere,
            environment: definition.Render.Environment,
            exposure: WorldRenderExposure.Resolve(exposure: definition.Render.Exposure),
            lighting: m_lighting,
            mirror: mirror,
            sky: m_sky
        );
        WriteIndirect(mirror, definition.Render.Indirect);
        m_lanes = Lanes(mirror: mirror, lanes: definition.Render.Lanes);
        m_particles = Particles(mirror: mirror, emitters: definition.Render.Particles);
        m_exposure = WorldRenderExposure.Held(
            exposure: definition.Render.Exposure,
            state: (Resolver: this, Mirror: mirror),
            value: static (state, scalar, field) => state.Resolver.Scalar(
                fallback: 0f,
                field: field,
                mirror: state.Mirror,
                scalar: scalar,
                site: new WorldValueSite(Index: 0, Section: "render.exposure")
            ),
            hold: Scalar(
                fallback: 0f,
                field: WorldValueFields.ExposureHold,
                mirror: mirror,
                scalar: definition.Render.Exposure?.Hold,
                site: new WorldValueSite(Index: 0, Section: "render.exposure")
            )
        );
        m_generation = mirror.Generation;
        m_resolvedAt = mirror.Revision;
        m_tick = mirror.Presented;
        m_resolutions++;
    }
    // The world's render lanes (render.lanes), each resolved through the one binding path; a missing entry reads zero.
    private Vector4 Lanes(WorldStateMirror mirror, IReadOnlyList<WorldRenderLane>? lanes) {
        if (lanes is null) { return Vector4.Zero; }
        Span<float> values = stackalloc float[WorldRenderDefaults.MaxLanes];

        for (var index = 0; (index < Math.Min(val1: lanes.Count, val2: values.Length)); index++) {
            values[index] = Scalar(fallback: 0f, field: WorldValueFields.RenderLane, mirror: mirror, scalar: lanes[index].Value, site: new WorldValueSite(Index: index, Section: "render.lanes"));
        }

        return new Vector4(x: values[0], y: values[1], z: values[2], w: values[3]);
    }

    // The world's particle emitters (render.particles), each bindable resolved through the one binding path. The frame's
    // particles, the device's budget (m_particleBudget), are shared out by need: an emitter that wants no more than an
    // even share of what is left takes what it
    // wants, and the rest split what remains. One held to less keeps its density in a smaller cell about each view, or,
    // anchored, keeps its cell at a lower density. The list the last resolution published is kept while every emitter
    // resolves as it did, so the frame's sampled table stands.
    // An emitter's particle program: the compiled program, which authors a particle phase, or none for the engine's
    // response. The validator refuses a `shade` that does not compile or authors no particle phase
    // (WorldDefinitionValidator's render particles), so a live world reaches neither.
    private static SdfShadeProgram? ParticleProgram(Puck.World.Authoring.ShadeReference? shade) =>
        ((WorldRenderSettings.CompileShade(shade: shade) is { } program) && program.Authors(phase: SdfShadePhase.Particle)) ? program : null;
    private IReadOnlyList<SdfParticleEmitter> Particles(WorldStateMirror mirror, IReadOnlyList<WorldRenderParticles>? emitters) {
        if (emitters is not { Count: > 0 }) { return []; }

        var resolved = new SdfParticleEmitter[Math.Min(val1: emitters.Count, val2: SdfParticleEmitter.MaxEmitters)];
        Span<double> wants = stackalloc double[resolved.Length];
        Span<double> grants = stackalloc double[resolved.Length];

        for (var index = 0; (index < resolved.Length); index++) {
            var half = emitters[index].Extent.Value;

            wants[index] = (((double)Scalar(fallback: 0f, field: WorldValueFields.ParticleDensity, mirror: mirror, scalar: emitters[index].Density, site: new WorldValueSite(Index: index, Section: "render.particles"))) * 8d * half.X * half.Y * half.Z);
            grants[index] = -1d;
        }

        var left = ((double)m_particleBudget);
        var open = resolved.Length;

        // Each round grants every emitter that fits an even share of what is left; a round that grants none leaves only
        // emitters that want more than the share, which then take it.
        for (var granted = true; (granted && (open > 0));) {
            var share = (left / open);

            granted = false;
            for (var index = 0; (index < resolved.Length); index++) {
                if ((grants[index] >= 0d) || (wants[index] > share)) { continue; }
                grants[index] = Math.Max(val1: wants[index], val2: 0d);
                left -= grants[index];
                open--;
                granted = true;
            }
        }
        for (var index = 0; (index < resolved.Length); index++) {
            if (grants[index] < 0d) { grants[index] = (left / open); }
        }

        for (var index = 0; (index < resolved.Length); index++) {
            var emitter = emitters[index];
            var site = new WorldValueSite(Index: index, Section: "render.particles");
            var half = emitter.Extent.Value;
            var wanted = grants[index];

            if ((wanted < wants[index]) && (emitter.At is null)) { half *= ((float)Math.Cbrt(d: (wanted / wants[index]))); }
            resolved[index] = new SdfParticleEmitter {
                Accelerates = emitter.Accelerates,
                Anchor = emitter.At?.Value,
                Count = ((int)Math.Round(a: wanted)),
                Emission = (Rgb(color: emitter.Emission, fallback: Vector3.One, mirror: mirror) * Scalar(fallback: 0f, field: WorldValueFields.ParticleLuminance, mirror: mirror, scalar: emitter.Luminance, site: site)),
                Exposure = emitter.Exposure,
                Burst = ((emitter.Burst is { } burst) ? new SdfParticleBurst(Count: burst.Count, Gravity: burst.Gravity, Life: burst.Life, Lift: burst.Lift, Speed: burst.Speed) : default),
                Fade = emitter.Fade,
                HalfExtent = half,
                // The shelter spans the authored cell about the eye, the farthest a particle of it stands, so it holds while
                // the drawn cell shrinks under the budget.
                Landing = ((emitter.Lands is { } lands) ? new SdfParticleLanding(Texels: lands.Texels, Reach: emitter.Extent.Value.Length()) : default),
                Phase = emitter.Phase,
                Scatter = Rgb(color: emitter.Scatter, fallback: Vector3.Zero, mirror: mirror),
                Seed = emitter.Seed,
                Yaw = (float.IsFinite(f: emitter.Yaw) ? (emitter.Yaw * (MathF.PI / 180f)) : 0f),
                Program = ParticleProgram(shade: emitter.Shade),
                SpeedSpread = emitter.SpeedSpread,
                Velocity = (emitter.Velocity?.Value ?? Vector3.Zero),
                Width = emitter.Width,
            };
        }

        return (m_particles.SequenceEqual(second: resolved) ? m_particles : resolved);
    }

    internal static WorldAnchor? RangedAnchor(WorldRenderLight light) => light switch {
        WorldRenderLight.Point point => point.Anchor,
        WorldRenderLight.Spot spot => spot.Anchor,
        WorldRenderLight.Tube tube => tube.Anchor,
        _ => null
    };
    // A point light's anchor rides the live dynamic-transform slot every call, never the cached resolution: an anchored
    // placement's pool slot can differ from frame to frame independently of the definition. A light anchored to the
    // root of a row whose root never moves (no body carries it, it neither turns nor shifts: WorldPlacement.MovesRoot)
    // stands where the document puts that row, so it is static as an unanchored light is (SdfLight.IsTraced): a group of
    // fixtures placed under one root placement is traced and occluded wherever the root stands. A light on a turning
    // row moves every frame, so tracing it would owe the irradiance volume a relight of every probe it reaches each
    // frame; it lights as an untraced light does.
    private static void ApplyAnchors(WorldDefinition definition, SdfLights output, WorldRenderLighting? lighting, Func<WorldAnchor, SdfAnchor?>? resolveLightAnchor) {
        if (lighting?.Lights is not { } lights) {
            return;
        }

        var count = Math.Min(
            val1: lights.Count,
            val2: output.Count
        );

        for (var index = 0; (index < count); index++) {
            var anchor = RangedAnchor(lights[index]);

            if (anchor is null) {
                continue;
            }

            var pose = resolveLightAnchor?.Invoke(anchor);
            var light = output[index];
            var standing = (
                (anchor is WorldAnchor.Placement { ShapeId: null } placed) &&
                light.IsRanged &&
                (WorldDefinitionRows.FindPlacement(placements: definition.Placements, id: placed.PlacementId) is { MovesRoot: false, Inhabit: null, Deal: null })
            );

            // An anchored spot's aim, and an anchored tube's half segment, turn with its anchor, as its position does.
            output.Set(
                index: index,
                light: ((pose is { } frame)
                    ? Scaled(light: light, scale: frame.FrameScale) with {
                        DynamicSlot = SdfProgram.NoDynamicTransformSlot,
                        Direction = (frame.Position + Vector3.Transform(
                            (light.Direction * frame.FrameScale),
                            frame.Orientation
                        )),
                        Shadows = (standing ? 1u : light.Shadows),
                        SpotAxis = Vector3.Transform((light.Kind == SdfLightKind.Line) ? (light.SpotAxis * frame.FrameScale) : light.SpotAxis, frame.Orientation),
                    }
                    : light with { DynamicSlot = SdfProgram.NoDynamicTransformSlot, Weight = 0f })
            );
        }
    }
    // A ranged light anchored in a frame of scale s, as the frame scales everything in it: its range and a tube's radius
    // by s, and its intensity so that a point s times as far takes the illuminance the unscaled light gives, by s² for a
    // point or spot (E = I / d²) and by s for a tube, whose length grows with it (E ∝ I·L / d²). The ranges RangeOf and
    // LineRangeOf give the scaled intensities are the scaled ranges, so the light reads the same at every scale.
    private static SdfLight Scaled(SdfLight light, float scale) => ((scale == 1f) ? light : light.Kind switch {
        SdfLightKind.Point => light with { Param = (light.Param * scale), Weight = (light.Weight * scale * scale) },
        SdfLightKind.Line => light with { Param = (light.Param * scale), SpotOffset = (light.SpotOffset * scale), Weight = (light.Weight * scale) },
        _ => light,
    });
    // The directional light of a name (a disc's `follows`), or -1 when the section carries none, which draws no disc.
    private int NamedDirectional(string name) {
        if (m_lighting?.Lights is { } lights) {
            for (var index = 0; (index < lights.Count); index++) {
                if ((lights[index] is WorldRenderLight.Directional) && string.Equals(a: lights[index].LightName, b: name, comparisonType: StringComparison.Ordinal)) {
                    return index;
                }
            }
        }

        return -1;
    }
    private static int FirstDirectional(SdfLights lights) {
        for (var index = 0; (index < lights.Count); index++) {
            if (lights[index].Kind == SdfLightKind.Directional) {
                return index;
            }
        }

        return -1;
    }
    private static SdfLight PinnedLight(WorldRenderLight light) => (light switch {
        WorldRenderLight.Directional => new SdfLight(
            Kind: SdfLightKind.Directional,
            Direction: SdfLights.DefaultSunDirection,
            Color: Vector3.One,
            Weight: SdfPhotometry.DirectionalWeight(lux: SdfLights.DefaultSunIlluminance),
            Param: 0f,
            Shadows: false
        ),
        WorldRenderLight.Occluder => new SdfLight(
            Kind: SdfLightKind.Occluder,
            Direction: Vector3.Zero,
            Color: Vector3.Zero,
            Weight: 0f,
            Param: 1f,
            Shadows: false
        ),
        WorldRenderLight.Tube => new SdfLight(
            Kind: SdfLightKind.Line,
            Direction: Vector3.Zero,
            Color: Vector3.One,
            Weight: SdfPhotometry.PositionalWeight(candela: SdfLights.DefaultPointIntensity),
            Param: 0f,
            Shadows: false
        ),
        WorldRenderLight.Point or WorldRenderLight.Spot => new SdfLight(
            Kind: SdfLightKind.Point,
            Direction: Vector3.Zero,
            Color: Vector3.One,
            Weight: SdfPhotometry.PositionalWeight(candela: SdfLights.DefaultPointIntensity),
            Param: 0f,
            Shadows: false
        ),
        _ => new SdfLight(
            Kind: SdfLightKind.Rim,
            Direction: Vector3.Zero,
            Color: Vector3.One,
            Weight: 0f,
            Param: SdfLights.DefaultRimPower,
            Shadows: false
        ),
    });
    // A point or spot light's range: where its light falls below the range threshold at the world's brightest exposure; a
    // tube's measured from its segment (SdfPhotometry.LineRangeOf).
    private static SdfLight Ranged(SdfLight light, in SdfExposure exposure) => (light with {
        Param = ((light.Kind == SdfLightKind.Line)
            ? SdfPhotometry.LineRangeOf(exposure: exposure.BrightestGain, length: light.LineLength, weight: light.Weight)
            : SdfPhotometry.RangeOf(exposure: exposure.BrightestGain, weight: light.Weight)),
    });
    // A tube light's record: its midpoint, its half segment and radius, its intensity per metre from its power over its
    // length when it authors power. An unanchored tube is static, so the irradiance volume traces and occludes it.
    private SdfLight TubeOf(WorldStateMirror mirror, WorldRenderLight.Tube tube, SdfLight pinned, in WorldValueSite lightSite) {
        var from = Position(fallback: Vector3.Zero, mirror: mirror, position: tube.From);
        var to = Position(fallback: Vector3.Zero, mirror: mirror, position: tube.To);
        var length = Vector3.Distance(value1: from, value2: to);
        var perMetre = ((tube.Power is not null)
            ? SdfPhotometry.LineIntensity(length: length, lumens: Scalar(fallback: 0f, field: WorldValueFields.TubePower, mirror: mirror, scalar: tube.Power, site: in lightSite))
            : Scalar(fallback: SdfLights.DefaultPointIntensity, field: WorldValueFields.TubeIntensity, mirror: mirror, scalar: tube.Intensity, site: in lightSite));

        return (pinned with {
            Color = Chroma(color: tube.Color, field: WorldValueFields.TubeTemperature, mirror: mirror, site: in lightSite, temperature: tube.Temperature),
            Direction = ((from + to) * 0.5f),
            Shadows = ((tube.Anchor is null) ? 1u : 0u),
            SpotAxis = ((to - from) * 0.5f),
            SpotOffset = tube.Radius,
            Weight = SdfPhotometry.PositionalWeight(candela: perMetre),
        });
    }
    // A light's colour: a black body's at its temperature, or its authored colour, scaled to unit luminance so the light
    // gives exactly its photometric quantity; white when it authors neither.
    private Vector3 Chroma(WorldStateMirror mirror, BindableColor? color, BindableScalar? temperature, WorldValueField field, in WorldValueSite site) {
        if (temperature is not null) {
            return SdfPhotometry.Blackbody(kelvin: Scalar(fallback: 6500f, field: field, mirror: mirror, scalar: temperature, site: in site));
        }

        return SdfPhotometry.UnitLuminance(color: Rgb(color: color, fallback: Vector3.One, mirror: mirror));
    }
    // A spot light's record: a point light's at its position, its intensity from its power over the outer cone when it
    // authors power, and its cone's lanes about its aim. An unanchored point or spot is static, so the irradiance volume
    // traces and occludes it (SdfLight.IsTraced); an anchored one moves with its anchor and is neither.
    private SdfLight SpotOf(WorldStateMirror mirror, WorldRenderLight.Spot spot, SdfLight pinned, in WorldValueSite lightSite) {
        var angle = Angle(angle: spot.Angle, fallback: WorldRenderLight.Spot.DefaultAngle, field: WorldValueFields.SpotAngle, mirror: mirror, site: in lightSite);
        var inner = Angle(angle: spot.InnerAngle, fallback: (angle * WorldRenderLight.Spot.DefaultInnerShare), field: WorldValueFields.SpotInnerAngle, mirror: mirror, site: in lightSite);
        var (axis, offset) = SdfPhotometry.Cone(aim: Direction(direction: spot.Direction, fallback: -Vector3.UnitY, mirror: mirror), angle: angle, innerAngle: inner);
        var candela = ((spot.Power is not null)
            ? SdfPhotometry.SpotIntensity(angle: angle, lumens: Scalar(fallback: 0f, field: WorldValueFields.SpotPower, mirror: mirror, scalar: spot.Power, site: in lightSite))
            : Scalar(fallback: SdfLights.DefaultPointIntensity, field: WorldValueFields.SpotIntensity, mirror: mirror, scalar: spot.Intensity, site: in lightSite));

        return (pinned with {
            Color = Chroma(color: spot.Color, field: WorldValueFields.SpotTemperature, mirror: mirror, site: in lightSite, temperature: spot.Temperature),
            Direction = Position(fallback: pinned.Direction, mirror: mirror, position: spot.Position),
            Shadows = ((spot.Anchor is null) ? 1u : 0u),
            SpotAxis = axis,
            SpotOffset = offset,
            Weight = SdfPhotometry.PositionalWeight(candela: candela),
        });
    }
    private bool BoundSlotMoved(WorldStateMirror mirror) {
        foreach (var (slot, value) in m_bound) {
            _ = mirror.TryValue(slot: slot, value: out var presented);

            if ((mirror.Changed(slot: slot) > m_resolvedAt) || (presented != value)) {
                return true;
            }
        }

        return false;
    }
    // A keyed value follows its named clock's presented phase, including a held or scrubbed preview.
    private void NoteKeys(WorldStateMirror mirror, IWorldKeyTrack? keys) => m_clocks.Note(keys: keys, mirror: mirror);
    private void NoteBinding(WorldStateMirror mirror, StateBinding? binding, WorldStateConversion conversion) {
        if (binding is { } bound) {
            NoteSlot(mirror: mirror, slot: mirror.SlotOf(
                binding: in bound,
                conversion: conversion
            ));
        }
    }
    // Apply can move a presented number between deliveries without changing the slot's sample revision.
    private void NoteSlot(WorldStateMirror mirror, int slot) {
        _ = mirror.TryValue(slot: slot, value: out var value);
        m_bound.Add(item: (slot, value));
    }
    // Every resolved scalar is mapped into its field's declared domain, so no value a bound row strays to reaches the
    // GPU record; an absent field keeps its fallback, the engine default.
    private float Scalar(WorldStateMirror mirror, BindableScalar? scalar, float fallback, WorldValueField field, in WorldValueSite site) {
        if (scalar is not { } value) {
            return fallback;
        }

        NoteBinding(
            binding: value.State,
            conversion: WorldStateConversion.Number,
            mirror: mirror
        );
        NoteKeys(
            keys: value.Keys,
            mirror: mirror
        );

        return m_domains.Resolve(
            fallback: fallback,
            field: field,
            mirror: mirror,
            scalar: in value,
            site: in site,
            value: mirror.Scalar(
                fallback: fallback,
                scalar: in value
            )
        );
    }
    private float Angle(WorldStateMirror mirror, BindableAngle? angle, float fallback, WorldValueField field, in WorldValueSite site) {
        if (angle is not { } value) {
            return fallback;
        }

        NoteBinding(
            binding: value.Value.State,
            conversion: WorldStateConversion.Number,
            mirror: mirror
        );
        NoteKeys(
            keys: value.Value.Keys,
            mirror: mirror
        );

        return m_domains.Resolve(
            fallback: fallback,
            field: field,
            mirror: mirror,
            scalar: value.Value,
            site: in site,
            value: mirror.Angle(
                angle: in value,
                fallback: fallback
            )
        );
    }
    private Vector3 Direction(WorldStateMirror mirror, BindableDirection? direction, Vector3 fallback) {
        if (direction is not { } value) {
            return fallback;
        }

        NoteKeys(
            keys: value.Keys,
            mirror: mirror
        );

        return mirror.Direction(
            direction: in value,
            fallback: fallback
        );
    }
    private Vector3 Position(WorldStateMirror mirror, BindableVector3? position, Vector3 fallback) {
        if (position is not { } value) {
            return fallback;
        }

        NoteKeys(
            keys: value.Keys,
            mirror: mirror
        );

        return mirror.Vector(
            fallback: fallback,
            vector: in value
        );
    }
    // The one seam between BindableColor's grammar and the lane table's three colour lanes. An authored colour is a
    // display colour (its keys already blended in linear light and encoded again); every environment colour is light, so
    // it is decoded here to the scene colour it means, and alpha, which plays no part in an opaque environment colour, is
    // dropped. A fallback is the engine's own linear value, returned as it is.
    private Vector3 Rgb(WorldStateMirror mirror, BindableColor? color, Vector3 fallback) {
        if (color is not { } value) {
            return fallback;
        }

        NoteBinding(
            binding: value.State,
            conversion: WorldStateConversion.Color,
            mirror: mirror
        );
        NoteKeys(
            keys: value.Keys,
            mirror: mirror
        );

        // A negative alpha cannot come from the grammar, so it marks a colour the mirror could not resolve.
        var resolved = mirror.Color(
            color: in value,
            fallback: new Vector4(w: -1f, x: 0f, y: 0f, z: 0f)
        );

        return ((resolved.W < 0f) ? fallback : new DisplayColor(Rgba: resolved).ToScene().Linear);
    }
    // A rate integrated to the presented tick: a literal rate's offset moves with the tick as surely as a keyed one's.
    // A keyed rate resolves again when its clock moves; a literal one is filed for AdvanceIntegrals under the field it feeds.
    private double Integrate(WorldStateMirror mirror, BindableScalar? rate, double modulus, LiveField field) {
        if (rate is not { } value) {
            return 0d;
        }

        if (value.Keys is { } keys) { m_clocks.Note(mirror, keys.Clock, integrated: true); } else if ((value.Literal is { } literal) && (literal != 0f)) {
            m_layerIntegrals.Add(item: new LiveIntegral(Field: field, Layer: -1, Modulus: modulus, Scalar: value, Vector: default));
        }

        return mirror.Integrate(
            modulus: modulus,
            rate: in value
        );
    }
    private Vector2 Integrate(WorldStateMirror mirror, BindableVector2? rate, double modulus, LiveField field) {
        if (rate is not { } value) {
            return Vector2.Zero;
        }

        if (value.Keys is { } keys) { m_clocks.Note(mirror, keys.Clock, integrated: true); } else if ((value.Literal is { } literal) && (literal != Vector2.Zero)) {
            m_layerIntegrals.Add(item: new LiveIntegral(Field: field, Layer: -1, Modulus: modulus, Scalar: default, Vector: value));
        }

        return mirror.Integrate(
            modulus: modulus,
            rate: in value
        );
    }
    // The literal rates move with the presented tick alone, so the resolved sky's offsets and phase are integrated again
    // in place, through the same mirror integration the full resolution used, rather than resolving every binding again.
    private void AdvanceIntegrals(WorldStateMirror mirror) {
        foreach (var live in m_integrals) {
            switch (live.Field) {
                case LiveField.Drift:
                    m_resolvedSky.Parameters<SdfSkyClouds>(index: live.Layer).DriftOffset = mirror.Integrate(modulus: live.Modulus, rate: live.Vector);
                    break;
                case LiveField.Shear:
                    m_resolvedSky.Parameters<SdfSkyClouds>(index: live.Layer).ShearOffset = mirror.Integrate(modulus: live.Modulus, rate: live.Vector);
                    break;
                case LiveField.Spin:
                    m_resolvedSky.Parameters<SdfSkyClouds>(index: live.Layer).SpinAngle = ((float)mirror.Integrate(modulus: live.Modulus, rate: live.Scalar));
                    break;
                case LiveField.Twinkle:
                    m_resolvedSky.Parameters<SdfSkyStars>(index: live.Layer).TwinklePhase = TwinklePhase(cycles: mirror.Integrate(modulus: live.Modulus, rate: live.Scalar));
                    break;
            }
        }
    }
    private static float TwinklePhase(double cycles) => ((float)((cycles < 0d)
        ? (cycles + 1d)
        : cycles));
    // Rebuild both tables from authored rows on a resolution. An empty section contributes nothing.
    private void Write(WorldStateMirror mirror, WorldRenderLighting? lighting, WorldRenderSky? sky, WorldRenderAtmosphere? atmosphere, WorldRenderEnvironment? environment, in SdfExposure exposure) {
        var into = m_resolvedLights;

        into.CopyFrom(source: Empty);
        m_resolvedOccluders.Clear();
        m_occluderAnchors.Clear();
        m_resolvedSky.CopyFrom(source: EmptySky);

        if (lighting?.Lights is { } lights) {
            var count = lights.Count;

            for (var index = 0; (index < count); index++) {
                var authored = lights[index];
                var pinned = PinnedLight(light: authored);
                var lightSite = new WorldValueSite(
                    Index: index,
                    Section: "render.lighting.lights"
                );

                pinned.Bounce = Scalar(
                    fallback: 1f,
                    field: WorldValueFields.LightBounce,
                    mirror: mirror,
                    scalar: authored.Bounce,
                    site: in lightSite
                );

                into.Set(
                    index: index,
                    light: (authored switch {
                        WorldRenderLight.Directional directional => pinned with {
                            Color = Chroma(
                                color: directional.Color,
                                field: WorldValueFields.DirectionalTemperature,
                                mirror: mirror,
                                site: in lightSite,
                                temperature: directional.Temperature
                            ),
                            Direction = Direction(
                                direction: directional.Direction,
                                fallback: pinned.Direction,
                                mirror: mirror
                            ),
                            Param = ((directional.AngularRadius is { } angularRadius)
                                ? MathF.Tan(x: Angle(
                                    angle: angularRadius,
                                    fallback: MathF.Atan(x: pinned.Param),
                                    mirror: mirror,
                                    field: WorldValueFields.DirectionalAngularRadius,
                                    site: lightSite
                                ))
                                : pinned.Param),
                            Shadows = 0u,
                            Weight = SdfPhotometry.DirectionalWeight(lux: Scalar(
                                fallback: SdfLights.DefaultSunIlluminance,
                                mirror: mirror,
                                scalar: directional.Illuminance,
                                field: WorldValueFields.DirectionalIlluminance,
                                site: lightSite
                            )),
                        },
                        WorldRenderLight.Rim rim => pinned with {
                            Color = Rgb(
                                color: rim.Color,
                                fallback: pinned.Color,
                                mirror: mirror
                            ),
                            Param = Scalar(
                                fallback: pinned.Param,
                                mirror: mirror,
                                scalar: rim.Power,
                                field: WorldValueFields.RimPower,
                                site: lightSite
                            ),
                            Weight = Scalar(
                                fallback: pinned.Weight,
                                mirror: mirror,
                                scalar: rim.Luminance,
                                field: WorldValueFields.RimLuminance,
                                site: lightSite
                            ),
                        },
                        // An occluder row keeps its place among the lights, lighting nothing, and authors a sphere of the
                        // occluders table.
                        WorldRenderLight.Occluder occluder => OccluderRow(lightSite: in lightSite, mirror: mirror, occluder: occluder, pinned: pinned),
                        WorldRenderLight.Point point => Ranged(exposure: exposure, light: pinned with {
                            Shadows = ((point.Anchor is null) ? 1u : 0u),
                            Color = Chroma(
                                color: point.Color,
                                field: WorldValueFields.PointTemperature,
                                mirror: mirror,
                                site: in lightSite,
                                temperature: point.Temperature
                            ),
                            Direction = Position(
                                fallback: pinned.Direction,
                                mirror: mirror,
                                position: point.Position
                            ),
                            Weight = SdfPhotometry.PositionalWeight(candela: ((point.Power is not null)
                                ? SdfPhotometry.PointIntensity(lumens: Scalar(fallback: 0f, field: WorldValueFields.PointPower, mirror: mirror, scalar: point.Power, site: in lightSite))
                                : Scalar(fallback: SdfLights.DefaultPointIntensity, field: WorldValueFields.PointIntensity, mirror: mirror, scalar: point.Intensity, site: in lightSite))),
                        }),
                        WorldRenderLight.Spot spot => Ranged(exposure: exposure, light: SpotOf(lightSite: in lightSite, mirror: mirror, pinned: pinned, spot: spot)),
                        WorldRenderLight.Tube tube => Ranged(exposure: exposure, light: TubeOf(lightSite: in lightSite, mirror: mirror, pinned: pinned, tube: tube)),
                        _ => pinned,
                    })
                );
            }

            into.Count = count;
        }

        if (lighting?.Curvature is { } curvature) {
            var seed = into.Curvature;
            var curvatureSite = new WorldValueSite(Section: "render.lighting.curvature");

            into.Curvature = new SdfCurvature(
                Cavity: Scalar(
                    fallback: seed.Cavity,
                    mirror: mirror,
                    scalar: curvature.Cavity,
                    field: WorldValueFields.CurvatureCavity,
                    site: curvatureSite
                ),
                Rim: Scalar(
                    fallback: seed.Rim,
                    mirror: mirror,
                    scalar: curvature.Rim,
                    field: WorldValueFields.CurvatureRim,
                    site: curvatureSite
                ),
                Ink: Scalar(
                    fallback: seed.Ink,
                    mirror: mirror,
                    scalar: curvature.Ink,
                    field: WorldValueFields.CurvatureInk,
                    site: curvatureSite
                ),
                InkLow: Scalar(
                    fallback: seed.InkLow,
                    mirror: mirror,
                    scalar: curvature.InkLow,
                    field: WorldValueFields.CurvatureInkLow,
                    site: curvatureSite
                ),
                InkHigh: Scalar(
                    fallback: seed.InkHigh,
                    mirror: mirror,
                    scalar: curvature.InkHigh,
                    field: WorldValueFields.CurvatureInkHigh,
                    site: curvatureSite
                ),
                InkColor: Rgb(
                    color: curvature.InkColor,
                    fallback: seed.InkColor,
                    mirror: mirror
                )
            );
        }

        var layers = (sky?.Layers ?? []);

        m_resolvedSky.FrameUp = ((sky?.Frame?.Up is { } up) ? ((Vector3)up) : Vector3.UnitY);

        if (m_skyLayerIndex.Length < layers.Count) {
            m_skyLayerIndex = new int[layers.Count];
        }

        for (var index = 0; (index < layers.Count); index++) {
            if ((m_layers is { } audition) && !audition.Includes(index: index)) {
                m_skyLayerIndex[index] = -1;
                continue;
            }
            m_skyLayerIndex[index] = WriteLayer(
                into: m_resolvedSky,
                label: m_skyLabels[index],
                layer: layers[index],
                lights: into,
                mirror: mirror,
                site: new WorldValueSite(
                    Index: index,
                    Section: "render.sky.layers"
                )
            );
        }

        WriteEnvironment(
            environment: environment,
            into: m_resolvedSky,
            mirror: mirror
        );
        WriteAtmosphere(
            atmosphere: atmosphere,
            into: ref m_resolvedSky.Atmosphere,
            mirror: mirror
        );
    }
    private void WriteAtmosphere(WorldStateMirror mirror, WorldRenderAtmosphere? atmosphere, ref SdfAtmosphere into) {
        if (atmosphere is null) {
            into = SdfAtmosphere.None;

            return;
        }

        var site = new WorldValueSite(Section: "render.atmosphere");

        into = SdfAtmosphere.None;
        if (atmosphere.Fog is { } fog) {
            var fogSite = site with { Inner = "fog" };

            into.FogDensity = Scalar(fallback: 0f, field: WorldValueFields.FogDensity, mirror: mirror, scalar: fog.Density, site: fogSite);
            into.FogColorAuthored = (fog.Color is not null);
            into.FogColor = (Rgb(color: fog.Color, fallback: Vector3.Zero, mirror: mirror) * Scalar(fallback: 0f, field: WorldValueFields.FogLuminance, mirror: mirror, scalar: fog.Luminance, site: fogSite));
            into.FogAnisotropy = Scalar(fallback: 0f, field: WorldValueFields.FogAnisotropy, mirror: mirror, scalar: fog.Anisotropy, site: fogSite);
            (into.FogBase, into.FogFalloff) = Height(height: fog.Height, mirror: mirror, site: (fogSite with { Inner = "fog.height" }));
        }
        if (atmosphere.Haze is { } haze) {
            var hazeSite = site with { Inner = "haze" };

            into.HazeAmount = Scalar(fallback: 0f, field: WorldValueFields.HazeAmount, mirror: mirror, scalar: haze.Amount, site: hazeSite);
            into.HazeAnisotropy = Scalar(fallback: 0f, field: WorldValueFields.HazeAnisotropy, mirror: mirror, scalar: haze.Anisotropy, site: hazeSite);
            (into.HazeBase, into.HazeFalloff) = Height(height: haze.Height, mirror: mirror, site: (hazeSite with { Inner = "haze.height" }));
        }
        if (atmosphere.Medium is { } medium) {
            var mediumSite = site with { Inner = "medium" };

            into.MediumSurface = Scalar(fallback: 0f, field: WorldValueFields.MediumSurface, mirror: mirror, scalar: medium.Surface, site: mediumSite);
            into.MediumExtinction = Scalar(fallback: 0f, field: WorldValueFields.MediumExtinction, mirror: mirror, scalar: medium.Extinction, site: mediumSite);
            into.MediumColor = ((medium.Radiance is { } radiance)
                ? (Vector3)radiance
                : (Rgb(color: medium.Color, fallback: Vector3.One, mirror: mirror) * Scalar(fallback: 0f, field: WorldValueFields.MediumLuminance, mirror: mirror, scalar: medium.Luminance, site: mediumSite)));
        }

        // An omitted falloff leaves the density uniform with height.
        (float Base, float Falloff) Height(WorldRenderAirHeight? height, WorldStateMirror mirror, in WorldValueSite site) => ((height is null)
            ? (0f, 0f)
            : (
                Scalar(fallback: 0f, field: WorldValueFields.AirBase, mirror: mirror, scalar: height.Base, site: in site),
                Scalar(fallback: 0f, field: WorldValueFields.AirFalloff, mirror: mirror, scalar: height.Falloff, site: in site)
            ));
    }
    // Writes one document layer into the stack, returning its index there: −1 for a layer past the stack's capacity,
    // which the validator refuses.
    private int WriteLayer(WorldStateMirror mirror, WorldRenderSkyLayer layer, string? label, SdfLights lights, SdfSky into, WorldValueSite site) {
        if ((label is null) || (into.LayerCount >= SdfSky.MaxLayers)) {
            return -1;
        }

        m_layerIntegrals.Clear();

        var blend = WorldSkyLayers.BlendOf(layer: layer);
        var visibility = WorldSkyLayers.VisibilityOf(layer: layer);
        var tier = WorldSkyLayers.TierOf(layer: layer);
        var opacity = Scalar(fallback: 1f, field: WorldValueFields.SkyLayerOpacity, mirror: mirror, scalar: layer.Opacity, site: site);
        // Every colour and brightness a layer carries is in units of its luminance, in nits.
        var nits = Scalar(fallback: SdfSky.DefaultLuminance, field: WorldValueFields.SkyLayerLuminance, mirror: mirror, scalar: layer.Luminance, site: site);
        var at = layer switch {
            WorldRenderSkyLayer.Gradient gradient => into.Add(blend: blend, label: label, opacity: opacity, parameters: GradientOf(gradient: gradient, mirror: mirror, nits: nits, site: site), tier: tier, visibility: visibility),
            WorldRenderSkyLayer.Disc disc => into.Add(blend: blend, label: label, opacity: opacity, parameters: DiscOf(disc: disc, lights: lights, mirror: mirror, nits: nits, site: site), tier: tier, visibility: visibility),
            WorldRenderSkyLayer.Stars stars => into.Add(blend: blend, label: label, opacity: opacity, parameters: StarsOf(mirror: mirror, nits: nits, site: site, stars: stars), tier: tier, visibility: visibility),
            WorldRenderSkyLayer.Clouds clouds => into.Add(blend: blend, label: label, opacity: opacity, parameters: CloudsOf(clouds: clouds, mirror: mirror, nits: nits, site: site), tier: tier, visibility: visibility),
            WorldRenderSkyLayer.Aurora aurora => into.Add(blend: blend, label: label, opacity: opacity, parameters: AuroraOf(aurora: aurora, mirror: mirror, nits: nits, site: site), tier: tier, visibility: visibility),
            WorldRenderSkyLayer.Noise noise => into.Add(blend: blend, label: label, opacity: opacity, parameters: NoiseOf(mirror: mirror, nits: nits, noise: noise, site: site), tier: tier, visibility: visibility),
            WorldRenderSkyLayer.Pattern pattern => into.Add(blend: blend, label: label, opacity: opacity, parameters: PatternOf(mirror: mirror, nits: nits, pattern: pattern), tier: tier, visibility: visibility),
            WorldRenderSkyLayer.Panel panel => into.Add(blend: blend, label: label, opacity: opacity, parameters: PanelOf(mirror: mirror, nits: nits, panel: panel, site: site), tier: tier, visibility: visibility),
            WorldRenderSkyLayer.Panorama panorama => into.Add(blend: blend, label: label, opacity: opacity, parameters: PanoramaOf(mirror: mirror, nits: nits, panorama: panorama, site: site), tier: tier, visibility: visibility),
            WorldRenderSkyLayer.View view => into.Add(blend: blend, label: label, opacity: opacity, parameters: ViewOf(coverage: (view.Coverage == true), fallback: view.Fallback, mirror: mirror, nits: nits), tier: tier, visibility: visibility),
            WorldRenderSkyLayer.Far far => into.Add(blend: blend, label: label, opacity: opacity, parameters: ViewOf(coverage: true, fallback: far.Fallback, mirror: mirror, nits: nits), tier: tier, visibility: visibility),
            _ => -1,
        };

        if (at < 0) {
            return -1;
        }

        foreach (var live in m_layerIntegrals) {
            m_integrals.Add(item: (live with { Layer = at }));
        }

        ref var record = ref into.LayerAt(index: at);

        record.Phase = ClockPhase(clock: layer.Clock, mirror: mirror);
        record.Rotation = SdfSkyLayer.RotationOf(
            tilt: Angle(fallback: 0f, field: WorldValueFields.SkyLayerTilt, mirror: mirror, angle: layer.Transform?.Tilt, site: site),
            turn: Angle(fallback: 0f, field: WorldValueFields.SkyLayerTurn, mirror: mirror, angle: layer.Transform?.Turn, site: site)
        );
        WriteMask(mask: layer.Mask, record: ref record);

        return at;
    }
    // A mask's record lanes: an elevation band as heights (the sines of its elevations) with its feather as a height, or
    // a cone as its axis and the cosine of its spread with its feather as the cosine's fall over that angle.
    private static void WriteMask(WorldRenderSkyMask? mask, ref SdfSkyLayer record) {
        if (mask is null) {
            return;
        }

        var feather = Math.Max(val1: (mask.Feather ?? 0d), val2: 0d);

        if (mask.Band is [var low, var high]) {
            record.Mask = SdfSkyMask.Elevation;
            record.MaskBand = new Vector4(x: ((float)Math.Sin(a: low)), y: ((float)Math.Sin(a: high)), z: 0f, w: 0f);
            record.MaskSoftness = ((float)Math.Sin(a: Math.Min(val1: feather, val2: (Math.PI / 2d))));
        } else if (mask.Cone is { } cone) {
            var spread = Math.Clamp(max: Math.PI, min: 0d, value: cone.Spread);
            var axis = ((Vector3)cone.Toward);

            record.Mask = SdfSkyMask.Cone;
            record.MaskBand = new Vector4(value: axis, w: ((float)Math.Cos(d: spread)));
            record.MaskSoftness = ((float)(Math.Cos(d: spread) - Math.Cos(d: Math.Min(val1: (spread + feather), val2: Math.PI))));
        }
    }
    // A layer clock's phase follows the same preview and dependency path as a keyed value.
    private float ClockPhase(WorldStateMirror mirror, string? clock) {
        if (clock is null) {
            return 0f;
        }

        m_clocks.Note(mirror, clock);

        return (mirror.TryPhase(clock: out _, name: clock, phase: out var phase) ? ((float)phase) : 0f);
    }
    private SdfSkyGradient GradientOf(WorldStateMirror mirror, WorldRenderSkyLayer.Gradient gradient, float nits, in WorldValueSite site) {
        var stops = (gradient.Stops ?? []);
        var parameters = new SdfSkyGradient();
        var count = Math.Min(
            val1: stops.Count,
            val2: SdfSky.MaxStops
        );
        var stopSite = site with { Inner = "stops" };

        for (var index = 0; (index < count); index++) {
            var stop = stops[index];

            parameters.SetStop(
                color: (Rgb(
                    color: stop?.Color,
                    fallback: Vector3.One,
                    mirror: mirror
                ) * nits),
                elevation: Scalar(
                    fallback: 0f,
                    mirror: mirror,
                    scalar: stop?.Elevation,
                    field: WorldValueFields.StopElevation,
                    site: stopSite
                ),
                index: index
            );
        }

        parameters.Count = ((uint)count);

        return parameters;
    }
    // A disc's light is its authored one, or the first directional; a disc that names none follows the first shadow slot
    // once the frame's slots are known (ApplyDiscLight).
    private SdfSkyDisc DiscOf(WorldStateMirror mirror, WorldRenderSkyLayer.Disc disc, SdfLights lights, float nits, in WorldValueSite site) => new() {
        Color = (Rgb(color: disc.Color, fallback: Vector3.One, mirror: mirror) * nits),
        Intensity = Scalar(
            fallback: 0f,
            mirror: mirror,
            scalar: disc.Intensity,
            field: WorldValueFields.DiscIntensity,
            site: site
        ),
        Light = ((disc.Follows is { } follows) ? NamedDirectional(name: follows) : (disc.Light ?? FirstDirectional(lights: lights))),
        Radius = Angle(
            angle: disc.Radius,
            fallback: SdfSkyDisc.DefaultRadius,
            mirror: mirror,
            field: WorldValueFields.DiscRadius,
            site: site
        ),
        Screen = (disc.Texture?.Screen ?? -1),
        Edge = (disc.Edge ?? 0f),
    };
    private SdfSkyStars StarsOf(WorldStateMirror mirror, WorldRenderSkyLayer.Stars stars, float nits, in WorldValueSite site) {
        var parameters = new SdfSkyStars();

        parameters.Density = (stars.Density ?? parameters.Density);
        parameters.Sparsity = (stars.Sparsity ?? parameters.Sparsity);
        parameters.RadiusFraction = (stars.Size ?? parameters.RadiusFraction);
        parameters.Brightness = (Scalar(
            fallback: 0f,
            mirror: mirror,
            scalar: stars.Brightness,
            field: WorldValueFields.StarBrightness,
            site: site
        ) * nits);
        parameters.Seed = (stars.Seed ?? 0u);

        if (stars.Twinkle is not { } twinkle) {
            return parameters;
        }

        var twinkleSite = site with { Inner = "twinkle" };

        parameters.TwinkleShare = Scalar(
            fallback: 0f,
            mirror: mirror,
            scalar: twinkle.Share,
            field: WorldValueFields.TwinkleShare,
            site: twinkleSite
        );
        parameters.TwinkleDepth = Scalar(
            fallback: 0f,
            mirror: mirror,
            scalar: twinkle.Depth,
            field: WorldValueFields.TwinkleDepth,
            site: twinkleSite
        );

        var rate = (twinkle.Rate ?? new BindableScalar(literal: SdfSky.DefaultTwinkleRate));
        var visible = (
            (parameters.Brightness > 0f) &&
            (parameters.Density > 0f) &&
            (parameters.TwinkleShare > 0f) &&
            (parameters.TwinkleDepth > 0f) &&
            (mirror.Scalar(
            fallback: 0f,
            scalar: in rate
        ) > 0f)
        );

        // A sky with no visible twinkle bakes phase zero, so a still frame's record repeats.
        if (visible) {
            parameters.TwinklePhase = TwinklePhase(cycles: Integrate(
                field: LiveField.Twinkle,
                mirror: mirror,
                modulus: 1d,
                rate: rate
            ));
        }

        return parameters;
    }
    private SdfSkyClouds CloudsOf(WorldStateMirror mirror, WorldRenderSkyLayer.Clouds clouds, float nits, in WorldValueSite site) {
        var parameters = new SdfSkyClouds();

        parameters.Coverage = Scalar(
            fallback: 0f,
            mirror: mirror,
            scalar: clouds.Coverage,
            field: WorldValueFields.CloudCoverage,
            site: site
        );
        parameters.Softness = Scalar(
            fallback: parameters.Softness,
            mirror: mirror,
            scalar: clouds.Softness,
            field: WorldValueFields.CloudSoftness,
            site: site
        );
        parameters.Scale = Scalar(
            fallback: parameters.Scale,
            mirror: mirror,
            scalar: clouds.Scale,
            field: WorldValueFields.CloudScale,
            site: site
        );
        parameters.Seed = (clouds.Seed ?? 0u);
        parameters.Color = (Rgb(
            color: clouds.Color,
            fallback: parameters.Color,
            mirror: mirror
        ) * nits);
        parameters.Curl = Angle(
            angle: clouds.Curl,
            fallback: 0f,
            mirror: mirror,
            field: WorldValueFields.CloudCurl,
            site: site
        );
        parameters.DriftOffset = Integrate(
            field: LiveField.Drift,
            mirror: mirror,
            modulus: SdfVolume.NoisePeriodCells,
            rate: clouds.Drift
        );
        parameters.ShearOffset = Integrate(
            field: LiveField.Shear,
            mirror: mirror,
            modulus: SdfVolume.NoisePeriodCells,
            rate: clouds.Shear
        );
        parameters.SpinAngle = ((float)Integrate(
            field: LiveField.Spin,
            mirror: mirror,
            modulus: Math.Tau,
            rate: clouds.Spin
        ));
        parameters.Octaves = (clouds.Octaves ?? parameters.Octaves);
        parameters.Warp = (clouds.Warp ?? parameters.Warp);
        parameters.Height = (clouds.Relief ?? parameters.Height);
        parameters.Extinction = (clouds.Extinction ?? parameters.Extinction);

        return parameters;
    }
    // An aurora's angles become the heights the kernel reads: the base's sine, the height its top rises to above it, and
    // the fold's sway at the base's elevation.
    private SdfSkyAurora AuroraOf(WorldStateMirror mirror, WorldRenderSkyLayer.Aurora aurora, float nits, in WorldValueSite site) {
        var parameters = new SdfSkyAurora();
        var baseAngle = Angle(angle: aurora.Base, fallback: 0.3f, field: WorldValueFields.AuroraBase, mirror: mirror, site: site);
        var height = Angle(angle: aurora.Height, fallback: 0.35f, field: WorldValueFields.AuroraHeight, mirror: mirror, site: site);
        var fold = Angle(angle: aurora.Fold, fallback: 0.08f, field: WorldValueFields.AuroraFold, mirror: mirror, site: site);
        var baseHeight = Math.Sin(a: baseAngle);

        parameters.Intensity = (Scalar(fallback: 0f, field: WorldValueFields.AuroraIntensity, mirror: mirror, scalar: aurora.Intensity, site: site) * nits);
        parameters.Color = Rgb(color: aurora.Color, fallback: parameters.Color, mirror: mirror);
        parameters.TopColor = Rgb(color: aurora.Top, fallback: parameters.TopColor, mirror: mirror);
        parameters.Base = ((float)baseHeight);
        parameters.Height = ((float)Math.Max(val1: (Math.Sin(a: Math.Min(val1: (baseAngle + height), val2: (Math.PI / 2d))) - baseHeight), val2: 1e-3d));
        parameters.Fold = ((float)(Math.Cos(d: baseAngle) * fold));
        parameters.Rays = (aurora.Rays ?? parameters.Rays);
        parameters.Waves = (aurora.Waves ?? parameters.Waves);
        parameters.Seed = (aurora.Seed ?? 0u);

        return parameters;
    }
    private SdfSkyNoise NoiseOf(WorldStateMirror mirror, WorldRenderSkyLayer.Noise noise, float nits, in WorldValueSite site) {
        var parameters = new SdfSkyNoise();

        parameters.ColorLow = (Rgb(color: noise.Low, fallback: parameters.ColorLow, mirror: mirror) * nits);
        parameters.ColorHigh = (Rgb(color: noise.High, fallback: parameters.ColorHigh, mirror: mirror) * nits);
        parameters.Coverage = Scalar(fallback: parameters.Coverage, field: WorldValueFields.NoiseCoverage, mirror: mirror, scalar: noise.Coverage, site: site);
        parameters.Softness = (noise.Softness ?? parameters.Softness);
        parameters.Scale = (noise.Scale ?? parameters.Scale);
        parameters.Octaves = (noise.Octaves ?? parameters.Octaves);
        parameters.Gain = (noise.Gain ?? parameters.Gain);
        parameters.Seed = (noise.Seed ?? 0u);

        return parameters;
    }
    private SdfSkyPattern PatternOf(WorldStateMirror mirror, WorldRenderSkyLayer.Pattern pattern, float nits) {
        var parameters = new SdfSkyPattern();

        parameters.Shape = (pattern.Shape switch {
            WorldSkyPatternShape.Stripes => SdfSkyPatternShape.Stripes,
            WorldSkyPatternShape.Grid => SdfSkyPatternShape.Grid,
            _ => SdfSkyPatternShape.Checker,
        });
        parameters.ColorA = (Rgb(color: ((pattern.Colors is [var first, ..]) ? first : null), fallback: parameters.ColorA, mirror: mirror) * nits);
        parameters.ColorB = (Rgb(color: ((pattern.Colors is [_, var second, ..]) ? second : null), fallback: parameters.ColorB, mirror: mirror) * nits);
        parameters.Cells = (pattern.Cells ?? parameters.Cells);
        parameters.Line = (pattern.Line ?? parameters.Line);
        parameters.Softness = (pattern.Softness ?? parameters.Softness);

        return parameters;
    }
    private SdfSkyPanorama PanoramaOf(WorldStateMirror mirror, WorldRenderSkyLayer.Panorama panorama, float nits, in WorldValueSite site) => new() {
        Intensity = (Scalar(fallback: 1f, field: WorldValueFields.PanoramaIntensity, mirror: mirror, scalar: panorama.Intensity, site: site) * nits),
        Projection = ((panorama.Projection == WorldSkyProjection.Octahedral) ? SdfSkyProjection.Octahedral : SdfSkyProjection.Equirectangular),
        Screen = (panorama.Screen ?? -1),
    };
    private SdfSkyPanel PanelOf(WorldStateMirror mirror, WorldRenderSkyLayer.Panel panel, float nits, in WorldValueSite site) => new() {
        Direction = (panel.Direction ?? Vector3.UnitY),
        Size = (panel.Size ?? new Vector2(value: 0.3f)),
        Color = Rgb(color: panel.Color, fallback: Vector3.One, mirror: mirror),
        Intensity = (Scalar(fallback: 1f, field: WorldValueFields.PanelIntensity, mirror: mirror, scalar: panel.Intensity, site: site) * nits),
        Blur = Scalar(fallback: 0f, field: WorldValueFields.PanelBlur, mirror: mirror, scalar: panel.Blur, site: site),
    };
    // The view fit supplies the camera basis, rectangle and image for this static layer each frame.
    private SdfSkyView ViewOf(WorldStateMirror mirror, BindableColor? fallback, bool coverage, float nits) => new() {
        Coverage = (coverage ? 1u : 0u),
        Fallback = (Rgb(color: fallback, fallback: Vector3.Zero, mirror: mirror) * nits),
    };
    private void WriteEnvironment(WorldStateMirror mirror, WorldRenderEnvironment? environment, SdfSky into) {
        var site = new WorldValueSite("render.environment");

        into.Block.Ambient = Scalar(fallback: 1f, field: WorldValueFields.EnvironmentAmbient, mirror: mirror, scalar: environment?.Ambient, site: site);
        into.Block.Reflection = Scalar(fallback: 1f, field: WorldValueFields.EnvironmentReflection, mirror: mirror, scalar: environment?.Reflection, site: site);
    }
}
/// <summary>A frame's resolved lights, sky and indirect controls (<see cref="WorldEnvironmentResolve.Resolve"/>).</summary>
/// <param name="Lights">The lights table.</param>
/// <param name="Sky">The sky.</param>
/// <param name="Indirect">The source, solve and receiver controls.</param>
/// <param name="Exposure">The camera exposure the frame's views map luminance to the display by.</param>
/// <param name="Lanes">The world's render lanes (<c>render.lanes</c>, <see cref="SdfLanes"/> 4 to 7) at the presented
/// tick, which the frame carries as <see cref="SdfFrame.WorldLanes"/>.</param>
public readonly record struct WorldResolvedEnvironment(SdfLights Lights, SdfSky Sky, WorldResolvedIndirect Indirect, SdfExposure Exposure, Vector4 Lanes = default) {
    /// <summary>Gets the analytic occluders render.lighting's occluder rows author, posed for this frame; reused every
    /// other call, as <see cref="Lights"/> is, and a consumer may append the creations' occluders to it before the frame
    /// takes it.</summary>
    public SdfOccluders Occluders { get; init; } = SdfOccluders.Empty;
    /// <summary>Gets the particle emitters render.particles authors, resolved at the presented tick, which the frame
    /// carries as <see cref="SdfFrame.Particles"/>; the same list from call to call while no emitter resolves
    /// differently.</summary>
    public IReadOnlyList<SdfParticleEmitter> Particles { get; init; } = [];
}
