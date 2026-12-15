using Puck.Abstractions.Cameras;
using Puck.Abstractions.Collections;
using Puck.Abstractions.Counting;
using Puck.Hosting;
using Puck.Maths;
using Puck.SdfVm;

namespace Puck.World.Client;

// The world.rates levers the host's footprints carry (SdfUpdateRates.Views and Screens): a footprint showing a nested
// view or a screen's source asks for it less often as the pixels it covers on the display shrink, so the scheduler
// renders the view at least 30, 15, 10 or 5 times a second, or uploads the source at least 30 or 15, of presentation time
// (RenderGraphRefresh.AtLeast on RenderGraphFootprint.Refresh). The pixels are the footprint's share of its consumer
// times the consumer's share of the display, measured before this frame prunes small glass. Each rated producer's
// achieved intervals are read back from the schedule its footprints were scheduled in (MeasureRatedRenders), which is
// also where a producer that takes a reduced tier chooses its phase within the tier's period (PresentationPhases, one
// per lever), so the views, and the screens, that take a tier together render on alternate halves of it; its
// footprints carry the lead (RenderGraphRefresh.LeadSeconds) until the render it asks for.
public sealed partial class WorldViewGraphHost {
    // A completion's cameras and placements stand while it decides demand. The stack-scoped frame stamps a new frame on
    // construction and is the only path to its readings, each read once an edge (m_edgeSights).
    private readonly ref struct FootprintFrame {
        private readonly WorldViewGraphHost m_host;
        private readonly long m_frame;
        public readonly SdfUpdateRates Rates;
        public readonly FootprintTopology Topology;

        public FootprintFrame(WorldViewGraphHost host) {
            m_host = host;
            Rates = host.FrameRates;
            Topology = host.Topology;
            m_frame = ++host.m_footprintFrames;
        }

        public PortalSight PortalCoverage(int edge, out (double Width, double Height) coverage, out int glass) {
            ref var reading = ref m_host.m_edgeSights[edge];

            if (reading.Frame != m_frame) {
                reading.Sight = m_host.ReadPortalCoverage(consumer: Topology.Names[Topology.Consumer[edge]], producer: Topology.Names[Topology.Producer[edge]], coverage: out var read, glassIndex: out reading.Glass);
                (reading.Width, reading.Height) = read;
                reading.Occlusion = 0;
                reading.PresentedSight = null;
                reading.Frame = m_frame;
            }
            coverage = (reading.Width, reading.Height);
            glass = reading.Glass;
            return reading.Sight;
        }
    }

    // Each instance's extent as a share of the display's. BeginFrame measures the previous frame for pose rates;
    // CompleteFootprints measures current placements for view and screen demand.
    private readonly Dictionary<string, (double Width, double Height)> m_displayShares = new(comparer: StringComparer.Ordinal);
    private readonly Dictionary<string, (double Width, double Height)> m_presentedShares = new(comparer: StringComparer.Ordinal);
    // A cut can expose any previously hidden reader. Dress this frame at unknown coverage until its graph is placed.
    internal void InvalidateDisplayShares() => m_presentedShares.Clear();
    // The frame's presentation rate; an unpaced rate rates nothing.
    private PresentationRate m_presentationRate;
    // The most frequent refresh this frame's views asked for each source they show on screens.
    private readonly Dictionary<string, RenderGraphRefresh> m_sourceRefresh = new(comparer: StringComparer.Ordinal);
    // Each producer a rated footprint showed: what its footprints asked this frame and its interval since it last
    // rendered.
    private readonly Dictionary<string, RatedProducer> m_ratedProducers = new(comparer: StringComparer.Ordinal);
    // The phases the views, and the screens, that take a reduced tier choose within its period.
    private readonly PresentationPhases m_viewPhases = new();
    private readonly PresentationPhases m_screenPhases = new();
    // The readings PublishRateReadings gathers a lever's into.
    private readonly SdfUpdateRateReadings.Buffer m_rateReadings = new();
    // The frame of the latest schedule the rated producers were measured against, so a frame the runtime did not
    // schedule is not read twice.
    private long m_ratedMeasured = -1;
    // The session views a schedule has rendered at least once: one that never rendered is never held, as the scheduler
    // never holds an instance's first render.
    private readonly HashSet<string> m_portalsRendered = new(comparer: StringComparer.Ordinal);
    // The session views this frame held as too small to render (HoldsGlass), each at the largest pixels its glass was
    // shown at.
    private readonly Dictionary<string, double> m_heldViews = new(comparer: StringComparer.Ordinal);
    // Visible demand from the preceding frame. Reappearance releases a rate floor immediately, even after a hold
    // shorter than that floor's period.
    private readonly HashSet<string> m_visiblePortals = new(comparer: StringComparer.Ordinal);

