using System.Buffers.Binary;
using System.Numerics;
using Puck.Abstractions.Collections;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Hosting;
using Puck.Maths;
using Puck.Shaders;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>One submitted lighting-source publication. A consumer pins its buffers through declared graph dependencies
/// before the next write; sky projection and screen reduction have distinct publication owners.</summary>
/// <param name="Owner">The actual producer of this source, never a displayed view.</param>
/// <param name="Sequence">Its monotonically increasing submission sequence.</param>
/// <param name="Tainted">Whether an acquired contributing source contains unfilled external content.</param>
public readonly record struct SdfEnvironmentSubmission(object Owner, long Sequence, bool Tainted) {
    /// <summary>Gets the actual source publication identity.</summary>
    public ReferenceRevision Publication => new(Owner: Owner, Revision: Sequence);
}
// One published map and coefficient table per residency, and one candidate pair beside them. The graph's environment
// producer renders a changed sky into the candidate, reduces it, and copies a candidate the host decided on into the
// published pair (SdfSkyEnvironmentGraph); upload owns only the packed source tables. No sky is rendered on the host.
public sealed partial class SdfWorldTables {
    private readonly SkyEnvironmentPass m_skyEnvironment;

    /// <summary>Gets the map and coefficient payload bytes: the published pair the views read and the candidate pair
    /// beside it, however many views read them.</summary>
    public static int SkyEnvironmentBytes => (2 * SdfSkyEnvironment.PayloadBytes);
    /// <summary>Gets how many environment publications have actually been submitted.</summary>
    public long SkyEnvironmentRenders => m_skyEnvironment.Publication.Renders;
    /// <summary>Gets how many candidate renders have actually been submitted.</summary>
    public long SkyEnvironmentCandidates => m_skyEnvironment.Candidates;
    /// <summary>Gets whether a newer publication may still come from the sky the latest pack holds: a candidate's render is
    /// owed, its coefficients are in flight back to the host, or a candidate decided on awaits its publication. A drift the
    /// standing candidate holds (<see cref="SdfSkyEnvironmentRefresh.DriftFrames"/>) awaits nothing until its frames
    /// pass.</summary>
    public bool SkyEnvironmentAwaiting => (m_skyEnvironment.Demand && (m_skyEnvironment.Awaiting || (m_skyEnvironment.Work != SdfSkyEnvironmentWork.None)));
    /// <summary>Gets the shared two-plane environment map. Its graph producer owns access ordering and borrows it under a
    /// loan, so the tables' disposal leaves it live while a graph still records or publishes it.</summary>
    public GpuLentBuffer SkyEnvironmentMap => m_skyEnvironment.Map;
    /// <summary>Gets the shared nine-coefficient irradiance table, lent as <see cref="SkyEnvironmentMap"/> is.</summary>
    public GpuLentBuffer SkyEnvironmentCoefficients => m_skyEnvironment.Coefficients;
    /// <summary>Gets the candidate two-plane map a changed sky renders into, lent as <see cref="SkyEnvironmentMap"/> is. No
    /// view reads it.</summary>
    public GpuLentBuffer SkyEnvironmentCandidate => m_skyEnvironment.Candidate;
    /// <summary>Gets the candidate map's nine coefficients, which the host reads back for its decision, lent as
    /// <see cref="SkyEnvironmentMap"/> is.</summary>
    public GpuLentBuffer SkyEnvironmentCandidateCoefficients => m_skyEnvironment.CandidateCoefficients;
    /// <summary>Gets the latest submitted projection, or null before any projection. A pending newer submission means
    /// the buffers no longer describe an older completed publication.</summary>
    public SdfEnvironmentSubmission? SubmittedSkyEnvironment => m_skyEnvironment.Publication.Submitted;
    /// <summary>Gets the latest projection whose submission its render node proved complete while it was still the latest
    /// submitted; it is not inferred from a displayed view.</summary>
    public ReferenceRevision CompletedSkyEnvironment => m_skyEnvironment.Publication.Completed;

