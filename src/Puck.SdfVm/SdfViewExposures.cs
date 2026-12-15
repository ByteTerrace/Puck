using Puck.Abstractions.Collections;
using System.Numerics;
using Puck.Abstractions.Memory;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>
/// One residency's view exposures: the multiplier each view of a frame maps the luminance it shades by
/// (<see cref="SdfPhotometry.ExposureOf"/>), which its pass block carries and its composite applies, and the view's camera
/// sample of the irradiance volume (<see cref="SdfMeshIrradiance.TrySampleCamera"/>): the share of the sky the air about
/// its camera sees open, which scales the sky's in-scatter into its atmosphere, and the six-axis light a surface no probe
/// answers is lit by. A manual exposure is its <c>EV100</c>. An automatic one meters the view's own image: each view's
/// composite bins its output into a log histogram (<see cref="SdfExposure.Meter"/>), which the composite's recorder hands
/// over once the frame that drew it completes (<see cref="Publish"/>), a few frames after it rendered. The exposure holds
/// while the reading stays within the dead band (<see cref="SdfExposure.Band"/>) of the one it last settled on, and once
/// a reading leaves the band it follows the meter, easing over presentation time, until it settles again; after a camera
/// cut the first destination reading replaces the old target. An already presented view adapts to it at the author's
/// rate, including when the destination's own camera lighting arrives. A view that publishes its luminance partially exposed
/// (<see cref="SdfViewSnapshot.Unexposed"/>) still takes its exposure, which divides its display-referred terms, while
/// its composite applies the window share of it (<see cref="SdfViewSnapshot.WindowAdaptation"/>); it meters its own image
/// at its whole exposure. Presentation only: no value here reaches simulation state.
/// </summary>
public sealed class SdfViewExposures {
    [System.Runtime.CompilerServices.InlineArray(6)]
    private struct LightRows { private Vector4 m_first; }

    // A view's camera light: the open sky share and six-axis light it shows, and the easing from the light it held before
    // (from TransitionAt, on the presentation clock), all seven values held together across a missed read.
    private struct CameraLight {
        internal float AirLight;
        internal LightRows Light;
        internal double? TransitionAt;
        internal float HeldAirLight;
        internal LightRows HeldLight;
        internal SdfCameraSampleSource Last;
    }

    private struct ViewState {
        internal float Ev100;
        internal float HeldEv;
        internal float MeterEv;
        internal bool Adapting;
        internal bool Dormant;
        internal float Metered;
        internal string? MeterSource;
        internal ReferenceRevision Cut;
        internal byte Audience;
        internal long Generation;
        internal int ProbeLevels;
        internal bool SampleOwed;
        internal bool MeterOwed;
        internal float Multiplier;
        // The scale the view's stored light carries (SdfPhotometry.StoredLightScale), zero before the view first stages.
        internal float LightScale;
        // The view's camera light, held under the reach of the sample it was read from: read only through the hold, so
        // light the volume has dropped (an era's start, a withdrawal) is never shaded.
        internal SdfCameraSampleHold<CameraLight> Camera;
        internal string? SampleSource;
        internal double StagedAt;
        internal long StagedFrame;
    }
    private ViewState[] m_views = [];
    private int m_count;
    // The open frame (Stage) its views stage against on their first read, the presentation clock its seconds advance, and
    // whether reads may stage (false while a frame holds every exposure).
    private SdfFrame? m_frame;
    // The open frame's exposure, kept apart from the frame, which its residency writes again at a later capture.
    private SdfExposure m_exposure = SdfExposure.Default;
    private SdfMeshIrradiance? m_irradiance;
    private double m_clock;
    private long m_frameSerial;
    private bool m_open;
    // Each view's newest published image reading not yet staged. A composite's recorder publishes from the node's slot
    // completion, which can run beside another node's recording, so readings cross under their own gate.
    private readonly Lock m_readingGate = new();
    private Reading?[] m_readings = [];