    // DecideScreenFootprints' working storage, reused each frame: the footprints it decides, each one's state, and the
    // instances (by topology id) its kept footprints and the roots demand so far.
    private readonly List<RenderGraphFootprint> m_pending = [];
    private readonly List<FootprintState> m_pendingState = [];
    private readonly MarkedIndexSet m_demanded = new();
    // Whether each pending footprint's consumer has a display share, read once before the decisions.
    private readonly List<bool> m_pendingShared = [];
    // The pending footprints by their consumer's view id, a list a consumer threaded through m_pendingNext in pending
    // order (-1 ends it), so DecideScreenFootprints visits each footprint once its consumer is demanded.
    private int[] m_consumerHead = [];
    private readonly List<int> m_pendingNext = [];

    private enum FootprintState : byte {
        Waiting = 0,
        Kept = 1,
        Dropped = 2,
    }

    // Cached portal ordinals for MeasureRatedRenders, rebuilt only when m_portals or runtime.Instances changes.
    private RenderGraphInstanceSet? m_portalIndexSet;
    private int m_portalIndexVersion = -1;
    private (string Name, int Index)[] m_portalIndices = [];
    // The consecutive schedules that rendered each session view nothing, beside m_portalIndices: unread, or waiting
    // because the consumer that shows its glass asked no footprint of it. A render, or the set composed again, starts it
    // from zero, so a view rated to a few renders a second never counts far.
    private int[] m_portalParked = [];

    private sealed class RatedProducer {
        // The lever its footprints rate it under.
        public SdfUpdateRates Lever;
        // Cached ordinal in IndexSet so MeasureRatedRenders avoids per-frame set.IndexOf lookups.
        public RenderGraphInstanceSet? IndexSet;
        public int Index = -1;
        // The most frequent tier its footprints asked for this frame, or 0 when none asked, and the largest size on
        // screen they asked it by.
        public int Asked;
        public double Size;
        // Whether the latest schedule rendered it.
        public bool RenderedLatest;
        // The boot world's screen whose glass shows it this frame, or -1 for none.
        public int Glass = -1;
        // The slowest tier asked since its latest render.
        public int Slowest = SdfUpdateRateTiers.EveryFrameHertz;
        // The presentation time of its latest render, valid while Chained.
        public ulong Rendered;
        // Whether every frame since its latest render rendered it or held it by its rated demand.
        public bool Chained;
        // The reduced tier its phase was chosen at (every frame while unchosen), and the seconds its footprints' floors
        // count ahead of the time since its latest render until a render they alone ask for.
        public int PhaseHertz = SdfUpdateRateTiers.EveryFrameHertz;
        public double Lead;
    }

    /// <summary>Gets or sets the live render settings whose <c>world.rates</c> levers rate the nested views and screens
    /// the host's footprints demand (<see cref="WorldRenderSettings.UpdateRates"/>), or <see langword="null"/> to demand
    /// each of them every frame.</summary>
    public WorldRenderSettings? RenderSettings { get; set; }

    // The levers this frame's footprints rate by: the session's, none without settings, and none while the runtime holds
    // a settled capture, so the still shows every view as of its own frame rather than an image held from an earlier
    // one, as the presenter rates no work on a frame held for one (WorldFramePresenter.RatesOf).
    private SdfUpdateRates FrameRates => (((RenderSettings is { } settings) && (m_runtime?.SettledCapturePath is null))
        ? settings.UpdateRates
        : SdfUpdateRates.None);