    internal bool SkyEnvironmentDemand => m_skyEnvironment.Demand;
    internal bool SkyEnvironmentHasImages => SdfSkyEnvironmentRefresh.HasImages(block: m_skyRecord[0], layers: m_skyLayerRecords);
    // Whether the producer records anything this frame: a candidate, a publication, or a forced reprojection.
    internal bool SkyEnvironmentOwes => ((m_skyEnvironment.Work != SdfSkyEnvironmentWork.None) || m_skyEnvironment.Forced);
    // Whether this frame's recording publishes into the map the views read, which their lighting signature reads
    // (SkyEnvironmentTerm): a candidate alone moves nothing a view reads.
    internal bool SkyEnvironmentPublishes => ((m_skyEnvironment.Work & SdfSkyEnvironmentWork.Publish) != 0);
    // What the producer records this frame, as the latest observation decided (ObserveSources).
    internal SdfSkyEnvironmentWork SkyEnvironmentWork => m_skyEnvironment.Work;
    internal bool SkyEnvironmentCanRecord => m_skyEnvironment.CanRecord;
    internal UInt128 SkyEnvironmentScreens => m_skyEnvironment.Screens;

    private void PrepareSkyEnvironment(bool physical) => m_skyEnvironment.Prepare(physical: physical);

    // The signature of one of the producer's sky passes: the candidate passes' moves with each candidate submitted and owed,
    // the publication's with each publication submitted and owed (and the binding, BindingSignature), so a candidate that
    // is skipped never makes the publication, or any view reading its buffers, record again.
    internal ulong? SkyEnvironmentSignature(SdfWorldResidency residency, int view, RenderGraphExternalReads? reads, in DeliveryLatch latch, bool publication) {
        var known = m_skyEnvironment.ObserveSources(latch: in latch, reads: reads, residency: residency, view: view);

        if (!known) { return null; }
        return (publication
            ? BindingSignature(bound: m_skyEnvironmentBound, signature: m_skyEnvironment.Publication.Signature(owes: (SkyEnvironmentPublishes || m_skyEnvironment.Forced)))
            : m_skyEnvironment.CandidateSignature);
    }
    // The ticket the candidate recorded this frame carries, which its coefficients' copy is read against.
    internal long SkyCandidateTicket => m_skyEnvironment.NextTicket;
    // The ticket of the candidate a publication recorded this frame copies.
    internal long SkyPublishedTicket => m_skyEnvironment.PublishedTicket;
    internal void SubmitSkyCandidate(long ticket) => m_skyEnvironment.CandidateSubmitted(ticket: ticket);
    internal long SubmitSkyEnvironment(long ticket) => m_skyEnvironment.Publish(ticket: ticket);
    internal void DropSkyCandidate(long ticket) => m_skyEnvironment.Drop(ticket: ticket);

    // The bytes one copy of a candidate's coefficients back to the host reads: nine records of four floats.
    internal static ulong SkyCandidateBytes => SdfSkyEnvironment.CoefficientBytes;

    // What a copy of a candidate's coefficients is read against: the tables it lands in and the candidate's ticket.
    internal readonly record struct SkyCandidateReading(SdfWorldTables Tables, long Ticket);

    // Decides on a candidate from a completed copy of its coefficients (SdfSkyEnvironmentRefresh.Decide). On the frame
    // thread.
    internal void DecideSkyCandidate(ReadOnlySpan<byte> bytes, long ticket) => m_skyEnvironment.Decide(bytes: bytes, ticket: ticket);
    // Records the projection this frame's recording draws, which a view recorded after it reads (EnvironmentPublication),
    // and returns the sequence its submission will carry.
    internal long RecordSkyEnvironment(long frame) => m_skyEnvironment.Publication.Record(frame: frame, tainted: m_skyEnvironment.Tainted);
    // The label of the sources the projection being recorded reads, which its submission carries (Publish) and so does the
    // copy of its map back to the host (ReadSkyEnvironment).
    internal DeliveryLabel SkyEnvironmentLabel => m_skyEnvironment.Label;
    // The projection a view of package frame `frame` samples.
    internal SdfEnvironmentSubmission? SkyEnvironmentFor(long frame) => m_skyEnvironment.Publication.Current(frame: frame);
    internal void CompleteSkyEnvironment(long sequence) => m_skyEnvironment.Publication.Complete(sequence: sequence);
    /// <summary>Makes each lighting source whose submission holds unfilled external content (the sky environment's
    /// projection, the screen emission's reduction) derive itself again on its next recording, from whatever its sources
    /// are then, the capture gate's fills while a capture is armed. The tainted submission stands, and stays reported as
    /// tainted, until a new one replaces it.</summary>
    /// <returns>Whether either source was tainted.</returns>
    public bool ProjectTaintedSourcesAgain() {
        var sky = (m_skyEnvironment.Publication.Submitted is { Tainted: true });
        var screens = (m_screenEmission.Publication.Submitted is { Tainted: true });

        m_skyEnvironment.Forced |= sky;
        m_screenEmission.Forced |= screens;

        return (sky || screens);
    }
    internal void WithdrawSkyEnvironment(long sequence) => m_skyEnvironment.Withdraw(sequence: sequence);

