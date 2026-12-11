using Puck.Hosting;
using Puck.SdfVm;

namespace Puck.World.Client;

public sealed partial class WorldFramePresenter {
    private readonly Dictionary<string, IWorldFrameLoadSource?> m_viewLoads = new(comparer: StringComparer.Ordinal);

    private FrameContext m_resolutionContext;

    /// <summary>The primary view's load.</summary>
    public IWorldFrameLoadSource? FrameLoad { get; set; }
    /// <summary>Creates a named view's load once, reading only that view's submissions.</summary>
    public Func<string, IWorldFrameLoadSource?>? FrameLoadForView { get; set; }
    /// <summary>Reads the frame's whole GPU time, in seconds (every view's renders and the residencies' uploads, as the
    /// background GPU budget measures it), or zero while it is unmeasured. The primary view's grid is held so that whole
    /// frame fits the display's period (<see cref="WorldDynamicResolution.BudgetOf"/>); with no reader it is held to the
    /// period alone.</summary>
    public Func<double>? FrameGpuSeconds { get; set; }

    private void AdvanceDynamicResolution(in FrameContext context) {
        m_resolutionContext = context;
        m_settings.ReadQuality(definition: m_client.Definition);
        FrameLoad?.RequireGpuTiming(required: (m_settings.AnyResolutionEnabled && (context.DisplayHertz > 0)));
        FrameLoad?.RequireCompletions(required: m_settings.AnyResolutionEnabled);
    }

    /// <summary>Dresses one view's allocation ceiling and grid using its saved quality and live pin, and stamps the
    /// live sky field fraction without lifting its shading restrictions. Repeated frames and pin sweeps reuse the view's controller and load.</summary>
    /// <param name="view">The consuming view and its existing shading restrictions.</param>
    /// <param name="name">The registered view name whose resolution policy applies.</param>
    /// <param name="width">The allocated view width.</param>
    /// <param name="height">The allocated view height.</param>
    /// <param name="native">Whether the view renders at native scale this frame whatever its saved quality, pin and
    /// controller say, as a seat's view matted to a framed screen does; its controller is reset, so it takes the
    /// governor's choice again from scratch once the view leaves native.</param>
    /// <returns>The same view with its live resolution and sky-field presentation overrides.</returns>
    public SdfViewSnapshot DressResolution(SdfViewSnapshot view, string name, uint width, uint height, bool native = false) {
        ArgumentNullException.ThrowIfNull(argument: view);

        return ResolveResolution(name: name, width: width, height: height, native: native).Dress(view: view);
    }
    /// <summary>Advances one view's resolution for the frame and returns what it dresses a view with
    /// (<see cref="DressResolution"/>), so a caller building the view's snapshot sets those values as it builds it rather
    /// than copying a built snapshot. Call it once a frame per view: it advances the view's controller.</summary>
    /// <param name="name">The registered view name whose resolution policy applies.</param>
    /// <param name="width">The allocated view width.</param>
    /// <param name="height">The allocated view height.</param>
    /// <param name="native">Whether the view renders at native scale this frame, as <see cref="DressResolution"/> takes
    /// it.</param>
    /// <returns>The view's live resolution, sky field fraction and bloom quality.</returns>
    public WorldViewResolution ResolveResolution(string name, uint width, uint height, bool native = false) {
        var state = m_settings.Resolution(view: name);
        var ceiling = (native ? 1f : m_settings.Ceiling(view: name));
        var scale = ceiling;

        if (native) {
            state.Controller.Reset();
        } else if (m_settings.Enabled(view: name)) {
            if (!m_viewLoads.TryGetValue(key: name, value: out var load)) {
                load = ((name == WorldViewGraphs.WorldInstance) ? FrameLoad : FrameLoadForView?.Invoke(name));
                m_viewLoads.Add(key: name, value: load);
            }
            // The primary view answers for the whole frame: what the rest of it takes (the frame's GPU time less this
            // view's own mean) comes off the period before the view's load is judged. A nested view's controller holds
            // its own render to the period.
            var budget = 0d;

            if ((name == WorldViewGraphs.WorldInstance) && (m_resolutionContext.DisplayHertz > 0) && (FrameGpuSeconds?.Invoke() is { } frame and > 0d)) {
                budget = WorldDynamicResolution.BudgetOf(
                    outsideSeconds: (frame - state.Controller.MeanLoad),
                    periodSeconds: (1d / m_resolutionContext.DisplayHertz)
                );
            }
            scale = state.Controller.Advance(load, m_resolutionContext.DisplayHertz, ceiling,
                m_settings.Floor(view: name),
                ((state.Pin > 0f) ? Math.Clamp(state.Pin, m_settings.Floor(view: name), ceiling) : 0f),
                budget);
        } else {
            state.Controller.Reset();
            // A view with no policy of its own follows the frame's: it renders the share of its ceiling the world's own
            // view renders of its own, so a frame over its period sheds pixels in every view it draws, not only in the
            // one that answers for it. The share is the latest the world's view chose, a frame old at most.
            if ((name != WorldViewGraphs.WorldInstance) && m_settings.Enabled(view: WorldViewGraphs.WorldInstance)) {
                var world = m_settings.Resolution(view: WorldViewGraphs.WorldInstance).Controller;
                var worldCeiling = m_settings.Ceiling(view: WorldViewGraphs.WorldInstance);

                if ((world.Scale > 0f) && (worldCeiling > 0f)) {
                    scale = Math.Clamp(
                        max: ceiling,
                        min: Math.Min(val1: m_settings.Floor(view: name), val2: ceiling),
                        value: (ceiling * (world.Scale / worldCeiling))
                    );
                }
            }
        }
        state.Resolved = scale;
        return new WorldViewResolution(
            RenderScale: ceiling,
            ResolvedRenderScale: scale,
            UpscaleSharpness: m_settings.UpscaleSharpness,
            SkyFieldScale: m_settings.SkyFieldScale,
            BloomQuality: m_settings.BloomQualityOf(view: name)
        );
    }
}