    // Measures each instance's shares of the display's extent from the current footprint list: a root's
    // share is its own, and a producer's is the largest over its consumers of the consumer's share times the footprint's.
    // Every frame measures them (m_presentedShares), since what a nested view gives up follows its presented size
    // (WorldRenderSettings.NestedRestriction); the rates read them (m_displayShares) only while a lever rates.
    private void MeasureDisplayShares(SdfUpdateRates rates) {
        m_presentedShares.Clear();
        m_displayShares.Clear();
        m_sourceRefresh.Clear();
        m_presentedShares[WorldViewGraphs.MainInstance] = (1d, 1d);
        foreach (var root in m_roots) {
            var previous = m_presentedShares.GetValueOrDefault(key: root.Instance);
            m_presentedShares[root.Instance] = (Math.Max(root.Width, previous.Width), Math.Max(root.Height, previous.Height));
        }

        // The footprints form a graph without cycles, so each pass settles at least one more level of nesting.
        for (var pass = 0; (pass <= m_footprints.Count); pass++) {
            var changed = false;

            foreach (var footprint in m_footprints) {
                if (!m_presentedShares.TryGetValue(key: footprint.Consumer, value: out var consumer)) {
                    continue;
                }

                var share = (Width: consumer.Width * footprint.Width, Height: consumer.Height * footprint.Height);
                var previous = m_presentedShares.GetValueOrDefault(key: footprint.Producer);

                if ((share.Width > previous.Width) || (share.Height > previous.Height)) {
                    m_presentedShares[footprint.Producer] = (Math.Max(share.Width, previous.Width), Math.Max(share.Height, previous.Height));
                    changed = true;
                }
            }

            if (!changed) {
                break;
            }
        }

        if ((rates & (SdfUpdateRates.Bodies | SdfUpdateRates.Views | SdfUpdateRates.Screens)) != 0) {
            foreach (var (instance, share) in m_presentedShares) { m_displayShares[instance] = share; }
        }
    }
    /// <summary>Returns the latest measured share of the display's height an instance reaches through footprints: a
    /// root's its own, and a producer's its largest consumer's share times the footprint's.</summary>
    /// <param name="instance">The instance's name.</param>
    /// <returns>The share, zero for an instance no footprint showed, or <see langword="null"/> before the first
    /// measurement.</returns>
    public double? DisplayHeightShareOf(string instance) => ((m_presentedShares.Count == 0)
        ? null
        : m_presentedShares.GetValueOrDefault(key: instance).Height);
    /// <summary>Returns the latest measured share of the display's pixels an instance reaches through footprints: its
    /// share of the display's width times its share of the height, measured as <see cref="DisplayHeightShareOf"/> measures the
    /// height.</summary>
    /// <param name="instance">The instance's name.</param>
    /// <returns>The share, zero for an instance no footprint showed, or <see langword="null"/> before the first
    /// measurement.</returns>
    public double? DisplayAreaShareOf(string instance) {
        if (m_presentedShares.Count == 0) { return null; }

        var (width, height) = m_presentedShares.GetValueOrDefault(key: instance);

        return (width * height);
    }
    // The refresh a footprint showing a nested view asks for: every frame unless the views lever is on and the view covers
    // a share of the display with an authored refresh rate.
    private RenderGraphRefresh ViewRefresh(string consumer, string producer, double coverage, int glass, SdfUpdateRates rates) {
        if (
            ((rates & SdfUpdateRates.Views) == 0) ||
            (RenderSettings is not { } settings) ||
            !m_displayShares.TryGetValue(key: consumer, value: out var share)
        ) {
            return RenderGraphRefresh.EveryFrame;
        }

        var pixels = ((share.Height * coverage) * m_displayHeight);
        var hertz = settings.NestedRefresh(share.Height * coverage);
        // Even a held row must seed its first image.
        var refresh = Rated(counts: settings.RateCounts, hertz: hertz > 0 ? hertz : SdfUpdateRateTiers.EveryFrameHertz, kind: SdfUpdateRateCounts.ViewsRated, lever: SdfUpdateRates.Views, producer: producer, size: pixels);

        if ((glass >= 0) && m_ratedProducers.TryGetValue(key: producer, value: out var rated)) {
            rated.Glass = glass;
        }

        return (m_visiblePortals.Contains(item: producer) ? refresh : RenderGraphRefresh.EveryFrame);
    }
    // Whether a session's glass, seen at the given pixels of the image that shows it, is too small to render this frame
    // and holds its latest image: the views lever is on for the frame (FrameRates), the host is paced to a display, the
    // view has rendered before, and its authored row holds the glass. A held glass is
    // counted (SdfUpdateRateCounts.ViewsHeld) and listed by world.rates.
    private bool HoldsGlass(string producer, double pixels, SdfUpdateRates rates) {
        if (
            ((rates & SdfUpdateRates.Views) == 0) ||
            !m_presentationRate.IsPaced ||
            m_displayHeight == 0 || RenderSettings?.NestedRefresh(pixels / m_displayHeight) != SdfUpdateRateTiers.HeldHertz ||
            !m_portalsRendered.Contains(item: producer)
        ) {
            return false;
        }

        RenderSettings!.RateCounts.Count(kind: SdfUpdateRateCounts.ViewsHeld);
        m_heldViews[producer] = Math.Max(val1: pixels, val2: m_heldViews.GetValueOrDefault(key: producer));

        return true;
    }
    // The refresh a tier asks for, counting a footprint it rates and noting the tier its producer was asked at and the
    // size on screen it was asked by: a floor at the tier (RenderGraphRefresh.AtLeast), or every frame at the full tier or
    // on a host not paced to a display.
    private RenderGraphRefresh Rated(int hertz, WorkCounterSet counts, WorkKind kind, SdfUpdateRates lever, string producer, double size) {
        if (!m_presentationRate.IsPaced) {
            return RenderGraphRefresh.EveryFrame;
        }
        if (!m_ratedProducers.TryGetValue(key: producer, value: out var rated)) {
            rated = new RatedProducer();
            m_ratedProducers[producer] = rated;
        }

        rated.Lever = lever;
        rated.Size = ((rated.Asked == 0) ? size : Math.Max(val1: rated.Size, val2: size));
        rated.Asked = Math.Max(val1: rated.Asked, val2: hertz);

        if (hertz >= SdfUpdateRateTiers.EveryFrameHertz) {
            return RenderGraphRefresh.EveryFrame;
        }

        counts.Count(kind: kind);

        return RenderGraphRefresh.AtLeast(hertz: hertz, leadSeconds: rated.Lead);
    }
    // Reads the latest schedule, the one this host's previous footprints were scheduled in, into each rated producer's
    // interval: a render closes the interval since the one before (recorded under the slowest tier asked over it when
    // every frame between rendered or held it by its rated demand) and opens the next; a frame that neither rendered nor
    // held it, or did not ask for it through a rated footprint, breaks the interval. A render its lead alone asked for
    // (RenderGraphInstanceSchedule.Led) ends the producer's lead, so a lead a render could not follow (a tick source
    // with no new tick to show) stands until one does, and a producer whose most frequent ask became another reduced tier chooses its phase in that tier (ChoosePhase).
    // Each lever's rated producers the schedule rendered together are recorded as its burst. Then clears what was asked.
    private void MeasureRatedRenders() {
        if (
            (m_runtime is { Latest: { } latest } runtime) &&
            (latest.Frame != m_ratedMeasured)
        ) {
            m_ratedMeasured = latest.Frame;

            var set = runtime.Instances;
            var intervals = RenderSettings?.RateIntervals;
            var (views, screens) = (0, 0);

            if (!ReferenceEquals(objA: m_portalIndexSet, objB: set) || (m_portalIndexVersion != m_portalsVersion)) {
                m_portalIndexSet = set;
                m_portalIndexVersion = m_portalsVersion;
                if (m_portals.Count == 0) {
                    m_portalIndices = [];
                } else {
                    m_portalIndices = new (string Name, int Index)[m_portals.Count];
                    var slot = 0;

                    foreach (var portal in m_portals) {
                        m_portalIndices[slot++] = (portal, set.IndexOf(name: portal));
                    }
                }
                m_portalParked = new int[m_portalIndices.Length];
            }
            var portalRenders = 0;
            var maintenanceRenders = 0;
            for (var position = 0; (position < m_portalIndices.Length); position++) {
                var (portal, rendered) = m_portalIndices[position];
                var renders = ((rendered >= 0) && (rendered < latest.Instances.Count) && (latest.Instances[rendered].Status == RenderGraphInstanceStatus.Rendered));

                if (renders) {
                    portalRenders++;
                    if ((m_requestTopology?.IdOf(portal) is >= 0 and var id) && m_maintenanceRequests.Contains(id) && !m_displayRequests.Contains(id)) {
                        maintenanceRenders++;
                    }
                    _ = m_portalsRendered.Add(item: portal);
                }
                m_portalParked[position] = (renders ? 0 : (m_portalParked[position] + 1));
            }
            RenderSettings?.RateCounts.Add(kind: SdfUpdateRateCounts.PortalRenders, amount: portalRenders);
            RenderSettings?.RateCounts.Add(kind: SdfUpdateRateCounts.PortalMaintenanceRenders, amount: maintenanceRenders);

            foreach (var (name, rated) in m_ratedProducers) {
                if (!ReferenceEquals(objA: rated.IndexSet, objB: set)) {
                    rated.IndexSet = set;
                    rated.Index = set.IndexOf(name: name);
                }
                var index = rated.Index;
                var row = (((index >= 0) && (index < latest.Instances.Count)) ? latest.Instances[index] : default);

                rated.RenderedLatest = ((rated.Asked != 0) && string.Equals(a: row.Instance, b: name, comparisonType: StringComparison.Ordinal) && (row.Status == RenderGraphInstanceStatus.Rendered));

                if ((rated.Asked == 0) || !string.Equals(a: row.Instance, b: name, comparisonType: StringComparison.Ordinal)) {
                    rated.Chained = false;
                } else if (row.Status == RenderGraphInstanceStatus.Rendered) {
                    rated.Slowest = Math.Min(val1: rated.Slowest, val2: rated.Asked);
                    if (rated.Chained && (rated.Slowest < SdfUpdateRateTiers.EveryFrameHertz) && (latest.PresentedTicks > rated.Rendered)) {
                        intervals?.Record(hertz: rated.Slowest, lever: rated.Lever, seconds: FixedTickConversion.ToSeconds(ticks: (latest.PresentedTicks - rated.Rendered)));
                    }

                    rated.Chained = true;
                    rated.Rendered = latest.PresentedTicks;
                    rated.Slowest = SdfUpdateRateTiers.EveryFrameHertz;
                    if (row.Led) {
                        rated.Lead = 0d;
                    }
                    if (rated.Asked < SdfUpdateRateTiers.EveryFrameHertz) {
                        _ = ((rated.Lever == SdfUpdateRates.Views) ? views++ : screens++);
                    }
                } else if (row.Held) {
                    rated.Slowest = Math.Min(val1: rated.Slowest, val2: rated.Asked);
                } else {
                    rated.Chained = false;
                }

                ChoosePhase(rated: rated);
            }

            intervals?.RecordBurst(count: views, lever: SdfUpdateRates.Views);
            intervals?.RecordBurst(count: screens, lever: SdfUpdateRates.Screens);
        }

        foreach (var rated in m_ratedProducers.Values) {
            rated.Asked = 0;
            rated.Glass = -1;
        }
    }
    // Chooses a rated producer's phase within the period of the reduced tier its footprints most frequently asked for,
    // when that tier is not the one its phase was chosen at; a producer asked for every frame, or not at all, forgets
    // its phase and chooses again when it next takes a tier.
    private void ChoosePhase(RatedProducer rated) {
        if ((rated.Asked <= 0) || (rated.Asked >= SdfUpdateRateTiers.EveryFrameHertz)) {
            rated.PhaseHertz = SdfUpdateRateTiers.EveryFrameHertz;
            rated.Lead = 0d;
        } else if (rated.PhaseHertz != rated.Asked) {
            rated.PhaseHertz = rated.Asked;
            rated.Lead = ((rated.Lever == SdfUpdateRates.Views) ? m_viewPhases : m_screenPhases).Take(hertz: rated.Asked, rate: m_presentationRate);
        }
    }
    // The refresh a footprint showing a source on the boot world's screens asks for: every frame unless the screens lever
    // is on and every screen showing it stands at or below its image's own size on the display, out of the consumer's
    // sight counting as no size at all (SdfUpdateRateTiers.ScreenHertz). A consumer rendering another world (a session
    // through a window) shows it no larger than its own image; a consumer whose camera is not known yet and a source no
    // screen of the boot world shows ask every frame. A source's image size is the crop its boot-world screen shows.
    private RenderGraphRefresh ScreenRefresh(in RenderGraphFootprint footprint, SdfUpdateRates rates) {
        // A sky environment's reads take their views' refresh once every view's is known (RateEnvironmentReads).
        if (m_environmentResidencies.ContainsKey(key: footprint.Consumer)) {
            return RenderGraphRefresh.EveryFrame;
        }

        var refresh = ScreenSight(footprint: in footprint, rates: rates);

        // A view the display reached no share of last frame (a seat's view no one occupies) demands nothing to rate by.
        if (!m_displayShares.ContainsKey(key: footprint.Consumer)) {
            return refresh;
        }

        m_sourceRefresh[footprint.Producer] = ((m_sourceRefresh.TryGetValue(key: footprint.Producer, value: out var other) && (Frequency(refresh: other) > Frequency(refresh: refresh)))
            ? other
            : refresh);

        return refresh;
    }
    // How often a refresh this host's footprints carry asks for its producer: a floor's rate, and every frame above any.
    private static int Frequency(RenderGraphRefresh refresh) => ((refresh.Floor > 0) ? refresh.Floor : int.MaxValue);
    // A sky environment reads every screen its view shows, for the light they cast: each of its reads asks for its source
    // as often as the most frequent view footprint of that source this frame.
    private void RateEnvironmentReads() {
        if (m_sourceRefresh.Count == 0) {
            return;
        }

        for (var index = 0; (index < m_footprints.Count); index++) {
            var footprint = m_footprints[index];

            if (
                m_environmentResidencies.ContainsKey(key: footprint.Consumer) &&
                m_sourceRefresh.TryGetValue(key: footprint.Producer, value: out var refresh)
            ) {
                m_footprints[index] = (footprint with { Refresh = refresh });
            }
        }
    }
    // The boot world's screen rows by the instance each shows, and each consumer's sight (whether it renders another world,
    // and its camera when known), gathered at the first footprint ScreenSight rates in a frame and forgotten when
    // DecideScreenFootprints starts the next frame's decisions: every footprint of one consumer asks the same camera, whose
    // window fit is a frustum fit, and every footprint of one source walks the same screens.
    private readonly Dictionary<string, List<int>> m_screenRowsOf = new(comparer: StringComparer.Ordinal);
    private readonly Stack<List<int>> m_spareScreenRows = new();
    private static readonly List<int> NoScreenRows = [];
    private bool m_screenRowsIndexed;
    private readonly Dictionary<string, (bool Elsewhere, bool Known, CameraSnapshot Camera)> m_sightOf = new(comparer: StringComparer.Ordinal);