    // The map the irradiance volume lights its probes' open rays by comes from the device's projection, copied back to the
    // host as it completes (SdfSkyEnvironmentRecorder), never rendered again on the host.
    //
    // Invariant: the volume reads only a map copied from a projection the tables have not forgotten, whose sources' label
    // the latest settle's latch allows, and it reads the sky as owed while that map is not the latest submitted projection
    // or a projection is owed. SkyReading is the one door the volume reads the sky through. ReadSkyEnvironment holds a copy
    // only when its sequence lies past m_skyReadingFloor, which rises with every copy held and every forgetting of the
    // publication (ForgetSkyReading, from SkyEnvironmentPass.Forget: a refused label, an unproven submission, the tables'
    // disposal), so a copy of a forgotten submission still in flight, or one landing after a newer one, is never held; the
    // settle drops a held map whose label the latch refuses (SettleLightingPublications).
    private SdfSkyReading? m_skyReading;
    // The submission sequence at or below which no copy is held.
    private long m_skyReadingFloor;
    // The live environment recorders that copy the map back (SdfSkyEnvironmentRecorder): with none, no map ever arrives.
    private int m_skyReadbacks;
    // The decoded map a copy is read into before its reading is made; the frame thread's alone.
    private readonly Vector3[] m_skyReadingMap = new Vector3[SdfSkyEnvironment.Texels];

    // What a copy of the map is read against: the tables it lands in, the label of the projection it copied and the
    // sequence that projection's submission carries.
    internal readonly record struct SkyMapReading(SdfWorldTables Tables, DeliveryLabel Label, long Sequence);

    // The bytes one copy of the map back to the host reads: the plane the lighting sees.
    internal static ulong SkyReadingBytes => (ulong)(SdfSkyEnvironment.Texels * SdfSkyEnvironment.TexelBytes);

    internal void AttachSkyReadback() => Interlocked.Increment(location: ref m_skyReadbacks);
    internal void DetachSkyReadback() => Interlocked.Decrement(location: ref m_skyReadbacks);

    // Reads a completed copy of a projection's map, its first plane (the layers the lighting sees, panels included), into
    // the reading the volume lights by. On the frame thread.
    internal void ReadSkyEnvironment(ReadOnlySpan<byte> bytes, DeliveryLabel label, long sequence) {
        if (sequence <= m_skyReadingFloor || !label.Allows(DeliveryLatch.Capture())) { return; }
        m_skyReadingFloor = sequence;
        SdfSkyEnvironment.Unpack(map: m_skyReadingMap, plane: bytes);
        m_skyReading = SdfSkyReading.FromMap(label: label, map: m_skyReadingMap, publication: new ReferenceRevision(Owner: this, Revision: sequence));
    }
    // Forgets the map held and every copy of a submission up to `through` still in flight.
    private void ForgetSkyReading(long through) {
        m_skyReading = null;
        m_skyReadingFloor = Math.Max(val1: m_skyReadingFloor, val2: through);
    }
    /// <summary>Returns the sky the irradiance volume lights its open rays by: the latest map copied back from the
    /// residency's environment producer that the tables still stand behind, and whether a newer one is owed. A map is owed
    /// while an environment recorder copies maps back and the map held is not the latest submitted publication's (none is
    /// held, a submission is in flight, a publication is owed for the sky the latest pack holds, or a candidate's render or
    /// decision that may publish one is outstanding). With no recorder, no
    /// map arrives, and none is owed: the views then bind the neutral environment too. On the frame thread, after the
    /// frame's settle.</summary>
    /// <param name="owed">Receives whether a newer map is owed.</param>
    /// <returns>The reading, or <see langword="null"/> while none is held.</returns>
    public SdfSkyReading? SkyReading(out bool owed) {
        var latch = SettledLatch;
        var reading = m_skyReading;

        if ((reading is not null) && latch.IsLatched && !reading.Label.Allows(latch: in latch)) { reading = null; }
        owed = (m_skyEnvironment.Demand && (Volatile.Read(location: ref m_skyReadbacks) > 0) &&
            ((reading is null) || SkyEnvironmentOwes || m_skyEnvironment.Awaiting || (m_skyEnvironment.Publication.Submitted?.Sequence != reading.Publication.Revision)));
        return reading;
    }

    // Whether each shared lighting publication binds its own buffer (a submission stood that the latest settle's latch
    // allowed) or the neutral one, as the World set was last written.
    private bool m_screenEmissionBound;
    private bool m_skyEnvironmentBound;

