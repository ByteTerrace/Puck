using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Gpu;
using Puck.Hosting.Telemetry;
using Puck.Launcher;
using Puck.Shaders;

namespace Puck.World;

/// <summary>Presentation-only timestamp demand: the operator's (<c>world.gpu-timing</c>), a report recorder's, dynamic
/// resolution's, which reads the world's views' frame time from it, or the background allowance's, which reads every
/// node's (<see cref="WorldBackgroundAllowance"/>) and stands whenever a display period is known, so a windowed World
/// keeps a timestamp pool and readback a frame slot on every node. The demand is applied to the graph's nodes on the
/// frame thread, and off never walks the graph during a steady frame. While a readout is wanted (the operator's demand or
/// a report recorder's) it also reads the adapter's clocks (<see cref="AdapterTelemetryRecorder"/>), which a benchmark's
/// chapters read back through <see cref="SummarizeAdapter"/>, so each readout states the clock its window ran at: under vsync the driver lowers the clock until a light scene only just makes the frame
/// interval, and the milliseconds then read high. The reader starts when that demand begins and stops when it ends; dynamic
/// resolution's and the allowance's demand never start it, so a World nobody asks polls the driver for nothing.</summary>
/// <param name="probe">The optional live render root.</param>
/// <param name="deviceProfile">The optional device profile, whose adapter name selects the adapter to read.</param>
/// <param name="settings">The optional render settings, which state the render scale in force.</param>
/// <param name="measurement">The source of the World's settled measurement state, asked when printing or capturing;
/// <see langword="null"/> prints <see cref="MeasurementState.Unknown"/>.</param>
/// <param name="pacing">The window's pacing control, which each readout asks how presentation was paced over the window it
/// covers; <see langword="null"/> on a host with no window, whose readouts then say nothing of pacing.</param>
public sealed class WorldGpuTiming(WorldRenderProbe? probe = null, WorldDeviceProfileState? deviceProfile = null, WorldRenderSettings? settings = null, Func<IMeasurementState?>? measurement = null, PresentPacingControl? pacing = null) : IDisposable {
    /// <summary>The time between adapter readings; short enough that a window of a few dozen frames holds some.</summary>
    public static readonly TimeSpan AdapterSampleInterval = TimeSpan.FromMilliseconds(milliseconds: 100);

    private const int StampRing = 64;

    // Every on or off is a new demand, applied whole on the next frame even when the two cancel out between frames, so
    // an off then on still asks a node that refused timing to try once more.
    private long m_demand;
    private long m_applied;
    private bool m_operator;
    private bool m_dynamicResolution;
    private bool m_recording;
    private bool m_allowance;
    // When each render graph frame was first seen by Tick, so a readout over a window of frames can ask the adapter's
    // readings for the time span those frames covered.
    private readonly (long Frame, long Stamp)[] m_stamps = new (long Frame, long Stamp)[StampRing];
    private long m_stampedFrame = -1L;
    // The longest host interval the operator's readout has held since timing turned on, the frame it ended, and the
    // window around it as DescribeFrames read it once that frame's timestamps completed; a longer one replaces it.
    private long m_spikeFrame = -1L;
    private long m_spikeDue = -1L;
    private double m_spikeInterval;
    private double m_heldInterval;
    private string? m_heldSpike;
    // A host interval held as a spike exceeds the ring's mean interval by this factor; its window is read this many
    // frames later, once the frames in flight have completed their timestamps.
    private const double SpikeFactor = 1.5;
    private const int SpikeSettleFrames = 6;
    private AdapterTelemetryRecorder? m_adapter;
    private int m_adapterOpening;
    private int m_clockWanted;
    private int m_disposed;

    /// <summary>Whether a render root exists.</summary>
    public bool Available => (probe?.Root is not null);
    /// <summary>Whether any consumer requires timestamps.</summary>
    public bool Enabled => (m_operator || m_dynamicResolution || m_recording || m_allowance);
    // Whether the operator asked for the readout, which dynamic resolution's demand alone never shows.
    public bool ReadoutEnabled => m_operator;

    /// <summary>Sets the operator's timestamp demand.</summary>
    /// <param name="enabled">Whether timestamps are wanted.</param>
    public void Set(bool enabled) {
        SetDemand(ref m_operator, enabled, renew: true);
        (m_spikeFrame, m_spikeDue, m_spikeInterval, m_heldInterval, m_heldSpike) = (-1L, -1L, 0d, 0d, null);
    }
    /// <summary>Sets a report recorder's timestamp demand, renewing its window on entry.</summary>
    /// <param name="required">Whether a recording is active.</param>
    public void RequireRecording(bool required) => SetDemand(ref m_recording, required, renew: required);

    private void SetDemand(ref bool demand, bool required, bool renew) {
        var was = Enabled;
        demand = required;
        if (renew || was != Enabled) { m_demand++; }
        UpdateClock();
    }

    // Starts or stops the adapter reader to match the demand that wants its readings, from whichever thread changed the
    // demand: the reader opens on the thread pool, and a stopped one is disposed here, so a World that renders no frames
    // (a headless benchmark) still gets its clocks.
    private void UpdateClock() {
        var wanted = (m_operator || m_recording || m_allowance);

        Volatile.Write(location: ref m_clockWanted, value: (wanted ? 1 : 0));
        if (wanted) {
            OpenAdapter();
        } else {
            Interlocked.Exchange(location1: ref m_adapter, value: null)?.Dispose();
        }
    }