    private void ForgetSights() {
        foreach (var rows in m_screenRowsOf.Values) {
            rows.Clear();
            m_spareScreenRows.Push(item: rows);
        }
        m_screenRowsOf.Clear();
        m_screenRowsIndexed = false;
        m_sightOf.Clear();
    }
    // The refresh a view's footprint of a source asks for by the screens it shows the source on.
    private RenderGraphRefresh ScreenSight(in RenderGraphFootprint footprint, SdfUpdateRates rates) {
        if (
            ((rates & SdfUpdateRates.Screens) == 0) ||
            (RenderSettings is not { } settings) ||
            (Screens is not { } screens) ||
            (ViewScenes is not { } scenes) ||
            !m_displayShares.TryGetValue(key: footprint.Consumer, value: out var consumerShare)
        ) {
            return RenderGraphRefresh.EveryFrame;
        }

        // A consumer rendering another world, a session through a window, shows the source no larger than its own image.
        if (!m_sightOf.TryGetValue(key: footprint.Consumer, value: out var sight)) {
            var known = (m_cameras.TryGetValue(key: footprint.Consumer, value: out var seen) || scenes.TryVisibilityCamera(camera: out seen, view: footprint.Consumer));

            sight = (Elsewhere: scenes.TryPlacements(placements: out _, view: footprint.Consumer), Known: known, Camera: seen);
            m_sightOf[footprint.Consumer] = sight;
        }

        var elsewhere = sight.Elsewhere;
        var camera = sight.Camera;

        if (!elsewhere && !sight.Known) {
            return RenderGraphRefresh.EveryFrame;
        }

        var shown = false;
        var largest = 0d;

        var rows = screens.Screens;

        if (!m_screenRowsIndexed) {
            for (var row = 0; (row < rows.Count); row++) {
                if (screens.InstanceOf(screen: rows[row].Index) is not { } instance) { continue; }
                if (!m_screenRowsOf.TryGetValue(key: instance, value: out var indexed)) {
                    indexed = ((m_spareScreenRows.Count > 0) ? m_spareScreenRows.Pop() : []);
                    m_screenRowsOf[instance] = indexed;
                }
                indexed.Add(item: row);
            }
            m_screenRowsIndexed = true;
        }

        var producerRows = (m_screenRowsOf.TryGetValue(key: footprint.Producer, value: out var shownRows) ? shownRows : NoScreenRows);

        foreach (var row in producerRows) {
            var screen = rows[row];

            if (!screens.TryGet(mapping: out var mapping, screen: screen.Index)) {
                continue;
            }

            shown = true;

            if (!elsewhere && !WorldPortalVisibility.Sees(camera: in camera, glass: screen)) {
                continue;
            }

            var coverage = (elsewhere ? 1d : WorldPortalVisibility.Coverage(camera: in camera, glass: screen).Height);

            largest = Math.Max(val1: largest, val2: (((coverage * consumerShare.Height) * m_displayHeight) / Math.Max(val1: 1, val2: mapping.Crop.Height)));
        }

        return Rated(counts: settings.RateCounts, hertz: (shown ? SdfUpdateRateTiers.ScreenHertz(share: largest) : SdfUpdateRateTiers.EveryFrameHertz), kind: SdfUpdateRateCounts.ScreensRated, lever: SdfUpdateRates.Screens, producer: footprint.Producer, size: largest);
    }
    // Publishes the views and screens this frame's footprints rated, each at the size and tier it was asked at.
    private void PublishRateReadings() {
        if (RenderSettings?.RateReadings is not { } readings) {
            return;
        }

        foreach (var lever in (ReadOnlySpan<SdfUpdateRates>)[SdfUpdateRates.Views, SdfUpdateRates.Screens]) {
            var latest = m_rateReadings;

            latest.Clear();

            foreach (var (name, rated) in m_ratedProducers) {
                if ((rated.Lever == lever) && (rated.Asked != 0)) {
                    latest.Add(item: new SdfUpdateRateReadings.Reading(Hertz: rated.Asked, Name: name, Size: rated.Size));
                }
            }
            // A view one glass holds and another asks for renders, and is listed at the tier it was asked at.
            if (lever == SdfUpdateRates.Views) {
                foreach (var (name, pixels) in m_heldViews) {
                    if (!(m_ratedProducers.TryGetValue(key: name, value: out var rated) && (rated.Asked != 0))) {
                        latest.Add(item: new SdfUpdateRateReadings.Reading(Hertz: SdfUpdateRateTiers.HeldHertz, Name: name, Size: pixels));
                    }
                }
            }

            latest.Sort();
            latest.PublishTo(readings: readings, lever: lever);
        }
    }
    /// <summary>Writes each screen's <see cref="SdfUpdateRateCode"/> for the frame this host's footprints were reset for:
    /// a screen whose source a rated footprint asked for this frame, or the boot world's glass a rated session shows
    /// through, carries the tier it was asked at and whether the latest schedule rendered it; every other screen
    /// <see cref="SdfUpdateRateCode.None"/>.</summary>
    /// <param name="codes">The codes, indexed by screen; a screen past its end is left out.</param>
    public void WriteScreenRateCodes(Span<byte> codes) {
        codes.Clear();

        foreach (var rated in m_ratedProducers.Values) {
            if ((rated.Asked != 0) && (((uint)rated.Glass) < ((uint)codes.Length))) {
                codes[rated.Glass] = ((byte)SdfUpdateRateTiers.CodeOf(hertz: rated.Asked, updated: rated.RenderedLatest));
            }
        }

        if (Screens is not { } screens) {
            return;
        }

        foreach (var screen in screens.Screens) {
            if (
                (((uint)screen.Index) < ((uint)codes.Length)) &&
                (screens.InstanceOf(screen: screen.Index) is { } instance) &&
                m_ratedProducers.TryGetValue(key: instance, value: out var rated) &&
                (rated.Asked != 0)
            ) {
                codes[screen.Index] = ((byte)SdfUpdateRateTiers.CodeOf(hertz: rated.Asked, updated: rated.RenderedLatest));
            }
        }
    }
}