    // The latch the latest settle checked the frame's lighting against, which the frame's pack reads for what it keeps
    // across frames (SdfMeshIrradiance.Stage).
    internal DeliveryLatch SettledLatch { get; private set; }

    // Settles the shared lighting publications against the frame's latch, once a frame on the frame thread before any view
    // records (SdfWorldResidency.BeginPack). A submission whose sources' label the latch refuses (a screen it reduced was
    // withdrawn from the viewer) is forgotten, with the screen means read back from it, so the next recording reduces
    // again from the sources as they are now; until a submission stands, every view binds the neutral buffer.
    //
    // Invariant: no view binds a screen emission, sky environment map or coefficient table reduced from a source whose span
    // has ended. LightingBuffer is the one binder of those buffers into the World set, and it binds a publication's buffer
    // only while this settle found a submission the latch allows.
    //
    // The openings' means are checked by their own label too: a copy read back lags the reduction it copied, so the means
    // can come from an earlier reduction than the one that stands. The irradiance volume lights from the means
    // (OpeningLightsLabel) and settles its own light against the latch this settle saw (SettledLatch).
    internal void SettleLightingPublications(in DeliveryLatch latch) {
        SettledLatch = latch;
        if ((m_screenEmission.Publication.Submitted is not null) && !m_screenEmission.Publication.Allows(latch: in latch)) {
            m_screenEmission.Forget();
            ForgetScreenMeans();
        }
        if (!m_screenMeansLabel.Allows(latch: in latch)) { ForgetScreenMeans(); }
        if ((m_skyEnvironment.Publication.Submitted is not null) && !m_skyEnvironment.Publication.Allows(latch: in latch)) {
            m_skyEnvironment.Forget();
        }
        if ((m_skyReading is { } reading) && !reading.Label.Allows(latch: in latch)) { m_skyReading = null; }

        var screen = (m_screenEmission.Publication.Submitted is not null);
        var sky = (m_skyEnvironment.Publication.Submitted is not null);

        if ((screen != m_screenEmissionBound) || (sky != m_skyEnvironmentBound)) {
            m_screenEmissionBound = screen;
            m_skyEnvironmentBound = sky;
            m_bindingRevision++;
        }
    }
    // The one binder of a shared lighting publication's buffer into a view's World set: the buffer while its publication
    // stands, else the neutral buffer, zeros sized for the largest of them, which shading reads as no light.
    private IGpuBuffer LightingBuffer(IGpuBuffer published, bool bound) => (bound ? published : m_neutralLighting);
    /// <summary>Describes, for <c>world.residency</c>, which buffer each shared lighting publication binds into the
    /// views' World set as the latest settle wrote it (<c>published</c> or <c>neutral</c>, the zeros a withdrawn or
    /// not-yet-submitted reduction leaves), the generation the published buffer holds (its latest submission's sequence,
    /// <c>none</c> while none stands), that submission's label (<see cref="DeliveryLabel.ToString"/>) and whether the
    /// settle's latch allows it, then the generation of the sky map the irradiance volume reads (<c>sky-reading</c>, the
    /// submission its copy back to the host came from, <c>none</c> while none is held) and whether a newer one is owed.</summary>
    /// <returns>One line, beginning <c>lighting-bind</c>.</returns>
    public string DescribeLightingBind() {
        var latch = SettledLatch;
        var reading = SkyReading(owed: out var owed);
        var read = ((reading is null) ? "none" : reading.Publication.Revision.ToString(provider: System.Globalization.CultureInfo.InvariantCulture));

        return $"lighting-bind {Part(name: "screen-emission", bound: m_screenEmissionBound, publication: m_screenEmission.Publication, latch: in latch)} {Part(name: "sky-environment", bound: m_skyEnvironmentBound, publication: m_skyEnvironment.Publication, latch: in latch)} sky-reading={read} sky-reading-owed={(owed ? "yes" : "no")}";

        static string Part(string name, bool bound, EnvironmentPublication publication, in DeliveryLatch latch) => ((publication.Submitted is { } submitted)
            ? string.Create(provider: System.Globalization.CultureInfo.InvariantCulture,
                handler: $"{name}={(bound ? "published" : "neutral")} generation={submitted.Sequence} label={publication.Label} allowed={(publication.Allows(latch: in latch) ? "yes" : "no")}")
            : $"{name}={(bound ? "published" : "neutral")} generation=none");
    }
    // A lighting pass's signature with whether its buffer is bound folded in. A submission is first bound by the settle of
    // the frame after it (the World set changes only as a frame packs, never under a submitted upload), so the pass records
    // once more that frame and the views that read it record again against the bound buffer rather than stand on neutral.
    private static ulong BindingSignature(ulong signature, bool bound) => (bound ? signature : (signature ^ (1UL << 63)));