    private sealed class Reading {
        internal readonly uint[] Words = new uint[SdfExposure.MeterWords];
        internal long Generation;
        internal float Multiplier;
        internal float Reference;
        internal float Local;
        internal bool Fresh;
    }

    /// <summary>Gets the brightest luminance, in nits, of the sky the irradiance volume's lighting sees, for the frame
    /// last staged; zero while the volume holds no sky.</summary>
    public float SkyPeakLuminance { get; private set; }
    /// <summary>Gets the revision of every value a read returns: it moves at each <see cref="Stage"/>, and between two
    /// stages each view's reads return the same values (the first read in the frame stages the view, and nothing else
    /// changes what a read returns).</summary>
    public long Revision => m_frameSerial;

    /// <summary>Returns the seconds a staging adapts exposure over: a lockstep frame's (<see cref="SdfFrame.TickLocked"/>)
    /// own presentation time since the frame staged before it, which the ticks decide, so a frame the render graph did
    /// not stage drops no adaptation; the host frame's interval otherwise.</summary>
    /// <param name="frame">The frame being staged.</param>
    /// <param name="previousTime">The presentation time of the frame staged before it, or <see cref="float.NaN"/> for
    /// none.</param>
    /// <param name="frameSeconds">The host frame's interval, in seconds.</param>
    /// <returns>The seconds to adapt over; never negative.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="frame"/> is <see langword="null"/>.</exception>
    public static double SecondsOf(SdfFrame frame, float previousTime, double frameSeconds) {
        ArgumentNullException.ThrowIfNull(argument: frame);

        return (frame.TickLocked
            ? (float.IsFinite(f: previousTime) ? Math.Max(val1: 0d, val2: (frame.Time - previousTime)) : 0d)
            : frameSeconds);
    }
    /// <summary>Hands over the image meter of a frame a view's composite drew, once its submission completed: the view's
    /// newest reading, which the view's next staging reads, replacing any reading not yet staged, and discards unless the
    /// slot still holds the generation the reading was recorded under.</summary>
    /// <param name="view">The view's index in the frame the composite drew.</param>
    /// <param name="generation">The slot's generation when the composite recorded (<see cref="GenerationOf"/>).</param>
    /// <param name="multiplier">The exposure multiplier the composite binned the image at.</param>
    /// <param name="reference">The metered <c>EV100</c> the frame's local adaptation shaded against
    /// (<see cref="MeteredOf"/>), or <see cref="float.NaN"/> for none.</param>
    /// <param name="local">The local adaptation's share the frame shaded with, in [0, 1].</param>
    /// <param name="words">The readback, <see cref="SdfExposure.MeterWords"/> words: the histogram, then the covered
    /// weight.</param>
    /// <exception cref="ArgumentException"><paramref name="words"/> is not <see cref="SdfExposure.MeterWords"/> long.</exception>
    public void Publish(int view, long generation, float multiplier, float reference, float local, ReadOnlySpan<uint> words) {
        if (words.Length != SdfExposure.MeterWords) { throw new ArgumentException(message: $"The image meter's readback is {SdfExposure.MeterWords} words.", paramName: nameof(words)); }
        if (view < 0) { return; }
        lock (m_readingGate) {
            ArrayCapacity.EnsureLength(ref m_readings, view + 1);
            var reading = (m_readings[view] ??= new Reading());
            if (reading.Fresh && generation < reading.Generation) { return; }

            words.CopyTo(destination: reading.Words);
            reading.Generation = generation;
            reading.Multiplier = multiplier;
            reading.Reference = reference;
            reading.Local = local;
            reading.Fresh = true;
        }
    }
    // Takes a view's newest published reading not yet staged, discarding one recorded under a retired generation of the slot.
    private bool TakeReading(int view, Span<uint> words, out float multiplier, out float reference, out float local) {
        lock (m_readingGate) {
            (multiplier, reference, local) = (0f, float.NaN, 0f);
            if ((view >= m_readings.Length) || (m_readings[view] is not { Fresh: true } reading)) { return false; }
            reading.Fresh = false;
            if (reading.Generation != m_views[view].Generation) { return false; }
            reading.Words.CopyTo(destination: words);
            (multiplier, reference, local) = (reading.Multiplier, reading.Reference, reading.Local);
            return true;
        }
    }
    /// <summary>Returns the generation of the view a slot holds: it moves whenever another view (another source, or
    /// another cut, <see cref="SdfViewSnapshot.Source"/>, <see cref="SdfViewSnapshot.CutRevision"/>) takes the slot,
    /// once that view is staged. A meter recorded under it (<see cref="Publish"/>) is read only while the slot holds that
    /// generation, so a reading of a view the slot no longer shows never sets another's exposure. Zero for a slot the
    /// frame does not hold.</summary>
    /// <param name="view">The view's index in the frame's views.</param>
    /// <returns>The generation.</returns>
    public long GenerationOf(int view) => (((view < 0) || (view >= m_count)) ? 0L : m_views[view].Generation);
    /// <summary>Opens a frame's exposures: each view is staged on its first read in the frame (<see cref="MultiplierOf"/>,
    /// <see cref="AirLightOf"/>, <see cref="MeteredOf"/>, <see cref="LightOf"/>), its <c>EV100</c> eased toward its target
    /// over the presentation time since it was last staged, so a view nothing renders or reads meters nothing and a view
    /// rendered at a reduced rate adapts at that rate.</summary>
    /// <param name="frame">The frame.</param>
    /// <param name="irradiance">The residency's irradiance volume, which the camera sample reads.</param>
    /// <param name="seconds">The presentation time since the last frame, in seconds.</param>
    /// <exception cref="ArgumentNullException"><paramref name="frame"/> or <paramref name="irradiance"/> is
    /// <see langword="null"/>.</exception>
    public void Stage(SdfFrame frame, SdfMeshIrradiance irradiance, double seconds) {
        ArgumentNullException.ThrowIfNull(argument: frame);
        ArgumentNullException.ThrowIfNull(argument: irradiance);

        var count = frame.Views.Count;

        if (count > m_views.Length) {
            var first = m_views.Length;
            ArrayCapacity.EnsureLength(ref m_views, count);
            m_views.AsSpan(first).Fill(new ViewState {
                Ev100 = float.NaN, HeldEv = float.NaN, MeterEv = float.NaN, Multiplier = 1f,
            });
        }
        for (var index = count; (index < m_count); index++) {
            // Removing a slot is a binding change even when the same source returns.
            Forget(index);
            m_views[index].Cut = default;
        }

        var demand = frame.DisplayDemand;
        for (var index = 0; index < count; index++) {
            if (!demand.Reads(index)) { m_views[index].Dormant = true; }
        }
        m_count = count;
        m_frame = frame;
        m_exposure = frame.Exposure;
        m_irradiance = irradiance;
        m_clock += Math.Max(val1: 0d, val2: seconds);
        m_open = true;
        m_frameSerial++;
        SkyPeakLuminance = irradiance.SkyPeakLuminance;
    }
    /// <summary>Forgets what a view's exposure kept from the images it metered: its metered and held <c>EV100</c>, its
    /// adaptation and any reading not yet staged, and moves the slot's generation (<see cref="GenerationOf"/>), so a
    /// meter recorded before is never read. The view starts again from its authored exposure and requests its own camera
    /// sample. Called when the instance that renders the view
    /// resets its retained state (<c>SdfWorldPasses</c>); does nothing for a view the frame does not hold.</summary>
    /// <param name="view">The view's index in the frame's views.</param>
    public void Forget(int view) {
        if ((view < 0) || (view >= m_count)) { return; }
        ref var state = ref m_views[view];

        state.Ev100 = float.NaN;
        state.HeldEv = float.NaN;
        state.MeterEv = float.NaN;
        state.Adapting = false;
        state.Metered = 0f;
        state.MeterSource = null;
        state.SampleSource = null;
        state.Camera = default;
        state.SampleOwed = true;
        state.LightScale = 0f;
        state.Generation++;
        state.MeterOwed = true;
        // Staged again on its next read, so no read this frame takes the multiplier the forgotten meter set.
        state.StagedFrame = -1L;
        state.Multiplier = m_exposure.GainAt(ev100: m_exposure.Clamp(ev100: m_exposure.Ev100));
        lock (m_readingGate) {
            if ((view < m_readings.Length) && (m_readings[view] is { } reading)) { reading.Fresh = false; }
        }
    }
    // A residency that vanished from sight may stage no frame while away. Defer
    // the reset until a view actually comes back, preserving its standing image.
    internal void Suspend() {
        for (var index = 0; index < m_count; index++) { m_views[index].Dormant = true; }
    }
    /// <summary>Holds every view's exposure through this frame: a locked tick whose geometry is still landing adapts
    /// nothing, and its reads take the exposures last staged.</summary>
    public void Hold() => m_open = false;
    // Stages a view on its first read in an open frame: samples the volume at its camera, takes its newest image reading
    // and eases its EV100 over the presentation time since it was last staged.
    private void StageView(int index) {
        if (!m_open || (m_views[index].StagedFrame == m_frameSerial) || (m_frame is not { } frame) || (m_irradiance is not { } irradiance)) {
            return;
        }

        var view = frame.Views[index];
        var displayed = frame.DisplayDemand.Reads(index);
        if (m_views[index].Audience != view.Audience || (displayed && m_views[index].Dormant)) {
            m_views[index].Dormant = !displayed;
            Forget(index);
            m_views[index].Audience = view.Audience;
        }
        m_views[index].StagedFrame = m_frameSerial;
        var exposure = frame.Exposure;
        var seconds = (float.IsFinite(f: m_views[index].Ev100) ? ((float)(m_clock - m_views[index].StagedAt)) : 0f);

        m_views[index].StagedAt = m_clock;
        // Another view in the slot is a cut: a new generation, whose camera sample and meter the slot owes afresh. The last
        // sample's light holds, as the exposure does, until the cut's own sample arrives (SampleCamera).
        var cut = view.Cut != m_views[index].Cut;
        if (cut) {
            m_views[index].Cut = view.Cut;
            m_views[index].Generation++;
            m_views[index].SampleOwed = true;
            m_views[index].MeterOwed = true;
            if (m_views[index].Camera.TryRead(irradiance: irradiance, value: out var held) && (held.TransitionAt is not null)) {
                _ = m_views[index].Camera.TryReplace(irradiance: irradiance, value: (held with { TransitionAt = null }));
            }
        }
        if (!displayed) {
            var source = view.Elsewhere ? "elsewhere" : "undisplayed";
            m_views[index].SampleSource = source;
            m_views[index].MeterSource = source;
            m_views[index].Multiplier = exposure.GainAt(ev100: (float.IsFinite(f: m_views[index].Ev100) ? m_views[index].Ev100 : exposure.Ev100));
            m_views[index].LightScale = SdfPhotometry.StoredLightScale(held: m_views[index].LightScale, multiplier: m_views[index].Multiplier);
            return;
        }
        // A quality step changes the set of probes under the same eye. Ask
        // for the new sample while retaining the old light as the start of
        // the adaptation curve, just as when a trace hands off to probes.
        if (m_views[index].ProbeLevels != frame.IndirectLevels) {
            m_views[index].ProbeLevels = frame.IndirectLevels;
            m_views[index].SampleOwed = true;
        }
        SampleCamera(index: index, irradiance: irradiance, view: view, cut: cut);

        // Time spent waiting for the destination histogram belongs to the previous exposure.
        if (m_views[index].MeterOwed) { seconds = 0f; }
        var snap = Meter(exposure: in exposure, index: index);
        var ev100 = exposure.Ev100;

        if (exposure.Mode == SdfExposureMode.Auto) {
            var current = m_views[index].Ev100;

            if (!float.IsFinite(f: m_views[index].HeldEv)) {
                ev100 = (float.IsFinite(f: current) ? current : exposure.Clamp(ev100: exposure.Ev100));
            } else {
                var target = exposure.Clamp(ev100: (m_views[index].HeldEv - exposure.Compensation));

                ev100 = ((snap || !float.IsFinite(f: current)) ? target : (m_views[index].MeterOwed ? current : exposure.Adapt(current: current, seconds: seconds, target: target)));
            }
        }
        m_views[index].Ev100 = ev100;
        m_views[index].Multiplier = exposure.GainAt(ev100: ev100);
        m_views[index].LightScale = SdfPhotometry.StoredLightScale(held: m_views[index].LightScale, multiplier: m_views[index].Multiplier);

        // The meter eases toward the reading it follows; once it arrives, the band holds again.
        if (!snap && !m_views[index].MeterOwed && float.IsFinite(f: m_views[index].HeldEv)) {
            m_views[index].MeterEv = exposure.Adapt(current: m_views[index].MeterEv, seconds: seconds, target: m_views[index].HeldEv);
            if (m_views[index].MeterEv == m_views[index].HeldEv) { m_views[index].Adapting = false; }
        }
    }
    // A view that holds a sample keeps it across a cut until the device answers the cut (TrySampleCamera's holding), then
    // eases from it, as it does when the volume's probes first replace a camera's own trace in a presented shot; a view
    // with no sample takes its first at once. A held sample the volume has since dropped (CameraSampleReach) is no sample:
    // the view shows none until the volume answers again, and eases from nothing it dropped.
    private void SampleCamera(int index, SdfMeshIrradiance irradiance, SdfViewSnapshot view, bool cut) {
        Span<Vector3> light = stackalloc Vector3[6];
        ref var state = ref m_views[index];
        var held = state.Camera.TryRead(irradiance: irradiance, value: out var camera);

        var sampled = irradiance.TrySampleCamera(fresh: state.SampleOwed, holding: held, light: light, position: view.Camera.Position, skyVisibility: out var airLight, source: out var source, reach: out var reach);

        if (sampled) {
            if (state.SampleOwed) {
                // A histogram recorded using the fallback light describes another picture. Let the first
                // destination-lit image choose the new target, even inside the old target's dead band.
                state.Generation++;
                state.MeterOwed = true;
            }
            if (!cut && held && (state.SampleOwed ||
                (source == SdfCameraSampleSource.Probes && camera.Last == SdfCameraSampleSource.CameraTrace))) {
                camera.TransitionAt = m_clock;
                camera.HeldLight = camera.Light;
                camera.HeldAirLight = camera.AirLight;
            }
            state.SampleOwed = false;
            camera.Last = source;
            var share = camera.TransitionAt is { } start
                ? m_exposure.Adapt(0f, 1f, (float)(m_clock - start))
                : 1f;
            if (share >= 1f) { camera.TransitionAt = null; }
            camera.AirLight = share < 1f ? float.Lerp(camera.HeldAirLight, airLight, share) : airLight;
            for (var axis = 0; axis < 6; axis++) {
                var target = new Vector4(light[axis], 1f);
                camera.Light[axis] = share < 1f ? Vector4.Lerp(camera.HeldLight[axis], target, share) : target;
            }
            state.Camera.Hold(reach: reach, value: camera);
        }
        state.SampleSource = (source switch {
            SdfCameraSampleSource.Probes => "probes",
            SdfCameraSampleSource.CameraTrace => "camera-trace",
            _ => (held ? "held" : "none"),
        });
    }
    // The view's camera light while the volume still reaches the sample it was read from, else none.
    private CameraLight CameraOf(int view) =>
        (((m_irradiance is { } irradiance) && m_views[view].Camera.TryRead(irradiance: irradiance, value: out var camera)) ? camera : default);
    // Takes the view's newest image reading, settled for the local adaptation it was shaded with, and moves the band: a
    // first reading initializes the meter. A new generation takes its own target even within the old dead
    // band. A meter already displayed approaches that target at its authored adaptation rate.
    private bool Meter(in SdfExposure exposure, int index) {
        Span<uint> words = stackalloc uint[SdfExposure.MeterWords];

        if (TakeReading(local: out var local, multiplier: out var multiplier, reference: out var reference, view: index, words: words) &&
            exposure.Meter(bins: words[..SdfExposure.MeterBins], luminance: out var luminance, multiplier: multiplier)) {
            var total = 0d;

            foreach (var weight in words[..SdfExposure.MeterBins]) { total += weight; }
            var covered = (float)Math.Clamp(value: (words[SdfExposure.MeterBins] / total), min: 0d, max: 1d);
            var reading = SdfExposure.Settled(covered: covered, local: local, reading: SdfPhotometry.MeteredEv100(luminance: luminance), reference: reference);

            m_views[index].Metered = ((SdfPhotometry.MeterCalibration / 100f) * MathF.Pow(x: 2f, y: reading));
            m_views[index].MeterSource = "image";
            if (m_views[index].MeterOwed || !float.IsFinite(f: m_views[index].HeldEv)) {
                m_views[index].MeterOwed = false;
                m_views[index].HeldEv = reading;
                var first = !float.IsFinite(m_views[index].MeterEv);
                m_views[index].Adapting = !first;
                if (first) { m_views[index].MeterEv = reading; }
                return first;
            }
            if (m_views[index].Adapting || (MathF.Abs(x: (reading - m_views[index].HeldEv)) > exposure.Band)) {
                m_views[index].Adapting = true;
                m_views[index].HeldEv = reading;
            }
            return false;
        }
        m_views[index].MeterSource = ((m_views[index].MeterOwed && float.IsFinite(f: m_views[index].HeldEv)) ? "cut" : (float.IsFinite(f: m_views[index].HeldEv) ? "held" : "initial"));
        return false;
    }
    /// <summary>Returns a view's exposure multiplier, staging the view on its first read in the frame, or one for a view
    /// the frame does not hold.</summary>
    /// <param name="view">The view's index in the frame's views.</param>
    /// <returns>The multiplier, per nit.</returns>
    public float MultiplierOf(int view) {
        if ((view < 0) || (view >= m_count)) { return 1f; }
        StageView(index: view);
        return m_views[view].Multiplier;
    }
    /// <summary>Returns the scale a view's stored light carries (<see cref="SdfPhotometry.StoredLightScale"/>), staging the
    /// view on its first read in the frame: a power of two that follows the view's exposure by whole steps of at least
    /// <see cref="SdfPhotometry.StoredLightBand"/> stops, so it holds while the exposure eases.</summary>
    /// <param name="view">The view's index in the frame's views.</param>
    /// <returns>The scale; one for a view the frame does not hold or that has not staged.</returns>
    public float LightScaleOf(int view) {
        if ((view < 0) || (view >= m_count)) { return 1f; }
        StageView(index: view);
        return ((m_views[view].LightScale > 0f) ? m_views[view].LightScale : 1f);
    }
    /// <summary>Returns the share of the sky the air about a view's camera sees open, which scales the sky's in-scatter
    /// into the view's atmosphere, staging the view on its first read in the frame: one in the open, held at its last
    /// sample while the volume cannot answer and still reaches that sample (<see cref="SdfMeshIrradiance.CameraSampleReach"/>),
    /// and zero until the first sample and once the volume drops the one held.</summary>
    /// <param name="view">The view's index in the frame's views.</param>
    /// <returns>The share, in [0, 1]; zero for a view the frame does not hold.</returns>
    public float AirLightOf(int view) {
        if ((view < 0) || (view >= m_count)) { return 0f; }
        StageView(index: view);
        return CameraOf(view: view).AirLight;
    }
    /// <summary>Returns the scene luminance a view's image meter stands at, in nits, eased as its exposure is and held
    /// within its band, which the local adaptation measures each surface's illumination against, staging the view on its
    /// first read in the frame.</summary>
    /// <param name="view">The view's index in the frame's views.</param>
    /// <returns>The luminance, or zero for a view the frame does not hold or whose image has not metered yet.</returns>
    public float MeteredOf(int view) {
        if ((view < 0) || (view >= m_count)) { return 0f; }
        StageView(index: view);
        return (float.IsFinite(f: m_views[view].MeterEv)
            ? ((SdfPhotometry.MeterCalibration / 100f) * MathF.Pow(x: 2f, y: m_views[view].MeterEv))
            : 0f);
    }
    /// <summary>Writes the light a view's camera sample receives along each of its six axes (+X, -X, +Y, -Y, +Z, -Z), RGB
    /// in nits with W one, staging the view on its first read in the frame; held at its last sample while the volume
    /// cannot answer and still reaches that sample (<see cref="SdfMeshIrradiance.CameraSampleReach"/>), across a cut too,
    /// as the exposure holds. A surface no published probe answers reads it as one probe at the camera.</summary>
    /// <param name="view">The view's index in the frame's views.</param>
    /// <param name="rows">The six rows to fill; zero, W included, for a view the frame does not hold, whose camera
    /// sample never read, or whose sample the volume has since dropped.</param>
    /// <exception cref="ArgumentException"><paramref name="rows"/> is shorter than six.</exception>
    public void LightOf(int view, Span<Vector4> rows) {
        if (rows.Length < 6) { throw new ArgumentException(message: "The camera sample's light is six rows.", paramName: nameof(rows)); }
        rows[..6].Clear();
        if ((view < 0) || (view >= m_count)) { return; }
        StageView(index: view);
        var camera = CameraOf(view: view);

        ((ReadOnlySpan<Vector4>)camera.Light).CopyTo(rows);
    }
    /// <summary>Returns the <c>EV100</c> a view rendered at in the frame last staged, without staging it.</summary>
    /// <param name="view">The view's index in the frame's views.</param>
    /// <returns>The <c>EV100</c>, or <see cref="float.NaN"/> for a view the frame does not hold or that has not rendered.</returns>
    public float Ev100Of(int view) => (((view < 0) || (view >= m_count)) ? float.NaN : m_views[view].Ev100);
    /// <summary>Describes each staged view's exposure: its <c>EV100</c> and multiplier; its image meter's latest reading,
    /// the <c>EV100</c> that reading aims for, where the reading came from (<c>image</c>, <c>held</c> without a new
    /// reading, <c>cut</c> awaiting one rendered after a cut, <c>initial</c> before any) and whether the band holds or
    /// follows; and its camera sample's source and open sky.</summary>
    /// <returns>One line a view.</returns>
    public IReadOnlyList<string> Describe() {
        var lines = new List<string>(capacity: m_count);
        var exposure = m_exposure;

        for (var index = 0; (index < m_count); index++) {
            var metered = float.IsFinite(f: m_views[index].HeldEv);
            var reading = (metered ? $"{m_views[index].Metered:0.###} nits target={exposure.Target(luminance: m_views[index].Metered):0.00} band={(m_views[index].Adapting ? "following" : "holding")}" : "none");
            // A view without a fresh camera sample names what the sample waits for now.
            var wait = (((m_views[index].SampleSource is "none" or "held") && (m_irradiance is { } irradiance)) ? $" wait={irradiance.CameraSampleWait()}" : string.Empty);

            lines.Add(item: $"view {index}: ev100={m_views[index].Ev100:0.00} multiplier={m_views[index].Multiplier:G4} stored=2^{MathF.Log2(x: ((m_views[index].LightScale > 0f) ? m_views[index].LightScale : 1f)):0} meter={reading} source={m_views[index].MeterSource} camera={m_views[index].SampleSource}{wait} air={CameraOf(view: index).AirLight:0.###}");
        }

        return lines;
    }
}
