using System.Globalization;
using Puck.Abstractions;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Presentation;
using Puck.Commands;
using Puck.SdfVm;
using Puck.SignedDistance;
using Puck.World.Client;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

/// <summary>
/// The render levers: engine-wide render options any presentation shape honors — shadows, ambient occlusion, the
/// unchanged-frame cadence gate, indirect light, render scale, temporal reconstruction, upscale sharpness, the sky's
/// quality, and the quality preset — each a live console verb that echoes its current value when
/// called with no argument. Every write is a session lever submitted through the server's grant check and lands in
/// <see cref="WorldRenderSettings"/>, which the frame source reads each captured frame, except the SDF debug view
/// view, which affects only live presentation settings.
/// <para>Every verb here is Bindable: a write names no path or document target, and runs under the pressing seat's
/// principal, so the server drops a lever whose section the seat holds no Mutate grant over
/// (<c>WorldServer.ApplySessionLever</c>) exactly as it does for a typed line.</para>
/// Nothing here needs a window or a
/// presenter, so both the windowed and the offscreen presentation shapes compose it, and an offscreen collector or
/// canary can set the same levers a player can. Headless composes no renderer and refuses these as unknown.
/// </summary>
/// <param name="settings">The presentation settings receiving admitted render levers.</param>
/// <param name="server">The authority whose live definition and grants the commands inspect.</param>
/// <param name="link">The existing submission path for authoritative session levers.</param>
/// <param name="renderProbe">The presentation owner's live renderer.</param>
/// <param name="measurement">Optional world measurement state used to stamp probe readouts.</param>
public sealed partial class WorldRenderLeverCommandModule(WorldRenderSettings settings, WorldServer server, IServerLink link, WorldRenderProbe renderProbe, IMeasurementState? measurement = null) : ICommandModule, IWorldQualityPresets {
    private static readonly CommandForms WorldSkyLayerForms = CommandForms.Of(verb: "world.sky-layer", "[solo <index>|solo off|mute <index> on|off]");
    private static readonly CommandForms WorldShadowsForms = CommandForms.Of(verb: "world.shadows",
        $"[{string.Join(separator: '|', values: Enum.GetValues<ShadowTier>().Select(selector: ShadowTierName))}]");
    private static readonly CommandForms WorldAoForms = CommandForms.Of(verb: "world.ao", "[on|off]");
    private static readonly CommandForms WorldRaysForms = CommandForms.Of(verb: "world.rays", "[on|off]");
    private static readonly CommandForms WorldReflectionsForms = CommandForms.Of(verb: "world.reflections", "[off|on]");
    private static readonly CommandForms WorldViewsRateForms = CommandForms.Of(verb: "world.views-rate", "[<detail> <lobe>]");
    private static readonly CommandForms WorldCadenceForms = CommandForms.Of(verb: "world.cadence", "[on|off|status]");
    private static readonly CommandForms WorldCullForms = CommandForms.Of(verb: "world.cull", "[occlusion|camera|frustum|off|status]");
    private static readonly CommandForms WorldDetailForms = CommandForms.Of(verb: "world.detail", "[auto|<level>|status]");
    private static readonly CommandForms WorldRatesForms = CommandForms.Of(verb: "world.rates", "[status|on|off|toggle]", "<bodies|views|screens|shadow-far|shadow-distant> on|off");
    private static readonly CommandForms WorldRenderScaleForms = CommandForms.Of(verb: "world.render-scale", "[<view>]", "[<view>] <tier|fraction|percent>", "[<view>] floor <tier>", "[<view>] pin <scale>", "[<view>] auto [on|off]");
    private static readonly CommandForms WorldUpscaleSharpnessForms = CommandForms.Of(verb: "world.upscale-sharpness", "[bilinear|balanced|sharp|0..1|0%..100%]");
    private static readonly CommandForms WorldTemporalForms = CommandForms.Of(verb: "world.temporal", "[on|off]");
    private static readonly CommandForms WorldSkyQualityForms = CommandForms.Of(verb: "world.sky-quality", "[low|medium|high]");
    private static readonly CommandForms WorldQualityForms = CommandForms.Of(verb: "world.quality", $"[{string.Join(separator: "|", values: QualityTiers.Names)}|next]");
    private static readonly CommandForms WorldStyledForms = CommandForms.Of(verb: "world.styled", "[on|off|toggle]");
    private static readonly CommandForms WorldShadeForms = CommandForms.Of(verb: "world.shade", "[programs|layers]", "default <program|document>");
    private static readonly CommandForms WorldIndirectForms = CommandForms.Of(verb: "world.indirect", "[off|medium|high]");
    private static readonly CommandForms WorldExposureForms = CommandForms.Of(verb: "world.exposure", "[pin [<ev100>|off]]");
    private static readonly CommandForms WorldResidencyForms = CommandForms.Of(verb: "world.residency", "[radius]", "groups [filter] [--file <path>]");
    private static readonly CommandForms WorldMeshPosedForms = CommandForms.Of(verb: "world.mesh.posed", "[on [identity-filter]|off]");
    private static readonly CommandForms WorldProbeForms = CommandForms.Of(verb: "world.probe", "<x> <y> <z> [<nx> <ny> <nz>]", "pick <x> <y> <z> [<nx> <ny> <nz>]");
    private static readonly CommandForms WorldSkyFieldScaleForms = WorldSessionLevers.SkyFieldScaleForms;