    // What one of the environment producer's passes binds its map and coefficient members to: the candidate pass writes
    // the candidate map; the reduction reads it and writes the candidate's coefficients; the publication reads it and
    // writes the map and coefficients the views read (sdf-sky-environment-reduce.hlsli). A member a pass's kernel does not
    // read is bound to one of the pass's own buffers.
    internal enum SkyEnvironmentRole : byte { Candidate, Reduce, Publish, Screens }

    // A graph slot rewrites only after its own fence retires. These source regions were copied by this frame's upload.
    internal void BindSkyEnvironment(nint set, IGpuBindings bindings, SkyEnvironmentRole role) {
        var layout = SdfWorldInterfaces.EnvironmentParameters.Layout;
        var (read, written, coefficients) = role switch {
            SkyEnvironmentRole.Candidate => (m_skyEnvironment.Candidate, m_skyEnvironment.Candidate, m_skyEnvironment.CandidateCoefficients),
            SkyEnvironmentRole.Reduce => (m_skyEnvironment.Candidate, m_skyEnvironment.Candidate, m_skyEnvironment.CandidateCoefficients),
            SkyEnvironmentRole.Publish => (m_skyEnvironment.Candidate, m_skyEnvironment.Map, m_skyEnvironment.Coefficients),
            _ => (m_skyEnvironment.Map, m_skyEnvironment.Map, m_skyEnvironment.Coefficients),
        };

        WriteInterfaceBuffer(set: set, layout: layout, member: SdfKernelInterfaces.Sky, buffer: m_skyRegion.Buffer(slot: CurrentSlot), bindings: bindings);
        WriteInterfaceBuffer(set: set, layout: layout, member: SdfKernelInterfaces.SkyLayers, buffer: m_skyLayerRegion.Buffer(slot: CurrentSlot), bindings: bindings);
        WriteInterfaceBuffer(set: set, layout: layout, member: SdfWorldPackage.ScreenMappings, buffer: m_screenMappingRegion.Buffer(slot: CurrentSlot), bindings: bindings);
        WriteInterfaceBuffer(set: set, layout: layout, member: SdfKernelInterfaces.SkyEnvironment, buffer: read, bindings: bindings);
        WriteInterfaceBuffer(set: set, layout: layout, member: SdfKernelInterfaces.SkyEnvironmentWritten, buffer: written, bindings: bindings);
        WriteInterfaceBuffer(set: set, layout: layout, member: SdfKernelInterfaces.SkyCoefficientsWritten, buffer: coefficients, bindings: bindings);
        WriteInterfaceBuffer(set: set, layout: layout, member: SdfKernelInterfaces.ScreenEmissionWritten, buffer: ScreenEmission, bindings: bindings);
        // An emitter face's reduction reads its material and paints as the views pass does (sdf-screen-emission.comp.hlsl).
        WriteInterfaceBuffer(set: set, layout: layout, member: SdfWorldPackage.ProgramWords, buffer: m_programRegion.Buffer(slot: CurrentSlot), bindings: bindings);
        WriteInterfaceBuffer(set: set, layout: layout, member: SdfWorldPackage.DynamicTransforms, buffer: m_dynamicTransformRegion.Buffer(slot: CurrentSlot), bindings: bindings);
        WriteInterfaceBuffer(set: set, layout: layout, member: SdfWorldPackage.SampledValues, buffer: m_dummyBuffer, bindings: bindings);
        WriteInterfaceBuffer(set: set, layout: layout, member: SdfWorldPackage.ScreenSurfaces, buffer: m_screenSurfaceRegion.Buffer(slot: CurrentSlot), bindings: bindings);
        WriteInterfaceBuffer(set: set, layout: layout, member: SdfWorldPackage.DecalCells, buffer: m_decalRegion.Buffer(slot: CurrentSlot), bindings: bindings);
        bindings.WriteSampledImage(arrayElement: 0, binding: SdfKernelInterfaces.BindingOf(layout: layout, member: SdfWorldPackage.GlyphAtlas), descriptorSetHandle: set,
            imageViewHandle: ((m_glyphAtlasView != 0) ? m_glyphAtlasView : m_sampledFiller.ImageViewHandle));
        var binding = SdfKernelInterfaces.BindingOf(layout: layout, member: SdfWorldPackage.Samplers);

        for (var index = 0; (index < m_samplers.Length); index++) {
            bindings.WriteSampler(arrayElement: ((uint)index), binding: binding, descriptorSetHandle: set, samplerHandle: m_samplers[index]);
        }
    }