/// <summary>One view's live resolution for a frame (<see cref="WorldFramePresenter.ResolveResolution"/>): what a view's
/// snapshot takes from its resolution policy, set as the snapshot is built.</summary>
/// <param name="RenderScale">The view's allocation ceiling, a fraction of its size (<see cref="SdfViewSnapshot.RenderScale"/>).</param>
/// <param name="ResolvedRenderScale">The grid the view renders this frame (<see cref="SdfViewSnapshot.ResolvedRenderScale"/>).</param>
/// <param name="UpscaleSharpness">The sharpening its upscale applies (<see cref="SdfViewSnapshot.UpscaleSharpness"/>).</param>
/// <param name="SkyFieldScale">The fraction of the grid its sky field shades at (<see cref="SdfViewQuality.SkyFieldScale"/>).</param>
/// <param name="BloomQuality">The view's bloom quality (<see cref="SdfViewSnapshot.BloomQuality"/>).</param>
public readonly record struct WorldViewResolution(float RenderScale, float ResolvedRenderScale, float UpscaleSharpness, float SkyFieldScale, BloomQuality BloomQuality) {
    /// <summary>Returns a view's quality with the sky field fraction this resolution sets, its shading restrictions
    /// kept.</summary>
    /// <param name="quality">The view's quality.</param>
    /// <returns>The quality to build the view with.</returns>
    public SdfViewQuality Dress(SdfViewQuality quality) => (quality with { SkyFieldScale = SkyFieldScale });
    /// <summary>Returns a built view with this resolution applied.</summary>
    /// <param name="view">The view.</param>
    /// <returns>A copy of <paramref name="view"/> carrying the resolution.</returns>
    public SdfViewSnapshot Dress(SdfViewSnapshot view) => (view with {
        RenderScale = RenderScale,
        ResolvedRenderScale = ResolvedRenderScale,
        UpscaleSharpness = UpscaleSharpness,
        Quality = Dress(quality: view.Quality),
        BloomQuality = BloomQuality,
    });
}