    // The world.quality echo: the current individual settings the preset (or a later override) left in place.
    private string DescribeQuality() {
        return $"[world.quality: shadows={ShadowTierName(tier: settings.Shadows)} ao={(settings.AmbientOcclusion
            ? "on"
            : "off")} temporal={(settings.Temporal
            ? "on"
            : "off")} dynamic-resolution={(settings.DynamicResolution
            ? "on"
            : "off")} render-scale={WorldRenderScaleTiers.Spell(scale: settings.RenderScale)} upscale={UpscaleSharpnessName(sharpness: settings.UpscaleSharpness)} sky={SkyQualityName(tier: settings.SkyQuality)} sky-field-scale={settings.SkyFieldScale.ToString(format: "0.###", provider: CultureInfo.InvariantCulture)} indirect={settings.IndirectTier.ToString().ToLowerInvariant()} distant-shadows={DistantShadowsName(map: settings.DistantShadows)} far-shadows={FarShadowsName(rate: settings.FarShadows)} shadow-texels={WorldRenderSettings.ResolveShadowTexels(row: settings.ShadowTexels)} indirect-budget={IndirectBudgetName(budget: settings.IndirectBudget)} tolerance-scale={settings.ToleranceScale.ToString(format: "0.###", provider: CultureInfo.InvariantCulture)} reflections={ReflectionsName(reflections: settings.Reflections)} particles={(settings.ParticleQuality ?? SdfParticleQuality.Default).Budget}/{(settings.ParticleQuality ?? SdfParticleQuality.Default).LightTexel}px]";
    }
    private static string ReflectionsName(bool reflections) => (reflections ? "on" : "off");
    // The distant shadow map's spelling in an echo: off, or its reach, texels, light tolerance and the frames a redraw spans.
    private static string DistantShadowsName(WorldDistantShadows? map) => ((map is { } value)
        ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"{value.Reach:0.#}m/{value.Texels}/{value.TurnDegrees:0.###}deg/{value.Frames}f")
        : "off");
    // The far cascade rate's spelling in an echo: every-frame, or its rate and light tolerance.
    private static string FarShadowsName(WorldFarShadows? rate) => ((rate is { } value)
        ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"{value.Hertz}hz/{value.TurnDegrees:0.####}deg")
        : "every-frame");
    // The irradiance budget's spelling in an echo: the world's own, or the device row's probes a frame and age target.
    private static string IndirectBudgetName(WorldRenderIndirectBudget? budget) => ((budget is { } value)
        ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"{(value.RelightPerFrame?.ToString(provider: CultureInfo.InvariantCulture) ?? "unbounded")}relit/{(value.TracePerFrame?.ToString(provider: CultureInfo.InvariantCulture) ?? "unbounded")}traced/{value.Age:0.##}s")
        : "world");
    // A sky tier's spelling, as the document and world.sky-quality spell it.
    private static string SkyQualityName(WorldSkyTier tier) => tier switch {
        WorldSkyTier.Low => "low",
        WorldSkyTier.Medium => "medium",
        _ => "high",
    };
    // The world.sky-quality echo.
    private static string SkyQualityEcho(WorldRenderSettings settings) =>
        $"[world.sky-quality: {SkyQualityName(tier: settings.SkyQuality)}]";
    // The world.rates lever a token names, or null for none.
    private static SdfUpdateRates? RatesLever(ReadOnlySpan<char> token) => token switch {
        "bodies" => SdfUpdateRates.Bodies,
        "views" => SdfUpdateRates.Views,
        "screens" => SdfUpdateRates.Screens,
        "shadow-far" => SdfUpdateRates.ShadowFar,
        "shadow-distant" => SdfUpdateRates.ShadowDistant,
        _ => null,
    };
    // The world.rates echo: each lever, what each counted so far, then the presentation rate the levers hold by, each
    // tier's longest allowed interval, and each lever's longest achieved interval at each tier over the recent window, in
    // milliseconds ('-' where nothing was rated at that tier), then the most rated views, and screens, one frame updated
    // together over that window, and each lever's rated items.
    private static string RatesEcho(WorldRenderSettings settings) {
        static string On(SdfUpdateRates rates, SdfUpdateRates lever) => (((rates & lever) != 0) ? "on" : "off");

        var rates = settings.UpdateRates;
        var counts = settings.RateCounts;
        var intervals = settings.RateIntervals;
        var rate = intervals.Rate;
        var echo = new System.Text.StringBuilder();

        _ = echo.Append(provider: CultureInfo.InvariantCulture,
            handler: $"[world.rates: bodies={On(lever: SdfUpdateRates.Bodies, rates: rates)} views={On(lever: SdfUpdateRates.Views, rates: rates)} screens={On(lever: SdfUpdateRates.Screens, rates: rates)} shadow-far={On(lever: SdfUpdateRates.ShadowFar, rates: rates)} shadow-distant={On(lever: SdfUpdateRates.ShadowDistant, rates: rates)} bodies.posed={counts.Read(kind: SdfUpdateRateCounts.BodiesPosed)} bodies.held={counts.Read(kind: SdfUpdateRateCounts.BodiesHeld)} placements.posed={counts.Read(kind: SdfUpdateRateCounts.PlacementsPosed)} placements.held={counts.Read(kind: SdfUpdateRateCounts.PlacementsHeld)} views.rated={counts.Read(kind: SdfUpdateRateCounts.ViewsRated)} views.held={counts.Read(kind: SdfUpdateRateCounts.ViewsHeld)} screens.rated={counts.Read(kind: SdfUpdateRateCounts.ScreensRated)}");
        foreach (var entry in SdfUpdateRateCounts.ShadowEntries) {
            foreach (var kind in ((ReadOnlySpan<Puck.Abstractions.Counting.WorkKind>)[entry.Static, entry.Share, entry.Live, entry.Held])) {
                _ = echo.Append(provider: CultureInfo.InvariantCulture, handler: $" {kind.Name["sdf.rates.".Length..]}={counts.Read(kind: kind)}");
            }
        }
        _ = echo.Append(provider: CultureInfo.InvariantCulture,
            handler: $" display={rate.DisplayHertz}hz grid={((rate.GridHertz > 0d) ? (rate.GridHertz.ToString(format: "0.###", provider: CultureInfo.InvariantCulture) + "hz") : "none")} period-ms:");
        foreach (var tier in SdfUpdateRateIntervals.Tiers) {
            _ = echo.Append(provider: CultureInfo.InvariantCulture, handler: $" {tier}hz={(rate.PeriodSeconds(hertz: tier) * 1000d):0.0}");
        }
        _ = echo.Append(value: " longest-ms:");
        foreach (var lever in SdfUpdateRateIntervals.Levers) {
            foreach (var tier in SdfUpdateRateIntervals.Tiers) {
                // Only bodies and the far cascade, whose rate the device table chooses, take the tiers below 15 Hz.
                if ((lever is not (SdfUpdateRates.Bodies or SdfUpdateRates.ShadowFar)) && (tier < 15)) {
                    continue;
                }

                var longest = intervals.Longest(hertz: tier, lever: lever);

                _ = echo.Append(provider: CultureInfo.InvariantCulture, handler: $" {LeverName(lever: lever)}.{tier}hz={((longest is { } seconds) ? (seconds * 1000d).ToString(format: "0.0", provider: CultureInfo.InvariantCulture) : "-")}");
            }
        }

        _ = echo.Append(provider: CultureInfo.InvariantCulture, handler: $" burst: views={intervals.LargestBurst(lever: SdfUpdateRates.Views)} screens={intervals.LargestBurst(lever: SdfUpdateRates.Screens)}");

        foreach (var lever in ((ReadOnlySpan<SdfUpdateRates>)[SdfUpdateRates.Bodies, SdfUpdateRates.Views, SdfUpdateRates.Screens])) {
            _ = echo.Append(provider: CultureInfo.InvariantCulture, handler: $" {LeverName(lever: lever)}:");

            var readings = settings.RateReadings.Latest(lever: lever);

            if (readings.Count == 0) {
                _ = echo.Append(value: " -");
            }
            foreach (var reading in readings) {
                _ = ((reading.Hertz == SdfUpdateRateTiers.HeldHertz)
                    ? echo.Append(provider: CultureInfo.InvariantCulture, handler: $" {reading.Name}={ReadingSize(lever: lever, size: reading.Size)}@held")
                    : echo.Append(provider: CultureInfo.InvariantCulture, handler: $" {reading.Name}={ReadingSize(lever: lever, size: reading.Size)}@{reading.Hertz}hz"));
            }
        }

        return echo.Append(value: ']').ToString();
    }
    // A reading's size on screen in its lever's unit: a body's pixels per metre, a view's display pixels high, a screen's
    // height on the display over its image's.
    private static string ReadingSize(SdfUpdateRates lever, double size) => (double.IsPositiveInfinity(d: size)
        ? "near"
        : (lever switch {
            SdfUpdateRates.Bodies => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{size:0.0}px/m"),
            SdfUpdateRates.Views => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{size:0}px"),
            _ => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{size:0.00}x"),
        }));
    // A world.rates lever's spelling, as RatesLever reads it.
    private static string LeverName(SdfUpdateRates lever) => lever switch {
        SdfUpdateRates.Bodies => "bodies",
        SdfUpdateRates.Views => "views",
        SdfUpdateRates.Screens => "screens",
        SdfUpdateRates.ShadowDistant => "shadow-distant",
        _ => "shadow-far",
    };
    // The world.cadence echo.
    private static string CadenceEcho(WorldRenderSettings settings) {
        return $"[world.cadence: {(settings.CadenceGate
            ? "on"
            : "off")}]";
    }
    private string RenderScaleEcho(string view) {
        view = ((view == "*") ? WorldViewGraphs.WorldInstance : view);
        var state = settings.Resolution(view: view);
        var controller = state.Controller;
        var ceiling = settings.Ceiling(view: view);
        var enabled = settings.Enabled(view: view);
        var mode = (!enabled ? "off" : ((state.Pin > 0f) ? $"pin {WorldRenderScaleTiers.Spell(scale: state.Pin)}" : "auto"));
        var grid = settings.Grid(view: view);
        var signal = (enabled ? controller.Signal : WorldDynamicResolutionSignal.Off);

        var (low, high) = settings.PinRange(view: view);

        return string.Create(CultureInfo.InvariantCulture,
            $"[world.render-scale: view={view} {mode} ceiling={WorldRenderScaleTiers.Spell(scale: ceiling)} floor={WorldRenderScaleTiers.Spell(scale: settings.Floor(view: view))} range={WorldRenderScaleTiers.Spell(scale: low)}..{WorldRenderScaleTiers.Spell(scale: high)} grid={WorldRenderScaleTiers.Spell(scale: ((float)grid))} over={controller.OverGrid} signal={signal.ToString().ToLowerInvariant()} load-ms={(controller.MeanLoad * 1000d):0.00} budget-ms={(controller.Budget * 1000d):0.00}]");
    }
    // The world.temporal echo.
    private string TemporalEcho(WorldRenderSettings settings) {
        var live = renderProbe.Views?.TemporalStatus(instance: WorldViewGraphs.WorldInstance);
        var status = ((live is { } cycle) ? $"period={cycle.Period} frames={cycle.Frames}" : "period=unavailable");

        return $"[world.temporal: {(settings.Temporal ? "on" : "off")} {status}]";
    }
    // The world.detail echo's name of a level: the token that selects it.
    private static string DetailName(SdfMeshDetailLevel level) =>
        ((level == SdfMeshDetailLevel.Auto) ? "auto" : (((int)level) - 1).ToString(provider: System.Globalization.CultureInfo.InvariantCulture));
    // Shared on/off token parse for the boolean isolator verbs (null = unrecognized).
    private static bool? ParseOnOff(ReadOnlySpan<char> token) {
        if (token.Equals(
            comparisonType: StringComparison.OrdinalIgnoreCase,
            other: "on"
        )) {
            return true;
        }

        if (token.Equals(
            comparisonType: StringComparison.OrdinalIgnoreCase,
            other: "off"
        )) {
            return false;
        }

        return null;
    }
    // The world.shadows echo.
    private static string ShadowEcho(WorldRenderSettings settings) =>
        $"[world.shadows: {ShadowTierName(tier: settings.Shadows)}]";
    // A shadow tier's spelling, as the document and world.shadows spell it.
    private static string ShadowTierName(ShadowTier tier) => tier.ToString().ToLowerInvariant();

    // Submits one live presentation-knob write through the server's grant check (WorldServer.ApplySessionLever) instead
    // of writing the injected service here. Defaults to the Render section because most of these knobs fold into it;
    // world.target passes Host explicitly.
    internal static void SubmitLever(IServerLink link, Principal principal, string name, double a, double b = 0.0, WorldSection section = WorldSection.Render) {
        link.SubmitSessionLever(
            lever: new WorldSessionLever(
                A: a,
                B: b,
                Name: name,
                Section: section
            ),
            principal: principal
        );
    }
    // Submits one live presentation-knob write through the server's grant check and settles from its verdict:
    // accepted runs formatEcho after DeliverSessionLever has applied, denied returns an error naming why.
    internal static CommandResult SubmitLever(IServerLink link, Principal principal, string name, double a, Func<CommandResult> formatEcho, double b = 0.0, WorldSection section = WorldSection.Render) =>
        link.SubmitSynchronous(
            onAccepted: formatEcho,
            payload: new WorldSubmissionPayload.Lever(Value: new WorldSessionLever(
                A: a,
                B: b,
                Name: name,
                Section: section
            )),
            principal: principal,
            verb: $"world.{name}"
        );

    private static bool TryParseUpscaleSharpness(ReadOnlySpan<char> text, out float sharpness) {
        if (
            text.Equals(
            comparisonType: StringComparison.OrdinalIgnoreCase,
            other: "bilinear"
        ) ||
            text.Equals(
            comparisonType: StringComparison.OrdinalIgnoreCase,
            other: "off"
        )
        ) {
            sharpness = 0f;
        } else if (text.Equals(
            comparisonType: StringComparison.OrdinalIgnoreCase,
            other: "balanced"
        )) {
            sharpness = 0.5f;
        } else if (text.Equals(
            comparisonType: StringComparison.OrdinalIgnoreCase,
            other: "sharp"
        )) {
            sharpness = 1f;
        } else {
            sharpness = float.NaN;
        }

        if (!float.IsNaN(f: sharpness)) {
            return true;
        }

        var token = text.Trim();
        var percent = (!token.IsEmpty && (token[^1] == '%'));

        if (percent) {
            token = token[..^1];
        }

        if (!CommandArgs.TryParseFloat(
            text: token,
            value: out sharpness
        )) {
            return false;
        }

        if (percent) {
            sharpness /= 100f;
        }

        return (
            float.IsFinite(f: sharpness) &&
            (sharpness >= 0f) &&
            (sharpness <= 1f)
        );
    }
    private static string UpscaleSharpnessName(float sharpness) {
        if (MathF.Abs(x: sharpness) <= 0.0001f) {
            return "bilinear";
        }

        if (MathF.Abs(x: (sharpness - 0.5f)) <= 0.0001f) {
            return "balanced";
        }

        if (MathF.Abs(x: (sharpness - 1f)) <= 0.0001f) {
            return "sharp";
        }

        return string.Create(
            provider: CultureInfo.InvariantCulture,
            handler: $"{(sharpness * 100f):0.#}%"
        );
    }

    /// <inheritdoc/>
    public CommandResult Apply(Principal principal, QualityTier tier, WorldQualityPreset preset, string table) {
        SubmitLever(
            link: link,
            principal: principal,
            name: WorldSessionLevers.Shadows,
            a: ((int)preset.Shadows)
        );
        SubmitLever(
            link: link,
            principal: principal,
            name: WorldSessionLevers.AmbientOcclusion,
            a: (preset.AmbientOcclusion
            ? 1.0
            : 0.0)
        );
        SubmitLever(
            link: link,
            principal: principal,
            name: WorldSessionLevers.Temporal,
            a: (preset.Temporal
            ? 1.0
            : 0.0)
        );
        SubmitLever(
            link: link,
            principal: principal,
            name: WorldSessionLevers.RenderScale,
            b: ((double)(preset.DynamicResolution ? WorldRenderScaleOperation.Auto : WorldRenderScaleOperation.Off)),
            a: 0.0
        );

        link.SubmitSessionLever(lever: WorldSessionLevers.ShadowPolicy(preset: preset), principal: principal);
        link.SubmitSessionLever(lever: WorldSessionLevers.DistantShadowPolicy(preset: preset), principal: principal);
        link.SubmitSessionLever(lever: WorldSessionLevers.FarShadowPolicy(preset: preset), principal: principal);
        link.SubmitSessionLever(lever: WorldSessionLevers.ShadowTexelsPolicy(preset: preset), principal: principal);
        link.SubmitSessionLever(lever: WorldSessionLevers.ReflectionsPolicy(reflections: preset.Reflections), principal: principal);
        link.SubmitSessionLever(lever: WorldSessionLevers.SurfaceQualityPolicy(surface: preset.Surface), principal: principal);
        link.SubmitSessionLever(lever: WorldSessionLevers.ParkingPolicy(parking: preset.Parking), principal: principal);
        link.SubmitSessionLever(lever: WorldSessionLevers.ParticleQualityPolicy(particles: preset.Particles), principal: principal);
        link.SubmitSessionLever(lever: WorldSessionLevers.IndirectBudgetPolicy(preset: preset), principal: principal);
        link.SubmitSessionLever(lever: new WorldSessionLever(Section: WorldSection.Render, Name: WorldSessionLevers.NestedTable, A: 0d, View: table), principal: principal);
        SubmitLever(
            link: link,
            principal: principal,
            name: WorldSessionLevers.SkyQuality,
            a: ((double)preset.Sky)
        );
        var rate = (preset.ViewsRate ?? SdfViewsRate.Full);

        link.SubmitSessionLever(lever: WorldSessionLevers.ViewsRatePolicy(rate: rate), principal: principal);
        link.SubmitSessionLever(lever: WorldSessionLevers.TolerancePolicy(tolerance: preset.Tolerance), principal: principal);
        SubmitLever(link, principal, WorldSessionLevers.SkyFieldScale, preset.SkyFieldScale);
        SubmitLever(link, principal, WorldSessionLevers.BloomQuality, ((double)preset.Bloom));
        SubmitLever(link, principal, WorldSessionLevers.RayQueries, (preset.RayQueries ? 1.0 : 0.0));
        SubmitLever(link, principal, WorldSessionLevers.Indirect, ((double)(preset.Indirect ?? SdfIndirectTier.Off)));
        SubmitLever(link, principal, WorldSessionLevers.RenderScale,
            WorldRenderScaleTiers.Scale(tier: preset.RenderScaleFloor), b: ((double)WorldRenderScaleOperation.Floor),
            section: WorldSection.Views);
        // The echo formats inside the last lever's completion — every setting has applied (or the last was
        // refused) by the time formatEcho runs, since loopback drains each inline before its Submit* returns.
        return link.SubmitSynchronous(
            onAccepted: () => new CommandResult(Output: DescribeQuality()),
            payload: new WorldSubmissionPayload.Lever(Value: WorldSessionLevers.ToleranceScalePolicy(scale: preset.ToleranceScale, reference: false)),
            principal: principal,
            verb: "world.quality"
        );
    }
    /// <inheritdoc/>
    public IEnumerable<CommandDefinition> GetCommands() {
        yield return BloomCommand();
        yield return ToleranceCommand();
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: "world.sky-layer",
            description: $"Auditions the sky rows printed by world.lighting: {WorldSkyLayerForms.Spelling}. Session-only; mute takes precedence over solo.",
            forms: WorldSkyLayerForms,
            handler: (context, args) => {
                CommandResult Echo() => new(Output: $"[world.sky-layer: solo={((settings.SkyLayers.Solo < 0) ? "off" : settings.SkyLayers.Solo.ToString(provider: CultureInfo.InvariantCulture))} | {string.Join(separator: " | ", values: Enumerable.Range(0, (server.ReadView(context: context).Definition.Render.Sky?.Layers?.Count ?? 0)).Select(selector: index => $"sky[{index}] muted={settings.SkyLayers.Muted(index: index)} included={settings.SkyLayers.Includes(index: index)}"))}]");
                if (args.Count == 0) { return Echo(); }
                var solo = args.Is(index: 0, value: "solo");
                var index = -1;
                var off = (solo && (args.Count == 2) && args.Is(index: 1, value: "off"));
                var mute = ((args.Count == 3) ? ParseOnOff(token: args[2]) : null);

                if ((!solo && !args.Is(index: 0, value: "mute")) || (args.Count != (solo ? 2 : 3)) || (!solo && (mute is null)) ||
                    (!off && (!int.TryParse(args[1], CultureInfo.InvariantCulture, out index) || (index < 0) || (index >= (server.ReadView(context: context).Definition.Render.Sky?.Layers?.Count ?? 0))))) {
                    return WorldSkyLayerForms.Refuse();
                }
                return SubmitLever(link, context.Principal, (solo ? WorldSessionLevers.SkySolo : WorldSessionLevers.SkyMute), index, Echo, ((mute == true) ? 1d : 0d));
            });
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: "world.shadows",
            forms: WorldShadowsForms,
            description: $"Selects the shadow tier ENGINE-WIDE, live: {WorldShadowsForms.Spelling} — no argument echoes the current tier. High renders every shadow cascade at 2048 texels a side, medium at 1024 and low at 512, each at a quarter of the memory and fill of the tier above; a change of tier rebuilds each view's graph once. Off, every light goes unshadowed and no cascade renders or is held.",
            handler: (context, args) => {
                if (args.Count == 0) {
                    return new CommandResult(Output: ShadowEcho(settings: settings));
                }

                ShadowTier? tier = null;

                if ((args.Count == 1) && Enum.TryParse(value: args[0], ignoreCase: true, result: out ShadowTier parsed) &&
                    args.Is(index: 0, value: ShadowTierName(tier: parsed))) {
                    tier = parsed;
                }

                if (tier is not { } selected) {
                    return WorldShadowsForms.Refuse(args: in args, got: args[0].ToString());
                }

                // The echo formats INSIDE SubmitLever's completion — after the lever has applied (or been refused),
                // never a live read taken separately and possibly before that.
                return SubmitLever(
                    link: link,
                    principal: context.Principal,
                    name: WorldSessionLevers.Shadows,
                    a: ((int)selected),
                    formatEcho: () => new CommandResult(Output: ShadowEcho(settings: settings))
                );
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: "world.ao",
            forms: WorldAoForms,
            description: $"Toggles ambient occlusion engine-wide, live (no rebuild): {WorldAoForms.Spelling} — no argument echoes the current state. AO darkens creases and contact seams; turning it off skips the surface pass's screen-space occlusion taps (a small GPU saving, see world.counters gpu).",
            handler: (context, args) => {
                if (args.Count == 0) {
                    return new CommandResult(Output: $"[world.ao: {(settings.AmbientOcclusion
                        ? "on"
                        : "off")} | gradient-scaled]");
                }

                var on = ParseOnOff(token: args[0]);

                if (on is not { } resolved) {
                    return WorldAoForms.Refuse(args: in args, got: args[0].ToString());
                }

                return SubmitLever(
                    link: link,
                    principal: context.Principal,
                    name: WorldSessionLevers.AmbientOcclusion,
                    a: (resolved
                    ? 1.0
                    : 0.0),
                    formatEcho: () => new CommandResult(Output: $"[world.ao: {(settings.AmbientOcclusion
                    ? "on"
                    : "off")}]")
                );
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: "world.rays",
            forms: WorldRaysForms,
            description: $"Switches whether the indirect volume's background rays (the probe trace, the relight's shadow rays and the camera sample) take the GPU's ray hardware, live: {WorldRaysForms.Spelling} — no argument echoes the state and whether the device has ray queries (world.counters gpu's capabilities line, optional=). Off, or on a device without them, they take the software walk, which answers the same hits; sdf.mesh-gi's gpu-query-* counters read the hardware's share.",
            handler: (context, args) => {
                if (args.Count == 0) {
                    return new CommandResult(Output: $"[world.rays: {(settings.RayQueries ? "on" : "off")}]");
                }

                if (ParseOnOff(token: args[0]) is not { } resolved) {
                    return WorldRaysForms.Refuse(args: in args, got: args[0].ToString());
                }

                return SubmitLever(
                    link: link,
                    principal: context.Principal,
                    name: WorldSessionLevers.RayQueries,
                    a: (resolved ? 1.0 : 0.0),
                    formatEcho: () => new CommandResult(Output: $"[world.rays: {(settings.RayQueries ? "on" : "off")}]")
                );
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: "world.reflections",
            forms: WorldReflectionsForms,
            description: $"Sets the screen-space reflections the temporal views trace, live: {WorldReflectionsForms.Spelling} — no argument echoes the setting. On traces a mirror ray for each cell the light tolerance shares a smooth term across (world.tolerance light: every glossy pixel under one pixel, one pixel of each 2 by 2 block a frame from one pixel up, the block's pixels taking turns), and off leaves every glossy surface the irradiance volume's reflection; a change of cell rebuilds each view's graph once. A pixel traces where its reflection could move it by the value tolerance (world.tolerance value, in levels of 256 of the light a surface returns), and a ray that traces marches at most {SdfScreenReflections.Reads} reads of the reflection pyramid. The device table's row (render.devices, world.quality) sets it too. world.counters gpu pass sdf.world$views-reflections counts the rays (texels) and the reads (steps), split into a detail row by what each ray answered, then the pixels answered from them (texels) with the history reads re-aimed along each pixel's own mirror ray (steps), in the last row ({string.Join(separator: ", ", values: Puck.Shaders.SdfWorldPackage.ReflectionOutcomes)}).",
            handler: (context, args) => {
                CommandResult Echo() => new(Output: $"[world.reflections: {ReflectionsName(reflections: settings.Reflections)}]");
                if (args.Count == 0) { return Echo(); }
                if (args.Count > 1) { return WorldReflectionsForms.Refuse(); }

                var traces = args[0] switch {
                    "off" => 0,
                    "on" => 1,
                    _ => -1,
                };

                if (traces < 0) { return WorldReflectionsForms.Refuse(args: in args, got: args[0].ToString()); }
                return SubmitLever(link: link, principal: context.Principal, name: WorldSessionLevers.Reflections, a: traces, b: 0, formatEcho: Echo);
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: "world.views-rate",
            forms: WorldViewsRateForms,
            description: $"Sets the bounds a moving view of the binned temporal views holds its tiles within, live: {WorldViewsRateForms.Spelling} — no argument echoes them with the interval a held tile shades at. The interval is the tolerance's (world.tolerance lag): from four frames of lag the surface pass holds each 8 by 8 tile whose shading inputs did not change and the view shades it whole one frame in four, and under that every tile shades on every frame. While the view moves a tile holds only within the bounds: <detail>, from 0 to 1, is the most contrast a pixel's neighbourhood may show and the pixel still be carried, and <lobe>, zero or more, the most of a material's narrowest specular lobe the eye may cross over the interval; at 0 0 a moving view shades every tile. A change restarts each view's colour history. The quality preset (world.quality, render.devices) sets the bounds too. world.counters gpu pass sdf.world$views-bins reads each tile in the row of what it did: rate-held, rate-turn, or the cause it shaded for.",
            handler: (context, args) => {
                var render = server.ReadView(context: context).Render;

                CommandResult Echo() {
                    var rate = (settings.ViewsRate ?? SdfViewsRate.Full);

                    return new(Output: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[world.views-rate: {(settings.HeldRate(render: render)?.Interval ?? 1)} detail={rate.Detail} lobe={rate.Lobe}]"));
                }
                if (args.Count == 0) { return Echo(); }
                if ((args.Count != 2) ||
                    !float.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var detail) ||
                    !float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var lobe)) {
                    return WorldViewsRateForms.Refuse(args: in args, got: args[0].ToString());
                }
                var policy = ((settings.ViewsRate ?? SdfViewsRate.Full) with { Detail = detail, Lobe = lobe });

                if (policy.Refusal(path: WorldSessionLevers.ViewsRate) is not null) {
                    return WorldViewsRateForms.Refuse(args: in args, got: $"{args[0]} {args[1]}");
                }
                return link.SubmitSynchronous(
                    onAccepted: Echo,
                    payload: new WorldSubmissionPayload.Lever(Value: WorldSessionLevers.ViewsRatePolicy(rate: policy)),
                    principal: context.Principal,
                    verb: "world.views-rate"
                );
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: "world.styled",
            description: $"Material styling, live: {WorldStyledForms.Spelling}. No argument echoes the mode. Off suppresses authored styles, including each world's render.styled default. On restores the authored styles. Presentation only, under the render grant.",
            forms: WorldStyledForms,
            handler: (context, args) => {
                CommandResult Echo() => new(Output: $"[world.styled: {(settings.Styled ? "on" : "off")}]");
                if (args.Count == 0) { return Echo(); }
                if (args.Count != 1) { return WorldStyledForms.Refuse(); }
                var on = (args.Is(index: 0, value: "toggle") ? !settings.Styled : ParseOnOff(token: args[0]));

                if (on is not { } resolved) { return WorldStyledForms.Refuse(); }
                return SubmitLever(link: link, principal: context.Principal, name: WorldSessionLevers.Styled,
                    a: (resolved ? 1d : 0d), formatEcho: Echo);
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable, name: "world.shade", forms: WorldShadeForms,
            description: $"Selects authored shading programs or the material layers in one build for measurement: {WorldShadeForms.Spelling}.",
            handler: (context, args) => {
                CommandResult Echo() => new(Output: $"[world.shade: {(settings.ShadePrograms ? "programs" : "layers")}]");
                if (args.Count == 0) { return Echo(); }
                if ((args.Count == 2) && args.Is(index: 0, value: "default")) {
                    var name = args[1].ToString();
                    var program = settings.NamedShade(name: name);

                    if ((name != "document") && (program is null)) { return CommandResult.Error(output: $"[world.shade: no admitted program named '{name}' in this scene]"); }
                    var payload = ((program is null) ? null : System.Text.Json.JsonSerializer.Serialize(program.Definition, WorldJsonContext.Default.SdfShadeDefinition));

                    return link.SubmitSynchronous(
                        onAccepted: () => new CommandResult(Output: $"[world.shade default: {name}]"),
                        payload: new WorldSubmissionPayload.Lever(Value: new WorldSessionLever(WorldSection.Render, WorldSessionLevers.ShadeDefault, 0, View: payload)),
                        principal: context.Principal,
                        verb: "world.shade"
                    );
                }
                if ((args.Count != 1) || (!args.Is(index: 0, value: "programs") && !args.Is(index: 0, value: "layers"))) { return WorldShadeForms.Refuse(); }
                return SubmitLever(link: link, principal: context.Principal, name: WorldSessionLevers.ShadePrograms,
                    a: (args.Is(index: 0, value: "programs") ? 1d : 0d), formatEcho: Echo);
            });
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: "world.cadence",
            forms: WorldCadenceForms,
            description: $"Toggles the unchanged-frame cadence gate live (no rebuild): {WorldCadenceForms.Spelling}. On, a frame whose render inputs match the previous one re-composites the retained image (pixel-identical); off renders every frame, so world.counters gpu measures a still scene. Ships ON. Status also names what moved the frames' render inputs: a count for each input of the tables (the irradiance publication, the lights, the sky, the transforms) or of a view's pass block (its exposure, the metered light, the camera) that differed from the frame before, and the inputs of each of the latest frames, so a still scene that renders names what keeps it rendering. Transforms are named by the kind of owner whose rows moved, the tag its seats carry, with the rows that changed (slots.articulated changed=3), the sky by its block or authored layer (sky.block, sky.layer[n]) and the bounded media by volume[n].",
            handler: (context, args) => {
                if (
                    (args.Count == 0) ||
                    args.Is(
                    index: 0,
                    value: "status"
                )
                ) {
                    var moved = ((renderProbe?.Residency is { } node)
                        ? node.CadenceMoves.Describe()
                        : "[world.cadence moved: renderer not built yet]");

                    return new CommandResult(Output: $"{CadenceEcho(settings: settings)}\n{moved}");
                }

                if (ParseOnOff(token: args[0]) is not { } state) {
                    return WorldCadenceForms.Refuse(args: in args, got: args.Tail(start: 0).ToString());
                }

                return SubmitLever(
                    link: link,
                    principal: context.Principal,
                    name: WorldSessionLevers.CadenceGate,
                    a: (state
                    ? 1.0
                    : 0.0),
                    formatEcho: () => new CommandResult(Output: CadenceEcho(settings: settings))
                );
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: "world.cull",
            forms: WorldCullForms,
            description: $"Selects how much of the mesh draws the raster passes skip, live (no rebuild): {WorldCullForms.Spelling} (on is occlusion). occlusion, the default, draws each view's mesh pass in two phases, what the previous frame found visible and then what the GPU finds newly visible against the first phase's depth, on top of the box cull. The far cascade additionally rejects casters outside current receiver coverage and occludes entry depth in light space; exit and glass lists remain independent of entry visibility. Receiver-conditioned far layers refresh together. camera keeps camera occlusion but uses box-only cascades, isolating caster culling. frustum keeps the box cull alone: each view's mesh and glass passes draw only the draws whose box may lie in the view's frustum before the far distance, and each shadow cascade only those in its light's box; off draws every draw everywhere. world.counters gpu measures what each level saves (draws, vertices, fragments); the image is the same at every level.",
            handler: (context, args) => {
                CommandResult Echo() => new(Output: $"[world.cull: {settings.Cull.ToString().ToLowerInvariant()}]");

                if ((args.Count == 0) || args.Is(index: 0, value: "status")) {
                    return Echo();
                }

                var level = ((args.Count != 1) ? ((SdfMeshCullLevel?)null) : args[0] switch {
                    "on" or "occlusion" => SdfMeshCullLevel.Occlusion,
                    "camera" => SdfMeshCullLevel.Camera,
                    "frustum" => SdfMeshCullLevel.Frustum,
                    "off" => SdfMeshCullLevel.Off,
                    _ => ((SdfMeshCullLevel?)null),
                });

                if (level is not { } selected) {
                    return WorldCullForms.Refuse(args: in args, got: args.Tail(start: 0).ToString());
                }

                return SubmitLever(
                    link: link,
                    principal: context.Principal,
                    name: WorldSessionLevers.Cull,
                    a: ((double)selected),
                    formatEcho: Echo
                );
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: "world.detail",
            forms: WorldDetailForms,
            description: $"Selects which levels of detail of the baked meshes the raster passes draw, live (no rebuild): {WorldDetailForms.Spelling}. auto, the default, has each view's mesh pass draw each mesh at the coarsest level whose recorded error projects to at most {SdfMeshDetail.CoarserPixels} display pixels over the nearest point of its box, going back to a finer one when the level it drew shows more than {SdfMeshDetail.FinerPixels} pixels, and each shadow cascade at the coarsest level within one of its texels; the glass pass, and a mesh whose draw no host box bounds, draw the mesh's own triangles. A level number, from 0 (each mesh's own triangles) to the chain's coarsest (SdfMeshCollapse.CellShares), draws that level everywhere (a mesh's coarsest where it has fewer), so a capture shows what a level changes. world.counters gpu measures what each saves (vertices).",
            handler: (context, args) => {
                CommandResult Echo() => new(Output: $"[world.detail: {DetailName(level: settings.Detail)}]");

                if ((args.Count == 0) || args.Is(index: 0, value: "status")) {
                    return Echo();
                }

                var level = ((args.Count != 1) ? ((SdfMeshDetailLevel?)null)
                    : (args.Is(index: 0, value: "auto") ? SdfMeshDetailLevel.Auto
                    : ((int.TryParse(s: args[0], provider: System.Globalization.CultureInfo.InvariantCulture, result: out var forced) && (forced >= 0) && (forced <= SdfMeshCollapse.CellShares.Length))
                        ? ((SdfMeshDetailLevel)(forced + 1))
                        : ((SdfMeshDetailLevel?)null))));

                if (level is not { } selected) {
                    return WorldDetailForms.Refuse(args: in args, got: args.Tail(start: 0).ToString());
                }

                return SubmitLever(
                    link: link,
                    principal: context.Principal,
                    name: WorldSessionLevers.Detail,
                    a: ((double)selected),
                    formatEcho: Echo
                );
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: "world.rates",
            forms: WorldRatesForms,
            description: $"Selects which presentation work updates less often when it is far or small on screen, live (no rebuild): {WorldRatesForms.Spelling} (toggle turns every lever off when all are on, else on), the levers bodies (a body's pose at least 30 times a second at or below 30 pixels per metre and 15 at or below 15 or while only its shadow, an undisplayed view or a reader of its parts may show it, held while nothing may, its root followed every frame), views (a nested portal or session view at least 30 times a second at or below 120 display pixels high and 15 at or below 60), screens (a screen's source upload at least 30 times a second at or below its native height on the display and 15 at or below half of it), shadow-far (the far shadow cascade refreshed at least 30 times a second, its fit held between) and shadow-distant (the distant shadow map held while the light turns within its authored tolerance and the eye stays in its cell; off, it is drawn again on every frame the light moves; either way a changed static draw redraws it). Each tier is a floor held by presentation time, so slow or uneven frames never lower it; on a fixed signal its period is whole refreshes, under lockstep whole ticks. A rated update lands early rather than on a frame that runs a simulation step when a frame without one serves it. Every lever ships on. Presentation only: the simulation ticks every body and every machine runs at its own rate. The echo prints the display and grid the levers hold by, each tier's period (period-ms) and each lever's longest interval between updates at each tier over the last one to two seconds (longest-ms, '-' for none), which stays within a millisecond of the period unless a frame arrives later than the one before it. world.counters sdf.rates counts what each held; world.counters gpu shows the far cascade standing between refreshes.",
            handler: (context, args) => {
                CommandResult Echo() => new(Output: RatesEcho(settings: settings));

                if ((args.Count == 0) || args.Is(index: 0, value: "status")) {
                    return Echo();
                }

                var rates = settings.UpdateRates;
                SdfUpdateRates? selected = null;

                if ((args.Count == 1) && args.Is(index: 0, value: "toggle")) {
                    selected = ((rates == SdfUpdateRates.All) ? SdfUpdateRates.None : SdfUpdateRates.All);
                } else if ((args.Count == 1) && (ParseOnOff(token: args[0]) is { } all)) {
                    selected = (all ? SdfUpdateRates.All : SdfUpdateRates.None);
                } else if ((args.Count == 2) && (RatesLever(token: args[0]) is { } lever) && (ParseOnOff(token: args[1]) is { } on)) {
                    selected = (on ? rates | lever : rates & ~lever);
                }

                if (selected is not { } chosen) {
                    return WorldRatesForms.Refuse(args: in args, got: args.Tail(start: 0).ToString());
                }

                return SubmitLever(
                    link: link,
                    principal: context.Principal,
                    name: WorldSessionLevers.Rates,
                    a: ((double)chosen),
                    formatEcho: Echo
                );
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: "world.indirect",
            description: $"Selects the indirect-light tier: {WorldIndirectForms.Spelling}. Medium and high size the baked-mesh path's irradiance volume; off keeps the medium volume's occlusion of the traced lights and the reflected sky and applies none of its light. No argument reads the selected tier.",
            forms: WorldIndirectForms,
            handler: (context, args) => {
                CommandResult Echo() => new(Output: $"[world.indirect: {settings.IndirectTier.ToString().ToLowerInvariant()}]");
                if (args.Count == 0) { return Echo(); }
                var tier = ((args.Count != 1) ? ((SdfIndirectTier?)null) : args[0] switch {
                    "off" => SdfIndirectTier.Off,
                    "medium" => SdfIndirectTier.Medium,
                    "high" => SdfIndirectTier.High,
                    _ => ((SdfIndirectTier?)null),
                });

                if (tier is not { } selected) {
                    return WorldIndirectForms.Refuse();
                }
                return SubmitLever(link: link, principal: context.Principal, name: WorldSessionLevers.Indirect,
                    a: ((int)selected), formatEcho: Echo);
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.exposure",
            description: $"Reads or pins the camera exposure: {WorldExposureForms.Spelling}. No argument echoes the world's render.exposure (mode, ev100, bounds, compensation, adaptation, local adaptation), the session's pin and, for each view of the world's latest frame, the EV100 it renders at, its multiplier per nit and the luminance its meter read about the camera (none while the irradiance volume has no probe there, or the exposure is manual). 'pin <ev100>' holds every view the session presents, nested worlds included, manual at that EV100 with no local adaptation, as render.exposure.hold does; 'pin' alone holds the first view's current EV100; 'pin off' releases it. Presentation only: the pin never reaches the document or simulation state.",
            forms: WorldExposureForms,
            handler: (context, args) => {
                var exposure = WorldRenderExposure.Resolve(exposure: server.ReadView(context: context).Definition.Render.Exposure);
                var authored = string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, $"mode={exposure.Mode.ToString().ToLowerInvariant()} ev100={exposure.Ev100:0.##} minimum={exposure.Minimum:0.##} maximum={exposure.Maximum:0.##} compensation={exposure.Compensation:0.##} adaptation={exposure.Adaptation:0.##}s local={exposure.Local:0.##} band={exposure.Band:0.##} low={exposure.Low:0.##} high={exposure.High:0.##} center={exposure.Center:0.##}");

                string Pin() => ((settings.ExposurePin is { } pinned) ? pinned.ToString(format: "0.##", provider: CultureInfo.InvariantCulture) : "off");
                // The lever lands through the server, after this answer: echo what was asked.
                static Func<CommandResult> PinEcho(string pin) => () => new(Output: $"[world.exposure: pin={pin}]");

                if (args.Count > 0) {
                    if ((args[0] is not "pin") || (args.Count > 2)) {
                        return WorldExposureForms.Refuse();
                    }
                    if ((args.Count == 2) && (args[1] is "off")) {
                        return SubmitLever(link: link, principal: context.Principal, name: WorldSessionLevers.ExposurePin, a: 0d, b: 0d, formatEcho: PinEcho(pin: "off"));
                    }

                    float ev100;

                    if (args.Count == 2) {
                        if (!args.TryFloats(count: 1, start: 1, values: out var values) || !float.IsFinite(f: values[0]) || (values[0] < SdfPhotometry.MinimumEv100) || (values[0] > SdfPhotometry.MaximumEv100)) {
                            return WorldExposureForms.Refuse();
                        }
                        ev100 = values[0];
                    } else if ((renderProbe.Residency?.Exposures.Ev100Of(view: 0) is { } current) && float.IsFinite(f: current)) {
                        ev100 = current;
                    } else {
                        return CommandResult.Error(output: "[world.exposure: no view has rendered an exposure to pin yet; name the EV100]");
                    }
                    return SubmitLever(link: link, principal: context.Principal, name: WorldSessionLevers.ExposurePin, a: ev100, b: 1d, formatEcho: PinEcho(pin: ev100.ToString(format: "0.##", provider: CultureInfo.InvariantCulture)));
                }
                if (renderProbe.Residency is not { } node) {
                    return new CommandResult(Output: $"[world.exposure: {authored} pin={Pin()}; renderer not built yet]");
                }

                return new CommandResult(Output: $"[world.exposure: {authored} pin={Pin()}; {string.Join(separator: "; ", values: node.Exposures.Describe())}]");
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.residency",
            description: $"Reads every residency held by the presentation's world package, including routed and session views: {WorldResidencyForms.Spelling} (metres, default 8). Each report names its diagnostic residency-id, independent of its display name. Echoes the latest bake's groups and when they landed (finished) and became resident (their words in the mesh region), counted from the bake's start, both for every group and for the groups whose planned box lies within the radius of the primary seat's camera (the occupied area; a body's dormant forms, which no view draws, are left out), with when half and nine tenths of those landed and which landed last; its store loads and their span; the time its plan and restart took; the resident meshes' region bytes by level of detail; the store's reads, bytes and read and decode thread-seconds; the mesh region's held, used, written and owed bytes and the frames and seconds it owed words; the fixed cost: the tables' device-local and host-visible bytes and region host copies less the mesh region, beside the mesh region's own; the latest program's instances, words, builds and its emission and build milliseconds; which buffer each shared lighting publication (the screens' emission, the sky environment) binds into the views, published or neutral, with its generation, label and whether the frame's latch allows it (lighting-bind); and the irradiance volume's probe cache bytes. 'pending' marks a time not reached yet. 'groups' lists instead each residency's bake groups in plan order, one line each: the group's id, its kind (world, dynamic slot, static or union with its instances), its first instance's placement or body and creation as authored, its shape= key (every tier and pose of the group shares it) and geometry= key (the stored mesh's, which the bake-begun log line and mesh audit print alike), its tier and rungs, materials, instruction count, the frame inputs it reads and the facts that split it (glass, shadowless, displaced, clamped, fitted). With a filter it lists only the groups the filter matches (the id in decimal, a prefix of either key in hexadecimal, or text in the placement or creation name), each followed by its instructions in program order, so two groups' listings diff to what splits them. With --file <path>, last, the listing is written to that file on the World's machine instead of echoed, so two builds' listings diff without the console; only a local principal (the console or a local seat) may write one. Presentation only; reads change nothing.",
            forms: WorldResidencyForms,
            handler: (context, args) => {
                var radius = 8f;
                var groups = args.Is(index: 0, value: "groups");
                // The listing's file, after --file; its argument runs to the end, so a path may hold spaces.
                var fileAt = -1;
                string? file = null;

                if (groups) {
                    for (var at = 1; (at < args.Count); at++) {
                        if (args.Is(index: at, value: "--file")) {
                            fileAt = at;
                            break;
                        }
                    }
                    if ((fileAt == (args.Count - 1)) || (((fileAt < 0) ? args.Count : fileAt) > 2)) { return WorldResidencyForms.Refuse(args: in args); }
                    if (fileAt > 0) {
                        // A file is written on the machine the World runs on, which only a local principal may reach.
                        if (CommandAudience.Local.RefuseForm(principal: context.Principal, verb: "world.residency", form: "--file writes on the host's machine") is { } refusal) {
                            return refusal;
                        }
                        file = PuckPaths.Normalize(path: args.Tail(start: (fileAt + 1)));
                    }
                } else if (args.Count == 1) {
                    if (!args.TryFloats(count: 1, start: 0, values: out var values) || !float.IsFinite(f: values[0]) || (values[0] < 0f)) {
                        return WorldResidencyForms.Refuse(args: in args, got: args[0].ToString());
                    }
                    radius = values[0];
                } else if (args.Count > 1) {
                    return WorldResidencyForms.Refuse(args: in args);
                }
                if (renderProbe.Residency is not { } node) {
                    return new CommandResult(Output: "[world.residency: renderer not built yet]");
                }

                var filter = ((groups && (((fileAt < 0) ? args.Count : fileAt) == 2)) ? args[1].ToString() : null);

                IEnumerable<string> Describe(SdfWorldResidency residency) => (groups
                    ? [residency.MeshPathBake.ListGroups(filter: filter).TrimEnd(trimChar: '\n')]
                    : residency.DescribeResidency(radius: radius, composition: (ReferenceEquals(objA: residency, objB: node) ? renderProbe.Composition : null)));
                var reports = (renderProbe.Views?.DescribeResidencies(describe: Describe) ?? [.. Describe(residency: node)]);
                var text = string.Join(separator: Environment.NewLine, values: reports);

                if (!groups && (renderProbe.Views?.UnloadedWorlds() is { Count: > 0 } unloaded)) {
                    text += $"{Environment.NewLine}unloaded=[{string.Join(separator: ", ", values: unloaded)}]";
                }

                if (file is null) {
                    return new CommandResult(Output: $"[world.residency: {text}]");
                }
                try {
                    File.WriteAllText(contents: (text + Environment.NewLine), path: file);
                } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)) {
                    return CommandResult.Error(output: $"[world.residency: {exception.Message}]");
                }
                return new CommandResult(Output: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[world.residency: wrote {reports.Count} residencies' groups, {text.Length} characters, to {file}]"));
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.mesh.posed",
            description: $"Audits the presentation residency's pose table, the place each posed draw's vertices are fetched from: {WorldMeshPosedForms.Spelling}. On, each upload copies its ring slot's table as the views read it and, once that slot's next upload has waited its fence, compares every row word and set row with what the frame thread laid; off stops. Bare reports whether it is armed, the uploads compared, those whose device table held a word not laid, and the latest such upload's first rows (row, device word, laid word, whether the row is posed). Diagnostic only; no simulation state changes.",
            forms: WorldMeshPosedForms,
            handler: (context, args) => {
                if (args.Count > 2) { return WorldMeshPosedForms.Refuse(args: in args); }
                if (renderProbe.Residency?.Tables is not { } tables) {
                    return new CommandResult(Output: "[world.mesh.posed: renderer not built yet]");
                }
                if (args.Count >= 1) {
                    var form = args[0].ToString();

                    if ((form is not ("on" or "off")) || ((form == "off") && (args.Count == 2))) { return WorldMeshPosedForms.Refuse(args: in args, got: form); }
                    tables.ArmPoseAudit(armed: (form == "on"), filter: ((args.Count == 2) ? args[1].ToString() : null));
                }
                return new CommandResult(Output: $"[world.mesh.posed: {tables.DescribePoseAudit()}]");
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.occluders",
            description: "Reads the analytic occluders the presentation's residency last packed (a creation's `occlusion`, an authored render.lighting occluder row): how many, and for each its source (the body, the placement and the creation it shows, or the authored row), its solid (sphere, capsule or box), centre, radius, half segment or half axes, reach, strength, shadow, softness, the frame slots of the body whose own surfaces it skips, and whether the first view's mask keeps it. World units. Presentation only; reads change nothing.",
            handler: (context, args) => {
                if (CommandResult.RequireNoArguments(args: in args, verb: "world.occluders") is { } refusal) {
                    return refusal;
                }
                if (renderProbe.Residency?.Frame is not { } frame) {
                    return new CommandResult(Output: "[world.occluders: renderer not built yet]");
                }

                return new CommandResult(Output: $"[world.occluders: {DescribeOccluders(frame: frame)}]");
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.texts",
            description: "Reads the boot world's math text paints (a text paint with math: true) as the latest frame laid them out: for each, its slot, the engine formulas it brings in (@formula), the term it highlights, the live values it shows, its scroll (the share asked of the paint's scroll template, and the offset shown against the most it can scroll, in the paint frame's units), its lines, its laid-out height against its box's, and the glyphs it packed. Presentation only; reads change nothing.",
            handler: (context, args) => {
                if (CommandResult.RequireNoArguments(args: in args, verb: "world.texts") is { } refusal) {
                    return refusal;
                }
                if (renderProbe.MathTexts is not { } describe) {
                    return new CommandResult(Output: "[world.texts: presenter not built yet]");
                }

                var lines = describe();

                return new CommandResult(Output: ((lines.Count == 0)
                    ? "[world.texts: no math text laid out]"
                    : string.Join(separator: Environment.NewLine, values: lines.Select(selector: static line => $"[world.texts: {line}]"))));
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.probe",
            description: $"Reads the settled irradiance probes about a receiver: {WorldProbeForms.Spelling}. A changing trace or pending publication is marked unsettled with the published GPU and live CPU windows. Otherwise echoes spacing, window, answering corners, total weight, the highest-weight picked probe and settled stamp for a receiver facing the normal (up by default), then each corner ordered by descending weight (with level, cell, relocated position, offset, back-face share, validity, sweeps, measured cubes' mean sky and luminance, and weight terms: trilinear share, positive normal cosine, octahedral depth visibility and final weight). 'pick' prints only the highest-weight probe at the named receiver together with its six cube faces (+X/-X/+Y/-Y/+Z/-Z). reference-clear is the exact static-mesh segment check for diagnosing sampling; it never changes the gather.",
            forms: WorldProbeForms,
            handler: (context, args) => {
                var pickedOnly = ((args.Count > 0) && args.Is(index: 0, value: "pick"));
                var start = (pickedOnly ? 1 : 0);
                var coords = (args.Count - start);

                if (((coords != 3) && (coords != 6)) || !args.TryFloats(count: coords, start: start, values: out var values) || values.Any(predicate: static value => !float.IsFinite(f: value))) {
                    return WorldProbeForms.Refuse();
                }

                var normal = ((coords == 6) ? new System.Numerics.Vector3(x: values[3], y: values[4], z: values[5]) : System.Numerics.Vector3.UnitY);

                if (normal.LengthSquared() <= 0f) {
                    return CommandResult.Error(output: "[world.probe: the normal must not be zero]");
                }
                if (renderProbe.Residency is not { } node) {
                    return new CommandResult(Output: "[world.probe: renderer not built yet]");
                }

                return new CommandResult(Output: string.Join(separator: Environment.NewLine,
                    values: node.MeshIrradiance.DescribeProbes(
                        measurementStamp: MeasurementState.Stamp(state: measurement),
                        normal: System.Numerics.Vector3.Normalize(value: normal),
                        pickedOnly: pickedOnly,
                        point: new System.Numerics.Vector3(x: values[0], y: values[1], z: values[2]))));
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: "world.render-scale",
            forms: WorldRenderScaleForms,
            description: $"Controls view resolution with {WorldRenderScaleForms.Spelling}. No argument echoes the ceiling the view allocates now, its saved quality floor, the range (floor..ceiling) a pin holds and adaptation moves within, which tops out at three-quarter for a native ceiling since an adapting view reconstructs, and the grid and signal. A pin is read on the tiers' 1/255 lattice, so 0.5 and 50% are quarter; it stays inside the range except that pin 1 explicitly renders player views at native resolution with the selected temporal mode. Auto releases the pin and restores the adaptive ceiling. A raised ceiling can rebuild the graph once. A lowered ceiling gives its storage back once it has stood a while. The floor defaults to Quarter.",
            handler: (context, args) => {
                settings.ReadQuality(definition: server.ReadView(context: context).Definition);
                if (!WorldRenderScaleCommand.TryParse(args: in args, command: out var command, refusal: out var refusal)) {
                    return ((refusal is null) ? WorldRenderScaleForms.Refuse(args: in args, got: args.Tail(start: 0).ToString()) : CommandResult.Error(output: $"[{refusal}]"));
                }
                if (!settings.HasView(view: command.View)) {
                    return CommandResult.Error(output: $"[world.render-scale: unknown view '{command.View}']");
                }
                if (command.Operation == WorldRenderScaleOperation.Echo) {
                    return new CommandResult(Output: RenderScaleEcho(view: command.View));
                }
                if ((command.Operation == WorldRenderScaleOperation.Pin) && !settings.CanPin(command.View, command.Scale, out refusal)) {
                    return CommandResult.Error(output: $"[world.render-scale: {refusal}]");
                }
                var section = (((command.View == "*") && (command.Operation != WorldRenderScaleOperation.Floor))
                    ? WorldSection.Render : WorldSection.Views);

                return link.SubmitSynchronous(
                    onAccepted: () => new CommandResult(Output: RenderScaleEcho(view: command.View)),
                    payload: new WorldSubmissionPayload.Lever(Value: new WorldSessionLever(section, WorldSessionLevers.RenderScale,
                        command.Scale, ((double)command.Operation), View: ((command.View == "*") ? null : command.View))),
                    principal: context.Principal,
                    verb: "world.render-scale"
                );
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: "world.upscale-sharpness",
            forms: WorldUpscaleSharpnessForms,
            description: $"Sets reconstruction sharpness continuously, live: {WorldUpscaleSharpnessForms.Spelling}. Names alias 0/50/100%. A reduced view's spatial resolve is the four-tap bilinear fast path at zero, and any positive value blends toward clamped Catmull-Rom; a temporally resolved view (world.temporal) gets a contrast-adaptive sharpen of that strength where place shows it at its own extent. A native view that does not reconstruct ignores this setting.",
            handler: (context, args) => {
                if (args.Count == 0) {
                    return new CommandResult(Output: $"[world.upscale-sharpness: {UpscaleSharpnessName(sharpness: settings.UpscaleSharpness)}]");
                }

                if (!TryParseUpscaleSharpness(
                    text: args[0],
                    sharpness: out var sharpness
                )) {
                    return WorldUpscaleSharpnessForms.Refuse(args: in args, got: args[0].ToString());
                }

                return SubmitLever(
                    link: link,
                    principal: context.Principal,
                    name: WorldSessionLevers.UpscaleSharpness,
                    a: sharpness,
                    formatEcho: () => new CommandResult(Output: $"[world.upscale-sharpness: {UpscaleSharpnessName(sharpness: settings.UpscaleSharpness)}]")
                );
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: "world.temporal",
            forms: WorldTemporalForms,
            description: $"Controls temporal reconstruction with {WorldTemporalForms.Spelling}. With no arguments, reports the requested mode and the main view's installed jitter period and frame count. Native uses eight samples and a 0.75 grid uses fourteen. In world.counters gpu pass sdf.world$resolve, history-moving counts saturated pixels and history-still counts complete windows as steps, with the corresponding eligible pixels as texels. Off, a reduced view resolves spatially and a native view writes its output directly. A change rebuilds each view's graph beside the installed one. Temporal reconstruction applies to seat views, the operator pose and layout slots naming cameras.",
            handler: (context, args) => {
                if (args.Count == 0) {
                    return new CommandResult(Output: TemporalEcho(settings: settings));
                }

                if (ParseOnOff(token: args[0]) is not { } on) {
                    return WorldTemporalForms.Refuse(args: in args, got: args[0].ToString());
                }

                return SubmitLever(
                    link: link,
                    principal: context.Principal,
                    name: WorldSessionLevers.Temporal,
                    a: (on ? 1.0 : 0.0),
                    formatEcho: () => new CommandResult(Output: TemporalEcho(settings: settings))
                );
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: "world.sky-quality",
            forms: WorldSkyQualityForms,
            description: $"Sets the sky's quality tier, live: {WorldSkyQualityForms.Spelling} — no argument echoes the current tier. A sky layer whose tier lies above it writes no entry and counts no work; below high each kind draws its reduced form (clouds take one thickness tap and three octaves at low, shaded flat, and three octaves at medium; stars stop twinkling at low; an aurora and a noise field take fewer octaves). The world's quality presets set it through their sky row.",
            handler: (context, args) => {
                if (args.Count == 0) {
                    return new CommandResult(Output: SkyQualityEcho(settings: settings));
                }

                WorldSkyTier? tier = args[0].ToString() switch {
                    "low" => WorldSkyTier.Low,
                    "medium" => WorldSkyTier.Medium,
                    "high" => WorldSkyTier.High,
                    _ => null,
                };

                if (tier is not { } chosen) {
                    return WorldSkyQualityForms.Refuse(args: in args, got: args[0].ToString());
                }

                return SubmitLever(
                    link: link,
                    principal: context.Principal,
                    name: WorldSessionLevers.SkyQuality,
                    a: ((double)chosen),
                    formatEcho: () => new CommandResult(Output: SkyQualityEcho(settings: settings))
                );
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: "world.sky-field-scale",
            description: $"Sets the sky field grid independently of the scene grid: {WorldSkyFieldScaleForms.Spelling}. One half evaluates a ceil-half grid and reconstructs it during composition; retained field allocation capacity stays unchanged. No argument echoes the current fraction; quality presets and save retain it.",
            forms: WorldSkyFieldScaleForms,
            handler: (context, args) => {
                CommandResult Echo() => new(Output: $"[world.sky-field-scale: {settings.SkyFieldScale.ToString(format: "0.###", provider: CultureInfo.InvariantCulture)}]");
                if (args.Count == 0) { return Echo(); }
                float? scale = ((args.Count == 1) ? args[0].ToString() switch {
                    "1" => 1f,
                    "0.5" => .5f,
                    _ => null,
                } : null);

                if (scale is not { } chosen) { return WorldSkyFieldScaleForms.Refuse(); }
                return SubmitLever(link: link, principal: context.Principal, name: WorldSessionLevers.SkyFieldScale,
                    a: chosen, formatEcho: Echo);
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: "world.quality",
            forms: WorldQualityForms,
            description: $"Applies one of the world's authored graphics PRESETs (render.low, render.medium, render.high), each bundling the shadow, ambient-occlusion, temporal-reconstruction, dynamic-resolution, tolerance, sky-quality, sky-field-scale and indirect-tier levers, live: {WorldQualityForms.Spelling} — no argument echoes the current settings; next steps low to medium to high and back to low from the preset the shadow tier matches (off is low, high is high, any tier between is medium), so one key cycles them. A preset the world does not author is refused by name. A preset just writes the individual settings (world.shadows/.ao/.temporal/.tolerance still override afterward).",
            handler: (context, args) => {
                if (args.Count == 0) {
                    return new CommandResult(Output: DescribeQuality());
                }

                // The preset table is world data (WorldDefinition.Render), read off the LIVE definition so a mutated
                // preset table applies immediately: look the named tier up and write its levers into the live
                // settings.
                // `next` steps the cheapest preset to the fullest and back, from the preset the shadow tier matches
                // (off is low, high is high, the tiers between are medium), so one key cycles them.
                var requested = (args.Is(index: 0, value: "next")
                    ? QualityTiers.Name(tier: (settings.Shadows switch {
                        ShadowTier.Off => QualityTier.Medium,
                        ShadowTier.High => QualityTier.Low,
                        _ => QualityTier.High,
                    }))
                    : args[0].ToString());

                if (QualityTiers.Parse(name: requested) is not { } tier) {
                    return WorldQualityForms.Refuse(args: in args, got: args[0].ToString());
                }

                if (server.ReadView(context: context).Definition.Render.Preset(tier: tier) is not { } preset) {
                    return CommandResult.Error(output: $"[world.quality: this world authors no {QualityTiers.Name(tier: tier)} preset]");
                }

                return Apply(principal: context.Principal, preset: preset, table: QualityTiers.Name(tier: tier), tier: tier);
            }
        );
    }
}