    private sealed class SkyEnvironmentPass : IDisposable {
        private readonly SdfWorldTables m_tables;

        private readonly SdfSkyEnvironmentRefresh m_refresh = new();
        private readonly ScreenSourceWatch m_watch;

        private bool m_physical;

        // The decoded coefficients a candidate's copy is read into before its decision; the frame thread's alone.
        private readonly Vector3[] m_candidateCoefficients = new Vector3[SdfSkyEnvironment.CoefficientCount];

        public SkyEnvironmentPass(SdfWorldTables tables, GpuDeviceServices gpu, GpuCreationScope scope) {
            m_tables = tables;
            m_watch = new ScreenSourceWatch(tables: tables);
            Publication = new EnvironmentPublication(owner: tables);
            Map = scope.Own(created: new GpuLentBuffer(buffer: gpu.BufferFactory.CreateDeviceLocal(name: NameOf(part: "sky-environment", detail: "map"),
                sizeBytes: SdfSkyEnvironment.MapBytes, usage: GpuBufferUsage.Storage)));
            Coefficients = scope.Own(created: new GpuLentBuffer(buffer: gpu.BufferFactory.CreateDeviceLocal(name: NameOf(part: "sky-environment", detail: "coefficients"),
                sizeBytes: SdfSkyEnvironment.CoefficientBytes, usage: GpuBufferUsage.Storage)));
            Candidate = scope.Own(created: new GpuLentBuffer(buffer: gpu.BufferFactory.CreateDeviceLocal(name: NameOf(part: "sky-environment", detail: "candidate"),
                sizeBytes: SdfSkyEnvironment.MapBytes, usage: GpuBufferUsage.Storage)));
            CandidateCoefficients = scope.Own(created: new GpuLentBuffer(buffer: gpu.BufferFactory.CreateDeviceLocal(name: NameOf(part: "sky-environment", detail: "candidate-coefficients"),
                sizeBytes: SdfSkyEnvironment.CoefficientBytes, usage: GpuBufferUsage.Storage)));
        }

        public GpuLentBuffer Coefficients { get; }
        public GpuLentBuffer Map { get; }
        public GpuLentBuffer Candidate { get; }
        public GpuLentBuffer CandidateCoefficients { get; }
        // The candidate renders submitted, whose count the candidate passes' signature reads.
        public long Candidates { get; private set; }
        // The candidate passes' signature: the candidates submitted, and one more while a candidate is owed this frame.
        public ulong CandidateSignature => unchecked((ulong)(Candidates + (((Work & SdfSkyEnvironmentWork.Candidate) != 0) ? 1 : 0)));
        public long NextTicket => m_refresh.NextTicket;
        public long PublishedTicket => m_refresh.PublishedTicketOf(direct: ((Work & SdfSkyEnvironmentWork.Candidate) != 0));
        // Whether a newer publication may come from a candidate whose render or decision is outstanding.
        public bool Awaiting => m_refresh.Awaiting;

        // The screens a lit panorama layer reads, a bit a screen.
        public UInt128 Screens => m_watch.Screens;

        public EnvironmentPublication Publication { get; }
        // Whether the latest observation read a source with unfilled external content.
        public bool Tainted => m_watch.Tainted;
        // The union of the labels of the sources the latest observation read.
        public DeliveryLabel Label => m_watch.Label;
        public bool Demand { get; private set; }
        // What the producer records this frame, as the latest decision (Prepare, ObserveSources) found it.
        public SdfSkyEnvironmentWork Work { get; private set; }
        // Whether an observation found a panorama's image changed, or unknown, since the latest submission: the pack's
        // decision (Prepare) sees no image, so it carries this until a publication is submitted, and the irradiance volume
        // reading the sky between the pack and the next observation finds the publication still owed (SkyReading).
        private bool m_imageOwed;

        public bool CanRecord { get; private set; } = true;
        // Whether the next observation publishes again whatever its sources' publications say: a tainted publication a
        // capture discards (ProjectTaintedSourcesAgain), whose filled replacements may carry no known publication.
        public bool Forced { get; set; }