    /// <summary>Summarizes the adapter's readings over a span, for a report that attributes the adapter's state to each of
    /// its chapters. The reader keeps the most recent <see cref="AdapterTelemetryRecorder.MaxSamples"/> readings, about
    /// fifty minutes.</summary>
    /// <param name="from">The span's first <see cref="Stopwatch.GetTimestamp"/> tick.</param>
    /// <param name="to">The span's last tick; zero for now.</param>
    /// <returns>The summary, or <see langword="null"/> while no demand wants the reader or it is still opening.</returns>
    public AdapterTelemetrySummary? SummarizeAdapter(long from, long to) => Volatile.Read(location: ref m_adapter)?.Summarize(from: from, to: to);
    /// <summary>Gets the adapter's latest graphics clock over its highest, in (0, 1], or <see langword="null"/> while no
    /// reader runs or the adapter reports either figure: what the background budget scales the frames' GPU time by to
    /// bound the owed allowance at the adapter's full clock (<see cref="SdfVm.SdfGpuWorkBudget.Observe"/>).</summary>
    public double? ClockShare =>
        ((Volatile.Read(location: ref m_adapter) is { } adapter) && (adapter.Latest?.GraphicsClockMhz is { } clock and > 0.0) && (adapter.Info.MaxGraphicsClockMhz is { } ceiling and > 0.0))
            ? Math.Min(val1: 1.0, val2: (clock / ceiling))
            : null;
    /// <summary>Names when the adapter's graphics clock was held below
    /// <see cref="AdapterTelemetrySummary.HeldClockFraction"/> of its ceiling over the last <see cref="LowClockWindow"/>,
    /// by the rule a span's summary judges (<see cref="AdapterTelemetrySummary.HeldReason"/>): a clock an application or
    /// a tool set, or a low clock while the adapter ran flat out (still rising after an idle boot, or held). A load the
    /// adapter keeps up with at the clock its governor chose names nothing.</summary>
    /// <returns>The low-clock reason, or <see langword="null"/> when the clock was not held or no reading is
    /// available.</returns>
    public string? LowClockReason() {
        if ((Volatile.Read(location: ref m_adapter) is not { } adapter) || (adapter.Info.MaxGraphicsClockMhz is not { } ceiling) || (ceiling <= 0.0)) { return null; }

        var summary = adapter.Summarize(from: (Stopwatch.GetTimestamp() - ((long)(LowClockWindow.TotalSeconds * Stopwatch.Frequency))), to: 0L);

        return ((summary.HeldReason is not null) && (summary.LoadedGraphicsClockMhz is { } loaded))
            ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"gpu-clock {loaded.Median:0}/{ceiling:0} MHz ({(loaded.Median / ceiling):P0}) held")
            : null;
    }
    /// <summary>The span of recent adapter readings <see cref="LowClockReason"/> judges.</summary>
    public static readonly TimeSpan LowClockWindow = TimeSpan.FromSeconds(seconds: 1);

    /// <summary>Copies each node's closing submission window, including the overlay pass, into a report.</summary>
    /// <returns>A detached report with explicit availability.</returns>
    public JsonObject Capture() {
        var nodes = new JsonArray();
        var measured = false;
        if (probe?.Root?.Runtime is { } runtime) {
            for (var index = 0; index < runtime.Instances.Instances.Count; index++) {
                if (runtime.Producer(instance: index) is not null) { continue; }
                var node = runtime.Node(instance: index);
                var passes = new JsonArray();
                var timings = node.TimingsAt(frame: (runtime.Latest?.Frame ?? 0L));
                foreach (var timing in timings) {
                    measured |= (timing.Samples > 0);
                    passes.Add(new JsonObject {
                        ["pass"] = timing.Pass,
                        ["perSubmissionMs"] = timing.Milliseconds,
                        ["perPresentedFrameMs"] = timing.PerFrameMs,
                        ["maxSubmissionMs"] = timing.MaxMilliseconds,
                        ["maxFrame"] = timing.MaxFrame,
                        ["samples"] = timing.Samples,
                        ["lastSubmission"] = timing.LastSubmission,
                        ["stale"] = timing.Stale,
                    });
                }
                nodes.Add(new JsonObject {
                    ["node"] = runtime.Instances.Instances[index].Name,
                    ["state"] = timings.IsEmpty ? "unmeasured" : "present",
                    ["submission"] = node.LatestTimingSubmission,
                    ["frames"] = node.TimingWindowFrames,
                    ["refusal"] = node.TimingRefusal,
                    ["passes"] = passes,
                });
            }
        }
        return new JsonObject {
            ["state"] = !Available ? "absent" : measured ? "present" : "unmeasured",
            ["settled"] = MeasurementState.Stamp(state: measurement?.Invoke()),
            ["quiet"] = QuietStamp(),
            ["coverage"] = "the render graph's latest frames, a frame a pass did not render counting as zero",
            ["window"] = Puck.Shaders.ShaderPipelineRenderNode.TimingWindow,
            ["nodes"] = nodes,
            ["queue"] = CaptureQueue(),
        };
    }
    // The queue's work outside the passes over the nodes' window, a presented frame at a time: each residency's upload and
    // its parts, each kind of background job and the gaps within and between submissions. Only adjacent frames contribute.
    private JsonObject CaptureQueue() {
        var report = new JsonObject();

        if ((probe?.Root?.Runtime is not { } runtime) || (WindowOf(runtime: runtime) is not { } window)) { return report; }

        var frames = window.Frames;
        var uploads = new JsonArray();
        var background = new JsonArray();

        foreach (var (residency, sum) in window.Uploads) {
            uploads.Add(new JsonObject {
                ["residency"] = residency,
                ["perPresentedFrameMs"] = (sum.Milliseconds / frames),
                ["perUploadMs"] = (sum.Milliseconds / sum.Count),
                ["maxUploadMs"] = sum.Most,
                ["uploads"] = sum.Count,
                ["copiesMs"] = (sum.Copies / frames),
                ["stillMs"] = (sum.Still / frames),
                ["poseMs"] = (sum.Pose / frames),
                ["shadowsMs"] = (sum.Shadows / frames),
            });
        }
        foreach (var (kind, sum) in window.Background) {
            background.Add(new JsonObject {
                ["kind"] = kind.ToString(),
                ["perPresentedFrameMs"] = (sum.Milliseconds / frames),
                ["perJobMs"] = (sum.Milliseconds / sum.Count),
                ["maxJobMs"] = sum.Most,
                ["jobs"] = sum.Count,
            });
        }
        report["frames"] = window.Frames;
        report["uploads"] = uploads;
        report["background"] = background;
        report["passesMs"] = (window.Passes / frames);
        report["idleUpperBoundMs"] = (window.IdleUpperBound / frames);
        report["unmarkedMs"] = (window.Unmarked / frames);
        report["endToEndMs"] = (window.EndToEnd / frames);
        return report;
    }
    // Dynamic resolution's demand, a new demand only when it moves what the nodes record.
    /// <summary>Sets dynamic resolution's timestamp demand.</summary>
    /// <param name="required">Whether timestamps are wanted.</param>
    public void Require(bool required) {
        SetDemand(ref m_dynamicResolution, required, renew: false);
    }
    /// <summary>Sets the background allowance's timestamp demand.</summary>
    /// <param name="required">Whether timestamps are wanted.</param>
    public void RequireAllowance(bool required) => SetDemand(ref m_allowance, required, renew: false);
    /// <summary>Applies current timestamp demand on the frame thread.</summary>
    public void Tick() {
        var renewed = (m_demand != m_applied);

        if (!Enabled && !renewed) { return; }
        m_applied = m_demand;
        if (Enabled) { Stamp(); }
        Apply(renewed: renewed);
    }

    /// <summary>Stops reading the adapter.</summary>
    public void Dispose() {
        Volatile.Write(location: ref m_disposed, value: 1);
        Interlocked.Exchange(location1: ref m_adapter, value: null)?.Dispose();
    }

    private void Stamp() {
        if (probe?.Root?.Runtime is not { Latest: { } latest } runtime || (latest.Frame == m_stampedFrame)) { return; }
        m_stampedFrame = latest.Frame;
        m_stamps[(int)(latest.Frame & (StampRing - 1))] = (latest.Frame, Stopwatch.GetTimestamp());
        if (m_operator) { WatchSpike(runtime: runtime, frame: latest.Frame); }
    }
    // Holds the longest host interval for the operator's readout: a frame whose interval exceeds the ring's mean by
    // SpikeFactor and the one held is read SpikeSettleFrames later, when its timestamps have completed, so a rare long
    // frame is described with the passes and background jobs around it however long ago the readout is asked for. The
    // readout's accessors allocate, so they run once a held spike, never every frame.
    private void WatchSpike(RenderGraphRuntime runtime, long frame) {
        if (m_spikeDue >= 0L) {
            if (frame < m_spikeDue) { return; }

            var text = new StringBuilder();

            DescribeFrames(focus: m_spikeFrame, runtime: runtime, text: text);
            if (text.Length > 0) { (m_heldInterval, m_heldSpike) = (m_spikeInterval, text.ToString()); }
            m_spikeDue = -1L;
            return;
        }

        var interval = HostIntervalMilliseconds(frame: frame);
        var (sum, count) = (0d, 0);

        for (var back = 1L; (back < StampRing); back++) {
            var held = HostIntervalMilliseconds(frame: (frame - back));

            if (!double.IsNaN(held)) { (sum, count) = ((sum + held), (count + 1)); }
        }
        if (double.IsNaN(interval) || (count == 0) || (interval <= (SpikeFactor * (sum / count))) || (interval <= m_heldInterval)) { return; }
        (m_spikeFrame, m_spikeDue, m_spikeInterval) = (frame, (frame + SpikeSettleFrames), interval);
    }

    // Opens the adapter reader off the frame thread (a provider's library load can take long enough to hitch a frame) and
    // keeps one opening in flight. A reader that finishes opening after the demand ended, or after disposal, is disposed
    // by the task that opened it, so the reader exists only while a readout is wanted.
    private void OpenAdapter() {
        if ((Volatile.Read(location: ref m_adapter) is not null) || (Volatile.Read(location: ref m_adapterOpening) != 0) || (Interlocked.Exchange(location1: ref m_adapterOpening, value: 1) != 0)) { return; }

        StartReader();
    }

    // Only an actual open captures the adapter. Renewing demand can run every frame.
    [OffPool(reason: OffPoolReason.Io)]
    private void StartReader() {
        var adapter = deviceProfile?.Current.Adapter;
        _ = Task.Run(action: () => {
            var recorder = new AdapterTelemetryRecorder(telemetry: AdapterTelemetry.Open(adapter: adapter), interval: AdapterSampleInterval, keepLatest: true);

            Volatile.Write(location: ref m_adapter, value: recorder);
            if ((Volatile.Read(location: ref m_disposed) != 0) || (Volatile.Read(location: ref m_clockWanted) == 0)) { Interlocked.Exchange(location1: ref m_adapter, value: null)?.Dispose(); }
            Volatile.Write(location: ref m_adapterOpening, value: 0);
        });
    }

    // The quiet stamp of the window a readout's milliseconds cover, the latest `frames` render graph frames. With no frame
    // stamped the window opens now, which no load sample covers, so it is no verdict.
    private string QuietStamp(int frames) {
        var from = ((probe?.Root?.Runtime is { } runtime) ? WindowStart(runtime: runtime, frames: frames) : 0L);

        return Puck.Hosting.QuietWindow.Since(from: ((from == 0L) ? Stopwatch.GetTimestamp() : from)).Stamp;
    }
    private string QuietStamp() => QuietStamp(frames: ((probe?.Root?.Runtime is { } runtime) ? WindowFrames(runtime: runtime) : 1));
    // The first stamp of any frame in the latest `frames`, or zero when none was seen.
    private long WindowStart(RenderGraphRuntime runtime, int frames) {
        if (runtime.Latest is not { } latest) { return 0L; }

        var first = (latest.Frame - Math.Max(val1: frames, val2: 1) + 1L);
        var from = long.MaxValue;

        foreach (var (frame, stamp) in m_stamps) {
            if ((stamp != 0L) && (frame >= first) && (frame <= latest.Frame)) { from = Math.Min(val1: from, val2: stamp); }
        }

        return ((from == long.MaxValue) ? 0L : from);
    }

    // The adapter's graphics clock over the span of the latest `frames` render graph frames, its share of the adapter's
    // highest clock, and the world view's render scale: the two facts that decide how far the milliseconds above can be
    // compared with another run's. A span shorter than two readings is widened to two, and the line says how long it is.
    private string ClockLine(RenderGraphRuntime runtime, int frames) {
        var text = new StringBuilder(value: "gpu-clock: ");

        if (Volatile.Read(location: ref m_adapter) is not { } adapter) {
            text.Append(value: "not sampling yet (the adapter reader starts when timing turns on; ask again in a moment)");
        } else if (adapter.Info.Unavailable is { } unavailable) {
            text.Append(value: $"unavailable (no adapter telemetry: {unavailable})");
        } else {
            var now = Stopwatch.GetTimestamp();
            var from = WindowStart(runtime: runtime, frames: frames);
            var widest = (now - (long)(2d * AdapterSampleInterval.TotalSeconds * Stopwatch.Frequency));

            from = ((from == 0L) ? widest : Math.Min(val1: from, val2: widest));

            var summary = adapter.Summarize(from: from, to: 0L);
            var seconds = ((now - from) / (double)Stopwatch.Frequency);

            if (summary.GraphicsClockMhz is not { } clock) {
                text.Append(provider: CultureInfo.InvariantCulture, handler: $"no reading in the last {seconds:0.00} s ({adapter.Info.Provider} reports no graphics clock)");
            } else {
                text.Append(provider: CultureInfo.InvariantCulture, handler: $"{clock.Median:0} MHz median ({clock.Min:0}..{clock.Max:0}) over the last {seconds:0.00} s, {summary.Samples} reading(s)");
                if (adapter.Info.MaxGraphicsClockMhz is { } ceiling) {
                    var fraction = (clock.Median / ceiling);

                    text.Append(provider: CultureInfo.InvariantCulture, handler: $", {fraction:P0} of the adapter's {ceiling:0} MHz maximum");
                    if (fraction < AdapterTelemetrySummary.HeldClockFraction) {
                        text.Append(provider: CultureInfo.InvariantCulture, handler: $"; under {AdapterTelemetrySummary.HeldClockFraction:P0} of it, so these milliseconds read high");
                    }
                }
                if (summary.UtilizationPercent is { } utilization) {
                    text.Append(provider: CultureInfo.InvariantCulture, handler: $", utilization {utilization.Median:0}%");
                }
            }
        }
        if (settings is not null) {
            var view = WorldViewGraphs.WorldInstance;
            var pin = settings.Resolution(view: view).Pin;
            var mode = (!settings.Enabled(view: view) ? "off" : ((pin > 0f) ? "pin" : "auto"));

            text.Append(provider: CultureInfo.InvariantCulture, handler: $"\nrender-scale: view={view} {mode} grid={(settings.Grid(view: view) * 100d):0.#}% ceiling={(settings.Ceiling(view: view) * 100f):0.#}%");
        }

        return text.ToString();
    }

    // The most frames any timed node's completed window covers: the span a pass's per-frame figure is averaged over.
    private static int WindowFrames(RenderGraphRuntime runtime) {
        var frames = 0;

        for (var index = 0; (index < runtime.Instances.Instances.Count); index++) {
            if (runtime.Producer(instance: index) is null) { frames = Math.Max(val1: frames, val2: runtime.Node(instance: index).TimingWindowFrames); }
        }

        return frames;
    }

    private void Apply(bool renewed) {
        if (probe?.Root?.Runtime is not { } runtime) { return; }
        for (var index = 0; (index < runtime.Instances.Instances.Count); index++) {
            if (runtime.Producer(instance: index) is not null) { continue; }
            var node = runtime.Node(instance: index);

            if (renewed) { node.TimingEnabled = false; }
            node.TimingEnabled = Enabled;
        }
    }

    // Each timed node's latest submission as a span on the shared queue clock, with the residencies' uploads and the
    // background jobs that ran among them, ordered by start and relative to the earliest, with the gap
    // before each: the queue's own order of work and what no timestamp covers between.
    /// <summary>Describes the latest completed queue spans.</summary>
    /// <returns>The diagnostic readout.</returns>
    public string DescribeTimeline() {
        var text = new StringBuilder(value: $"[world.gpu-timing timeline: {DemandState} {MeasurementState.Stamp(state: measurement?.Invoke())}, {QuietStamp(frames: 1)}");

        if ((m_operator || m_recording) && (probe?.Root?.Runtime is { } runtime)) {
            var spans = new List<(string Name, double Start, double End, double Sum)>();

            text.Append(value: '\n').Append(value: ClockLine(runtime: runtime, frames: 1));
            text.Append(value: PacingLine(pacing: PacingOver(runtime: runtime, frames: 1)));

            for (var index = 0; (index < runtime.Instances.Instances.Count); index++) {
                if (runtime.Producer(instance: index) is not null) { continue; }
                var node = runtime.Node(instance: index);
                var (start, end) = node.LatestTimingSpan;

                if (end > start) { spans.Add(item: (runtime.Instances.Instances[index].Name, start, end, node.LatestTimingMilliseconds)); }
            }
            if (spans.Count > 0) {
                var (first, last) = (spans.Min(selector: static span => span.Start), spans.Max(selector: static span => span.End));

                foreach (var upload in SdfVm.SdfGpuJobLog.UploadsBetween(fromMilliseconds: first, toMilliseconds: last)) {
                    spans.Add(item: ($"upload {upload.Residency}", upload.StartMilliseconds, upload.EndMilliseconds, upload.Milliseconds));
                }
                foreach (var job in SdfVm.SdfGpuJobLog.Between(fromMilliseconds: first, toMilliseconds: last)) {
                    spans.Add(item: ($"background {job.Kind}", job.StartMilliseconds, job.EndMilliseconds, (job.EndMilliseconds - job.StartMilliseconds)));
                }
            }
            spans.Sort(comparison: static (a, b) => a.Start.CompareTo(value: b.Start));
            var origin = ((spans.Count > 0) ? spans[0].Start : 0d);
            var previousEnd = origin;

            foreach (var (name, start, end, sum) in spans) {
                text.Append(provider: CultureInfo.InvariantCulture, handler: $"\n{(start - origin),10:0.000} +{(end - start),8:0.000} ms (per-submission) timed={sum:0.000} ms gap-before={Math.Max(0d, (start - previousEnd)),8:0.000} ms {name}");
                previousEnd = Math.Max(val1: previousEnd, val2: end);
            }
        }
        return text.Append(value: ']').ToString();
    }

    /// <summary>Reads each pass whose completed window the nodes hold, by the name the readout prints (the node's name, a
    /// slash, the pass), and the queue's work outside them over the same window: each residency's upload
    /// (<c>upload/&lt;residency&gt;</c>) and its parts (<c>…/copies</c>, <c>…/still</c>, <c>…/pose</c>,
    /// <c>…/shadows</c>), each kind of background job (<c>background/&lt;kind&gt;</c>), and the split of the interval
    /// between consecutive frame ends (<c>queue/</c>). Nodes that refuse timing or hold no completed window have none.</summary>
    /// <returns>The readings; empty while no consumer asks for timestamps.</returns>
    public List<GpuPassTiming> Readings() {
        var readings = new List<GpuPassTiming>();

        if (!(m_operator || m_recording) || (probe?.Root?.Runtime is not { } runtime)) { return readings; }
        for (var index = 0; (index < runtime.Instances.Instances.Count); index++) {
            if (runtime.Producer(instance: index) is not null) { continue; }
            var node = runtime.Node(instance: index);
            var name = runtime.Instances.Instances[index].Name;

            if (node.TimingRefusal is not null) { continue; }
            foreach (var timing in node.TimingsAt(frame: (runtime.Latest?.Frame ?? 0L))) {
                readings.Add(item: timing with { Pass = $"{name}/{timing.Pass}" });
            }
        }
        if (WindowOf(runtime: runtime) is not { } window) { return readings; }

        var frames = window.Frames;

        foreach (var (residency, sum) in window.Uploads) {
            Add(pass: $"upload/{residency}", milliseconds: sum.Milliseconds, samples: sum.Count, most: sum.Most);
            Add(pass: $"upload/{residency}/copies", milliseconds: sum.Copies, samples: sum.Count);
            Add(pass: $"upload/{residency}/still", milliseconds: sum.Still, samples: sum.Count);
            Add(pass: $"upload/{residency}/pose", milliseconds: sum.Pose, samples: sum.Count);
            Add(pass: $"upload/{residency}/shadows", milliseconds: sum.Shadows, samples: sum.Count);
        }
        foreach (var (kind, sum) in window.Background) { Add(pass: $"background/{kind}", milliseconds: sum.Milliseconds, samples: sum.Count, most: sum.Most); }
        Add(pass: "queue/passes", milliseconds: window.Passes, samples: frames);
        Add(pass: "queue/upload", milliseconds: window.UploadTime, samples: frames);
        Add(pass: "queue/background", milliseconds: window.BackgroundTime, samples: frames);
        Add(pass: "queue/unmarked", milliseconds: window.Unmarked, samples: frames);
        Add(pass: "queue/idle-upper-bound", milliseconds: window.IdleUpperBound, samples: frames);
        Add(pass: "queue/end-to-end", milliseconds: window.EndToEnd, samples: frames);
        return readings;

        // A sum over the window as a reading: per sample, per presented frame, and marked read (LastSubmission) so a
        // report counts it.
        void Add(string pass, double milliseconds, int samples, double most = 0d) =>
            readings.Add(item: new GpuPassTiming(LastSubmission: samples, MaxMilliseconds: most, Milliseconds: (milliseconds / Math.Max(val1: 1, val2: samples)), Pass: pass, PerFrameMs: (milliseconds / frames), Samples: samples));
    }

    /// <summary>Describes each pass's rolling timestamp window.</summary>
    /// <param name="all">Whether to list every node and pass; otherwise a node that is refused or awaiting timestamps, and a
    /// pass that is stale, unmeasured or timed at zero throughout, is counted on one closing line
    /// (<see cref="IdleFold"/>) and not listed.</param>
    /// <returns>The diagnostic readout.</returns>
    public string Describe(bool all = false) {
        var text = new StringBuilder(value: $"[world.gpu-timing: {DemandState} window={Puck.Shaders.ShaderPipelineRenderNode.TimingWindow} {MeasurementState.Stamp(state: measurement?.Invoke())}, {QuietStamp()}");

        if ((m_operator || m_recording) && (probe?.Root?.Runtime is { } runtime)) {
            var fold = (all ? null : new IdleFold());
            var window = WindowOf(runtime: runtime);

            text.Append(value: '\n').Append(value: ClockLine(runtime: runtime, frames: WindowFrames(runtime: runtime)));
            AppendPacing(text: text, runtime: runtime, window: window);
            for (var index = 0; (index < runtime.Instances.Instances.Count); index++) {
                if (runtime.Producer(instance: index) is not null) { continue; }
                var node = runtime.Node(instance: index);
                var name = runtime.Instances.Instances[index].Name;

                if (node.TimingRefusal is { } refusal) {
                    if (fold is null) { text.Append(value: $"\n{name}: refused {refusal}"); } else { fold.Add(name: name, reason: "refused"); }
                    continue;
                }
                var timings = node.TimingsAt(frame: (runtime.Latest?.Frame ?? 0L));
                if (timings.IsEmpty) {
                    if (fold is null) { text.Append(value: $"\n{name}: awaiting completed timestamps"); } else { fold.Add(name: name, reason: "awaiting"); }
                }
                foreach (var timing in timings) {
                    var state = timing.Stale ? "stale" : timing.Samples == 0 ? "unmeasured" : "present";

                    if (fold is not null) {
                        if (state != "present") {
                            fold.Add(name: name, reason: state);
                            continue;
                        }
                        if ((timing.Milliseconds == 0d) && (timing.PerFrameMs == 0d) && (timing.MaxMilliseconds == 0d)) {
                            fold.Add(name: name, reason: "zero");
                            continue;
                        }
                    }
                    text.Append(provider: CultureInfo.InvariantCulture, handler: $"\n{name}/{timing.Pass}: per-submission={timing.Milliseconds:0.000} ms median-submission={timing.MedianMilliseconds:0.000} ms per-presented-frame={timing.PerFrameMs:0.000} ms samples={timing.Samples} frames={node.TimingWindowFrames} submission={node.LatestTimingSubmission} lastSubmission={timing.LastSubmission} {state} max-submission={timing.MaxMilliseconds:0.000} ms maxFrame={timing.MaxFrame}");
                }
            }
            if (fold?.Describe() is { } idleLine) { text.Append(value: '\n').Append(value: idleLine); }
            if (window is not null) { DescribeQueue(text: text, window: window); }
            DescribeFrames(focus: null, runtime: runtime, text: text);
            if (m_heldSpike is { } spike) {
                text.Append(provider: CultureInfo.InvariantCulture, handler: $"\nheld-spike (the longest host interval since timing turned on, {m_heldInterval:0.0} ms ending frame {m_spikeFrame}, read when its timestamps completed):").Append(value: spike);
            }
        }
        return text.Append(value: ']').ToString();
    }

    // One frame of the render graph as the queue ran it: the nodes' submissions of the frame joined, with the host's clock
    // when the first was handed over.
    private readonly record struct GraphFrame(long Frame, double Start, double End, double Busy, double Covered, long SubmittedAt, string Nodes);

    // A joint interleaves the stages of several nodes. Their first-to-last spans can overlap even on one
    // queue, so fold the union in start order. Only the pass pairs themselves are additive. Keep the
    // numeric workspace across chapter readings, never a reference to a retired graph.
    private readonly List<(GpuFrameTiming Timing, int Node)> m_samples = [];

    private (List<(string Name, ShaderPipelineRenderNode Node)> Nodes, List<GraphFrame> Frames) ReadGraphFrames(RenderGraphRuntime runtime, long latest, bool details = false) {
        var nodes = new List<(string Name, ShaderPipelineRenderNode Node)>();
        var frames = new List<GraphFrame>(capacity: ShaderPipelineRenderNode.TimingWindow);
        Span<GpuFrameTiming> buffer = stackalloc GpuFrameTiming[ShaderPipelineRenderNode.TimingWindow];

        lock (m_samples) {
            m_samples.Clear();
            for (var index = 0; index < runtime.Instances.Instances.Count; index++) {
                if (runtime.Producer(instance: index) is not null) { continue; }
                var node = runtime.Node(instance: index);

                if (node.TimingRefusal is not null) { continue; }
                if (details) { nodes.Add(item: (runtime.Instances.Instances[index].Name, node)); }
                foreach (ref readonly var record in node.FrameTimingsAt(frame: latest, destination: buffer)) {
                    m_samples.Add(item: (record, index));
                }
            }
            m_samples.Sort(comparison: static (left, right) => {
                var order = left.Timing.Frame.CompareTo(right.Timing.Frame);

                return ((order != 0) ? order : left.Timing.StartMilliseconds.CompareTo(right.Timing.StartMilliseconds));
            });
            var names = (details ? new StringBuilder() : null);

            for (var at = 0; at < m_samples.Count;) {
                var first = m_samples[at].Timing;
                var end = first.StartMilliseconds;
                var submitted = first.SubmittedAt;
                var (busy, covered) = (0d, 0d);

                names?.Clear();
                while ((at < m_samples.Count) && (m_samples[at].Timing.Frame == first.Frame)) {
                    var (record, index) = m_samples[at++];

                    covered += Math.Max(0d, record.EndMilliseconds - Math.Max(end, record.StartMilliseconds));
                    end = Math.Max(end, record.EndMilliseconds);
                    busy += record.PassMilliseconds;
                    submitted = Math.Min(submitted, record.SubmittedAt);
                    names?.Append(provider: CultureInfo.InvariantCulture, handler: $"{((names.Length > 0) ? " " : "")}{runtime.Instances.Instances[index].Name}={record.PassMilliseconds:0.00}");
                }
                frames.Add(item: new GraphFrame(first.Frame, first.StartMilliseconds, end, busy, covered, submitted, names?.ToString() ?? string.Empty));
            }
        }
        return (nodes, frames);
    }

    // Each node's first and last marks enclose both its passes and its unmarked commands. A gap between those
    // envelopes, uploads and jobs can include an uninstrumented submit (such as presentation). GPU marks alone
    // bound idle time from above. A host submit stamp has a different epoch and can precede a batch flush.
    private readonly record struct FrameQueue(double EndToEnd, double Passes, double Uploads, double Background, double Unmarked) {
        public double IdleUpperBound => Math.Max(0d, (EndToEnd - Passes - Uploads - Background - Unmarked));
    }
    // Charge the same frame pairs in the breakdown and in every total. Refuse overlapping windows and spans
    // crossing a boundary. A single queue cannot run a job across a frame's last pass.
    private static FrameQueue? QueueOf(GraphFrame frame, GraphFrame previous, SdfVm.SdfUploadSpan[] uploads, SdfVm.SdfGpuJobSpan[] jobs, QueueWindow? window = null) {
        if ((previous.Frame != (frame.Frame - 1L)) || (frame.Start < previous.End)) { return null; }

        var (upload, background) = (0d, 0d);

        foreach (var span in uploads) {
            if ((span.EndMilliseconds <= previous.End) || (span.StartMilliseconds >= frame.End)) { continue; }
            if ((span.StartMilliseconds < previous.End) || (span.EndMilliseconds > frame.End)) { return null; }
            upload += span.Milliseconds;
        }
        foreach (var job in jobs) {
            if ((job.EndMilliseconds <= previous.End) || (job.StartMilliseconds >= frame.End)) { continue; }
            if ((job.StartMilliseconds < previous.End) || (job.EndMilliseconds > frame.End)) { return null; }
            background += (job.EndMilliseconds - job.StartMilliseconds);
        }
        var queue = new FrameQueue(Background: background, EndToEnd: (frame.End - previous.End), Passes: frame.Busy, Unmarked: Math.Max(0d, (frame.Covered - frame.Busy)), Uploads: upload);

        // The absolute marks are converted to milliseconds separately. Allow a nanosecond of round-off.
        if ((queue.Passes + queue.Unmarked + upload + background) > (queue.EndToEnd + 1e-6)) { return null; }
        if (window is not null) {
            window.Frames++;
            window.Passes += queue.Passes;
            window.UploadTime += upload;
            window.BackgroundTime += background;
            window.Unmarked += queue.Unmarked;
            window.IdleUpperBound += queue.IdleUpperBound;
            window.EndToEnd += queue.EndToEnd;
            window.MaxIdle = Math.Max(val1: window.MaxIdle, val2: queue.IdleUpperBound);
            window.EndToEnds.Add(item: queue.EndToEnd);
            window.PassesByFrame.Add(item: queue.Passes);
            window.IdleByFrame.Add(item: queue.IdleUpperBound);
            foreach (var span in uploads) {
                if (StartsIn(start: span.StartMilliseconds, from: previous.End, to: frame.End)) { window.Add(span); }
            }
            foreach (var job in jobs) {
                if (StartsIn(start: job.StartMilliseconds, from: previous.End, to: frame.End)) { window.Add(job); }
            }
        }
        return queue;
    }
    private static bool StartsIn(double start, double from, double to) => ((start >= from) && (start < to));

    private sealed class QueueWindow {
        public int Frames;
        public double Passes;
        public double UploadTime;
        public double BackgroundTime;
        public double Unmarked;
        public double IdleUpperBound;
        public double EndToEnd;
        // The one frame of the window with the most idle, and each counted frame's end-to-end, pass and idle time, which the
        // medians read.
        public double MaxIdle;
        public readonly List<double> EndToEnds = [];
        public readonly List<double> PassesByFrame = [];
        public readonly List<double> IdleByFrame = [];
        public readonly SortedDictionary<string, UploadSum> Uploads = new(comparer: StringComparer.Ordinal);
        public readonly SortedDictionary<GpuQueueCategory, JobSum> Background = [];

        public void Add(in SdfVm.SdfUploadSpan span) {
            if (!Uploads.TryGetValue(key: span.Residency, value: out var sum)) { Uploads[span.Residency] = sum = new UploadSum(); }
            sum.Count++;
            sum.Milliseconds += span.Milliseconds;
            sum.Most = Math.Max(val1: sum.Most, val2: span.Milliseconds);
            sum.Copies += span.CopiesMilliseconds;
            sum.Still += span.StillMilliseconds;
            sum.Pose += span.PoseMilliseconds;
            sum.Shadows += span.ShadowsMilliseconds;
        }
        public void Add(in SdfVm.SdfGpuJobSpan job) {
            if (!Background.TryGetValue(key: job.Kind, value: out var sum)) { Background[job.Kind] = sum = new JobSum(); }
            sum.Count++;
            sum.Milliseconds += (job.EndMilliseconds - job.StartMilliseconds);
            sum.Most = Math.Max(val1: sum.Most, val2: (job.EndMilliseconds - job.StartMilliseconds));
        }
    }
    private sealed class UploadSum {
        public int Count;
        public double Milliseconds;
        public double Most;
        public double Copies;
        public double Still;
        public double Pose;
        public double Shadows;
    }
    private sealed class JobSum {
        public int Count;
        public double Milliseconds;
        public double Most;
    }
    // Reads the window of `frames` against the queue's log.
    private static QueueWindow? ReadQueueWindow(List<GraphFrame> frames) {
        if (frames.Count < 2) { return null; }

        var (first, last) = (frames[0], frames[^1]);
        var uploads = SdfVm.SdfGpuJobLog.UploadsBetween(fromMilliseconds: first.End, toMilliseconds: last.End);
        var jobs = SdfVm.SdfGpuJobLog.Between(fromMilliseconds: first.End, toMilliseconds: last.End);
        var window = new QueueWindow();

        for (var index = 1; (index < frames.Count); index++) {
            _ = QueueOf(frame: frames[index], jobs: jobs, previous: frames[index - 1], uploads: uploads, window: window);
        }
        return ((window.Frames > 0) ? window : null);
    }
    private static void DescribeQueue(QueueWindow window, StringBuilder text) {
        var frames = window.Frames;

        foreach (var (residency, sum) in window.Uploads) {
            text.Append(provider: CultureInfo.InvariantCulture, handler: $"\nupload/{residency}: per-presented-frame={(sum.Milliseconds / frames):0.000} ms per-upload={(sum.Milliseconds / sum.Count):0.000} ms uploads={sum.Count} frames={window.Frames} copies={(sum.Copies / frames):0.000} still={(sum.Still / frames):0.000} pose={(sum.Pose / frames):0.000} shadows={(sum.Shadows / frames):0.000} ms a frame max-upload={sum.Most:0.000} ms");
        }
        foreach (var (kind, sum) in window.Background) {
            text.Append(provider: CultureInfo.InvariantCulture, handler: $"\nbackground/{kind}: per-presented-frame={(sum.Milliseconds / frames):0.000} ms per-job={(sum.Milliseconds / sum.Count):0.000} ms jobs={sum.Count} frames={window.Frames} max-job={sum.Most:0.000} ms");
        }
        text.Append(provider: CultureInfo.InvariantCulture, handler: $"\nqueue: per-presented-frame end-to-end={window.EndToEnd / frames:0.000} ms passes={window.Passes / frames:0.000} upload={window.UploadTime / frames:0.000} background={window.BackgroundTime / frames:0.000} unmarked={window.Unmarked / frames:0.000} idle-upper-bound={window.IdleUpperBound / frames:0.000} frames={frames} (unmarked within submissions, idle at most the gaps between timed submissions)");
        text.Append(provider: CultureInfo.InvariantCulture, handler: $"\nqueue-median: per-frame end-to-end={MedianOf(values: window.EndToEnds):0.000} ms passes={MedianOf(values: window.PassesByFrame):0.000} ms idle-upper-bound={MedianOf(values: window.IdleByFrame):0.000} ms (a mean far from its median means the window held two states)");
    }
    private static double MedianOf(List<double> values) {
        if (values.Count == 0) { return 0d; }

        var ascending = values.ToArray();

        Array.Sort(array: ascending);

        return Puck.Maths.OrderStatistics.Quantile(ascending: ascending, fraction: 0.5);
    }
    // The gap in the queue, in milliseconds, past which the passes of the frames after it cost more (the GPU idled long
    // enough to drop its clock and cool its caches), which only a paced presentation leaves.
    private const double IdleGapMilliseconds = 1d;
    // One line a reader cannot miss when a paced window held an idle gap: its mean mixes the two GPU states the gap makes.
    private string? IdleWarning(QueueWindow? window, PresentationPacing? pacing) {
        if ((window is null) || (pacing is null or PresentationPacing.Unbounded) || (window.MaxIdle < IdleGapMilliseconds)) { return null; }

        return string.Create(provider: CultureInfo.InvariantCulture, handler: $"!! the GPU idled in this window while presentation was {PresentPacingControl.Token(pacing: pacing.Value)} (idle-upper-bound up to {window.MaxIdle:0.0} ms in one frame, {(window.IdleUpperBound / window.Frames):0.00} ms a frame on average): the frames after an idle gap of {IdleGapMilliseconds:0} ms or more run slower, so these means mix two GPU states; read a pass or tree timing with world.unbounded on");
    }
    // How presentation was paced over the latest `frames` render graph frames, or null on a host with no pacing control.
    private PresentationPacing? PacingOver(RenderGraphRuntime runtime, int frames) {
        if (pacing is null) { return null; }

        var from = WindowStart(runtime: runtime, frames: frames);

        return pacing.PacingSince(fromTimestamp: ((from == 0L) ? Stopwatch.GetTimestamp() : from));
    }
    // The pacing line, then the idle warning when the window earns it, after a readout's clock line.
    private void AppendPacing(StringBuilder text, RenderGraphRuntime runtime, QueueWindow? window) {
        var pace = PacingOver(runtime: runtime, frames: WindowFrames(runtime: runtime));

        text.Append(value: PacingLine(pacing: pace));
        if (IdleWarning(window: window, pacing: pace) is { } warning) { text.Append(value: '\n').Append(value: warning); }
    }
    private static string PacingLine(PresentationPacing? pacing) => ((pacing is null)
        ? string.Empty
        : $"\npresentation: {PresentPacingControl.Token(pacing: pacing.Value)} over the window{(pacing == PresentationPacing.Unbounded ? " (no present timer, no refresh wait, so the queue does not idle)" : string.Empty)}");

    // Says which frame of the window was longest on the queue and where every millisecond of it went: each frame's span
    // from the previous frame's last pass to its own last (end-to-end, which a saturated queue runs at the host's interval)
    // split into the graph's passes, the residencies' uploads, the background jobs and the gaps within and between submissions.
    // The longest frame names its passes, its uploads with their parts and its background jobs, the gap
    // between the host's hand-over of it and of the frame before it and the host's interval between the two. A focus
    // frame, when the window holds it, is described in the longest one's place (a held spike's own frame).
    private void DescribeFrames(long? focus, RenderGraphRuntime runtime, StringBuilder text) {
        if (runtime.Latest is not { } latest) { return; }

        var (nodes, frames) = ReadGraphFrames(latest: latest.Frame, runtime: runtime, details: true);

        if (frames.Count == 0) { return; }

        var uploads = SdfVm.SdfGpuJobLog.UploadsBetween(fromMilliseconds: frames[0].Start, toMilliseconds: frames[^1].End);
        var jobs = SdfVm.SdfGpuJobLog.Between(fromMilliseconds: frames[0].Start, toMilliseconds: frames[^1].End);
        var queues = new Dictionary<long, FrameQueue>();
        var slowest = frames[0];
        var longest = double.NegativeInfinity;

        text.Append(value: "\nframes (frame:end-to-end=passes+upload+background+unmarked+idle-upper-bound ms between consecutive frame ends, '-' without a complete pair):");
        for (var index = 0; (index < frames.Count); index++) {
            var frame = frames[index];

            if ((index > 0) && (QueueOf(frame: frame, jobs: jobs, previous: frames[index - 1], uploads: uploads) is { } queue)) {
                queues[frame.Frame] = queue;
                text.Append(provider: CultureInfo.InvariantCulture, handler: $" {frame.Frame}:{queue.EndToEnd:0.0}={queue.Passes:0.0}+{queue.Uploads:0.0}+{queue.Background:0.0}+{queue.Unmarked:0.0}+{queue.IdleUpperBound:0.0}");
            } else {
                text.Append(provider: CultureInfo.InvariantCulture, handler: $" {frame.Frame}:-={frame.Busy:0.0}+-");
            }
            // The longest end-to-end, or the longest span where no frame has a predecessor.
            var length = (queues.TryGetValue(key: frame.Frame, value: out var held) ? held.EndToEnd : (frame.End - frame.Start));

            if ((focus is { } wanted) ? (frame.Frame == wanted) : (length > longest)) { (slowest, longest) = (frame, length); }
        }
        if ((focus is { } focused) && (slowest.Frame != focused)) {
            text.Append(provider: CultureInfo.InvariantCulture, handler: $"\nspike-frame: {focused} has no timed submission in the window (the host waited without the graph rendering it)");
            return;
        }

        var previous = frames.Find(match: frame => (frame.Frame == (slowest.Frame - 1L)));
        var hostInterval = HostIntervalMilliseconds(frame: slowest.Frame);
        var submitGap = ((previous.Nodes is not null) ? ((slowest.SubmittedAt - previous.SubmittedAt) * 1000d / Stopwatch.Frequency) : double.NaN);
        var share = (queues.TryGetValue(key: slowest.Frame, value: out var found) ? found : new FrameQueue(Background: double.NaN, EndToEnd: double.NaN, Passes: slowest.Busy, Unmarked: double.NaN, Uploads: double.NaN));

        text.Append(provider: CultureInfo.InvariantCulture, handler: $"\n{((focus is null) ? "slowest-frame" : "spike-frame")}: frame={slowest.Frame} end-to-end={Show(share.EndToEnd)} ms passes={slowest.Busy:0.000} ms upload={Show(share.Uploads)} ms background={Show(share.Background)} ms unmarked={Show(share.Unmarked)} ms idle-upper-bound={Show(share.IdleUpperBound)} ms span={(slowest.End - slowest.Start):0.000} ms start-gap={Show((previous.Nodes is not null) ? (slowest.Start - previous.End) : double.NaN)} ms submit-gap={Show(submitGap)} ms host-interval={Show(hostInterval)} ms nodes: {slowest.Nodes}");

        foreach (var (name, node) in nodes) {
            var passes = node.PassMillisecondsAt(renderedFrame: slowest.Frame);
            var timings = node.TimingsAt(frame: latest.Frame);

            for (var pass = 0; ((pass < passes.Length) && (pass < timings.Length)); pass++) {
                if (passes[pass] >= 0.05) { text.Append(provider: CultureInfo.InvariantCulture, handler: $"\n  {name}/{timings[pass].Pass}: {passes[pass]:0.000} ms (per-submission mean {timings[pass].Milliseconds:0.000} ms, median {timings[pass].MedianMilliseconds:0.000} ms, per-presented-frame {timings[pass].PerFrameMs:0.000} ms, max-submission {timings[pass].MaxMilliseconds:0.000} ms in frame {timings[pass].MaxFrame})"); }
            }
        }

        var from = (previous.Nodes is not null) ? previous.End : (slowest.Start - 0.001);

        foreach (var upload in uploads) {
            if (!StartsIn(start: upload.StartMilliseconds, from: from, to: slowest.End)) { continue; }
            text.Append(provider: CultureInfo.InvariantCulture, handler: $"\n  upload {upload.Residency}: {upload.Milliseconds:0.000} ms (copies {upload.CopiesMilliseconds:0.000}, still {upload.StillMilliseconds:0.000}, pose {upload.PoseMilliseconds:0.000}, shadows {upload.ShadowsMilliseconds:0.000}) at {(upload.StartMilliseconds - slowest.Start):+0.000;-0.000} ms from the frame's start");
        }
        foreach (var job in jobs) {
            if (!StartsIn(start: job.StartMilliseconds, from: from, to: slowest.End)) { continue; }
            text.Append(provider: CultureInfo.InvariantCulture, handler: $"\n  background {job.Kind}: {(job.EndMilliseconds - job.StartMilliseconds):0.000} ms at {(job.StartMilliseconds - slowest.Start):+0.000;-0.000} ms from the frame's start");
        }
        return;

        static string Show(double value) => (double.IsNaN(value) ? "-" : value.ToString(format: "0.000", provider: CultureInfo.InvariantCulture));
    }
    // The host's interval from the frame before to this one, as Tick first saw them, or NaN when either was not stamped.
    private double HostIntervalMilliseconds(long frame) {
        var now = m_stamps[(int)(frame & (StampRing - 1))];
        var before = m_stamps[(int)((frame - 1L) & (StampRing - 1))];

        return (((now.Frame == frame) && (before.Frame == (frame - 1L)) && (now.Stamp != 0L) && (before.Stamp != 0L))
            ? ((now.Stamp - before.Stamp) * 1000d / Stopwatch.Frequency)
            : double.NaN);
    }
    /// <summary>Describes each node's share of the frame: the sum of its passes' milliseconds per frame over its
    /// completed submission window, the nodes ordered by that sum, with the frames of the window it rendered in and a
    /// total. A node whose passes measured nothing in the window, or whose sum rounds to zero, is counted on one closing
    /// line (<see cref="IdleFold"/>) and not listed.</summary>
    /// <param name="all">Whether to list every node, those that measured nothing and those at zero included.</param>
    /// <returns>The diagnostic readout.</returns>
    public string DescribeSummary(bool all = false) {
        var text = new StringBuilder(value: $"[world.gpu-timing: {DemandState} window={Puck.Shaders.ShaderPipelineRenderNode.TimingWindow} {MeasurementState.Stamp(state: measurement?.Invoke())}, {QuietStamp()}");

        if ((m_operator || m_recording) && (probe?.Root?.Runtime is { } runtime)) {
            var rows = new List<(string Name, double PerFrameMs, double MedianMs, int Passes, int Samples, int Frames)>();
            var fold = (all ? null : new IdleFold());
            var idleNames = new List<string>();
            var idle = 0;
            var total = 0d;
            var window = WindowOf(runtime: runtime);

            text.Append(value: '\n').Append(value: ClockLine(runtime: runtime, frames: WindowFrames(runtime: runtime)));
            AppendPacing(text: text, runtime: runtime, window: window);

            for (var index = 0; (index < runtime.Instances.Instances.Count); index++) {
                if (runtime.Producer(instance: index) is not null) { continue; }
                var node = runtime.Node(instance: index);

                if (node.TimingRefusal is not null) { continue; }
                var perFrameMs = 0d;
                var passes = 0;
                var samples = 0;

                foreach (var timing in node.TimingsAt(frame: (runtime.Latest?.Frame ?? 0L))) {
                    if (timing.Stale || (timing.Samples == 0)) { continue; }
                    perFrameMs += timing.PerFrameMs;
                    passes++;
                    samples = Math.Max(val1: samples, val2: timing.Samples);
                }
                if (passes == 0) {
                    idle++;
                    idleNames.Add(item: runtime.Instances.Instances[index].Name);
                    continue;
                }
                total += perFrameMs;
                rows.Add(item: (runtime.Instances.Instances[index].Name, perFrameMs, node.TimingFrameMedianMilliseconds, passes, samples, node.TimingWindowFrames));
            }
            rows.Sort(comparison: static (a, b) => b.PerFrameMs.CompareTo(value: a.PerFrameMs));
            text.Append(provider: CultureInfo.InvariantCulture, handler: $"\ntotal: per-presented-frame={total:0.000} ms nodes={rows.Count} idle={idle}");
            foreach (var row in rows) {
                if ((fold is not null) && (row.PerFrameMs < 0.0005d)) {
                    fold.Add(name: row.Name, reason: "zero");
                    continue;
                }
                text.Append(provider: CultureInfo.InvariantCulture, handler: $"\n{row.Name}: per-presented-frame={row.PerFrameMs:0.000} ms median={row.MedianMs:0.000} ms passes={row.Passes} rendered={row.Samples}/{row.Frames}");
            }
            foreach (var name in idleNames) {
                if (fold is null) { text.Append(value: $"\n{name}: idle, no pass measured"); } else { fold.Add(name: name, reason: "idle"); }
            }
            if (fold?.Describe() is { } idleLine) { text.Append(value: '\n').Append(value: idleLine); }
            if (window is not null) { DescribeQueue(text: text, window: window); }
        }
        return text.Append(value: ']').ToString();
    }
    // The queue's work outside the passes over the window of frames the nodes' completed timings hold, or null before two
    // frames are timed.
    private QueueWindow? WindowOf(RenderGraphRuntime runtime) =>
        ((runtime.Latest is { } latest) ? ReadQueueWindow(frames: ReadGraphFrames(latest: latest.Frame, runtime: runtime).Frames) : null);

    private string DemandState => m_operator ? "on" : m_recording ? "on (recording)" : m_dynamicResolution ? "off (recording for dynamic resolution)" : m_allowance ? "off (recording for the background allowance)" : "off";
}