        public void Prepare(bool physical) {
            var sky = m_tables.m_skyRecord[0];

            m_physical = physical;
            Demand = SdfSkyEnvironmentRefresh.Demands(block: in sky, physical: physical);
            m_refresh.Advance();
            Work = m_refresh.Owes(block: sky, layers: m_tables.m_skyLayerRecords, physical: physical, imageChanged: m_imageOwed);

            var work = SdfResidencyWork.ProcessWork;

            // A pack's decision is the one that counts; an observation repeats it for the same packed sky.
            if (Demand) { work.Count(kind: SdfResidencyWork.SkyDecisions); }
            if (m_refresh.Held) { work.Count(kind: SdfResidencyWork.SkyHeld); }
        }
        public bool ObserveSources(SdfWorldResidency residency, int view, RenderGraphExternalReads? reads, in DeliveryLatch latch) {
            m_watch.Clear();
            CanRecord = true;
            var known = true;
            var layers = m_tables.m_skyLayerRecords;
            var count = Math.Min(val1: ((int)m_tables.m_skyRecord[0].LayerCount), val2: layers.Length);

            for (var index = 0; (index < count); index++) {
                ref var layer = ref layers[index];

                if ((layer.Kind != SdfSkyLayerKind.Panorama) || (layer.Opacity <= 0f) || !SdfSkyEnvironment.IsLit(layer: layer)) { continue; }
                var slot = m_tables.SlotOfScreen(screen: SdfSky.PayloadOf<SdfSkyPanorama>(layer: ref layer).Screen);

                if (slot >= 0) { m_watch.Read(screen: slot); }
            }
            foreach (var slot in BitWords.Members(mask: Screens)) {
                var screen = m_tables.m_screenOfSlot[slot];

                // A residency projects one canonical panorama, independent of the consuming camera's fit.
                if ((residency.ScreenSources is { } sources) && sources.Screens.Contains(value: screen) &&
                    (residency.ScreenRead(reads: reads, screen: screen, view: view) is var read and >= 0) && (reads is not null)) {
                    var input = reads[read];

                    if (input.TryRead(latch: in latch, read: out var resolved) && (resolved.ImageViewHandle != 0)) {
                        m_watch.Observe(label: input.Label, publication: resolved.Publication, screen: slot, tainted: input.Label.External);
                        if (!resolved.Publication.IsPublished()) { known = false; }
                    } else {
                        m_watch.Observe(label: DeliveryLabel.ForSource(source: DeliveryPublicSource.Host), publication: default, screen: slot, tainted: false);
                    }
                }
            }
            CanRecord &= (known || Forced);
            m_imageOwed |= ((m_watch.ChangedScreens() != UInt128.Zero) || !known);
            Work = m_refresh.Owes(block: m_tables.m_skyRecord[0], layers: layers, physical: m_physical, imageChanged: (m_imageOwed || Forced));
            return known;
        }
        public void CandidateSubmitted(long ticket) {
            m_refresh.CandidateSubmitted(ticket: ticket);
            Candidates++;
            SdfResidencyWork.ProcessWork.Count(kind: SdfResidencyWork.SkyCandidates);
            Work &= ~SdfSkyEnvironmentWork.Candidate;
        }
        public long Publish(long ticket) {
            var owed = (((Work & SdfSkyEnvironmentWork.Publish) != 0) || Forced);

            m_refresh.PublishSubmitted(ticket: ticket);
            m_watch.Commit();
            Work &= ~SdfSkyEnvironmentWork.Publish;
            Forced = false;
            m_imageOwed = false;
            SdfResidencyWork.ProcessWork.Count(kind: SdfResidencyWork.SkyPublished);
            return Publication.Publish(label: m_watch.Label, owed: owed, tainted: m_watch.Tainted);
        }
        // Decides on a candidate from a completed copy of its coefficients, each four little-endian floats, the three
        // channels and a zero (sdf-sky-environment-reduce.hlsli). A decision to publish owes the publication from the next
        // observation on.
        public void Decide(ReadOnlySpan<byte> bytes, long ticket) {
            for (var index = 0; (index < m_candidateCoefficients.Length); index++) {
                var record = bytes.Slice(start: (index * 16), length: 12);

                m_candidateCoefficients[index] = new Vector3(x: BinaryPrimitives.ReadSingleLittleEndian(source: record),
                    y: BinaryPrimitives.ReadSingleLittleEndian(source: record[4..]), z: BinaryPrimitives.ReadSingleLittleEndian(source: record[8..]));
            }
            m_refresh.Decide(coefficients: m_candidateCoefficients, ticket: ticket);
            if (m_refresh.Skipped) { SdfResidencyWork.ProcessWork.Count(kind: SdfResidencyWork.SkySkipped); }
        }
        public void Drop(long ticket) => m_refresh.Drop(ticket: ticket);
        // An unproven submission must be published again by the next recorder.
        public void Withdraw(long sequence) {
            if (Publication.Unproven(sequence: sequence)) { Forget(); }
        }
        // Forgets every submission made so far, and the map read back from any of them (ForgetSkyReading). The refresh keeps
        // its candidate sky, derived from the packed sky alone, and owes it rendered and published in one frame.
        public void Forget() {
            m_refresh.Forget();
            if (Demand) { Work = (SdfSkyEnvironmentWork.Candidate | SdfSkyEnvironmentWork.Publish); }
            m_tables.ForgetSkyReading(through: Publication.Renders);
            Publication.Forget();
        }
        public void Dispose() { Forget(); Coefficients.Dispose(); Map.Dispose(); CandidateCoefficients.Dispose(); Candidate.Dispose(); }
    }

    // One lighting source's submissions: the latest submitted, and the latest its render node proved complete while it was
    // still the latest submitted, since a newer submission owns the source's buffers.
    //
    // A recording that draws the source records what its submission will carry (Record) before its node commits, so a
    // view of the same frame reads the classification of the buffer it samples (Current). That holds because the source's
    // recorder and every view of its residency share one recording domain, which the runtime records on one thread in
    // schedule order, the source first, and a view the source's frame does not commit with is abandoned with it
    // (RenderGraphRuntime.Reservations.cs). A recorded classification belongs to its package frame only.
    //
    // A submission carries the union of the labels of the sources it was reduced from (Label). Every view of the
    // residency binds the buffer through the tables' one binder (LightingBuffer), which binds the neutral buffer whenever
    // no submission stands; SettleLightingPublications forgets a submission whose label the frame's latch refuses, so a
    // reduction of a withdrawn screen lights nothing from the next frame on, until one reduced from current sources has
    // been submitted.
    private sealed class EnvironmentPublication(object owner) {
        private SdfEnvironmentSubmission? m_recorded;
        private long m_recordedFrame = -1;

        public SdfEnvironmentSubmission? Submitted { get; private set; }
        // The label of the latest submission's sources; unclassified while none stands.
        public DeliveryLabel Label { get; private set; }
        public ReferenceRevision Completed { get; private set; }
        public long Renders { get; private set; }

        // The submission a view of package frame `frame` samples: the one recorded this frame, else the latest submitted.
        public SdfEnvironmentSubmission? Current(long frame) => ((m_recordedFrame == frame) ? m_recorded : Submitted);
        // Returns the sequence the recorded submission will carry once published.
        public long Record(long frame, bool tainted) {
            m_recorded = new SdfEnvironmentSubmission(Owner: owner, Sequence: (Renders + 1), Tainted: tainted);
            m_recordedFrame = frame;
            return m_recorded.Value.Sequence;
        }
        // The revision of what the source's buffer holds: it moves with a submission recorded while the source owed one, and
        // never with a recording that only drew the same sources again (one the frame's binding asked for, BindingSignature),
        // so a pass whose signature reads it (Signature) stands once its owed submission is made, rather than recording
        // again each frame because the sequence it published moved.
        public long Content { get; private set; }
        // The pass's signature: the content it holds, and the content it will hold once an owed submission is made.
        public ulong Signature(bool owes) => unchecked((ulong)(Content + (owes ? 1 : 0)));
        public long Publish(bool tainted, DeliveryLabel label, bool owed) {
            if (owed) { Content++; }
            Submitted = new SdfEnvironmentSubmission(Owner: owner, Sequence: ++Renders, Tainted: tainted);
            Label = label;
            m_recorded = null;
            m_recordedFrame = -1;
            return Renders;
        }
        public void Complete(long sequence) {
            if (Submitted is { } submitted && (submitted.Sequence == sequence)) { Completed = submitted.Publication; }
        }
        // Whether the sequence is the latest submission and no proof completed it: a recorder released after a device loss
        // leaves it so. A latched complete source remains valid.
        public bool Unproven(long sequence) => ((Submitted is { } submitted) && (submitted.Sequence == sequence) && (submitted.Publication != Completed));
        // Whether a submission stands that the latch allows: one whose sources were all still deliverable to the viewer.
        public bool Allows(in DeliveryLatch latch) => ((Submitted is not null) && Label.Allows(latch: in latch));
        public void Forget() {
            Submitted = null;
            Label = default;
            Completed = default;
            m_recorded = null;
            m_recordedFrame = -1;
        }
    }
}
