using System.Runtime.InteropServices;
using Puck.Abstractions.Collections;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Hosting;
using Puck.Maths;
using Puck.SignedDistance;

namespace Puck.SdfVm;

public sealed partial class SdfWorldTables {
    private readonly ScreenEmissionPass m_screenEmission;
    // Each screen's range: the distance from its face's center past which its light, at the face's peak luminance, gives
    // a white surface facing it less than SdfPhotometry.RangeThreshold of display white at the world's brightest exposure,
    // as a point light's range is sized (SdfPhotometry.RangeOf). Shading eases the light to zero there (sdfLightWindow), so
    // nothing past it receives any. An opening casts no direct light (its light is the irradiance volume's,
    // SdfWorldTables.OpeningLights), so its range is zero. The one value shading and the motion scopes read
    // (EmissionBoxOf): the fourth word of the screen's surface row, which every writer of the row keeps (WriteScreenReach).
    private readonly float[] m_screenReach = new float[MaxScreenSurfaces];

    /// <summary>Gets the one GPU image reduction every direct screen light reads, lent to its graph producer as
    /// <see cref="SkyEnvironmentMap"/> is.</summary>
    public GpuLentBuffer ScreenEmission => m_screenEmission.Buffer;
    /// <summary>Gets the actual submitted screen reduction, independent of sky projection's cadence.</summary>
    public SdfEnvironmentSubmission? SubmittedScreenEmission => m_screenEmission.Publication.Submitted;

    internal bool ScreenEmissionOwes => (m_screenEmission.Owes || m_screenEmission.Forced);
    internal bool ScreenEmissionHasImages => ((m_screenBound | m_screenEmitters) != UInt128.Zero);
    internal UInt128 ScreenEmissionScreens => m_screenEmission.Screens;

    internal ulong? ScreenEmissionSignature(SdfWorldResidency residency, int view, RenderGraphExternalReads? reads, in DeliveryLatch latch) =>
        ((m_screenEmission.Observe(latch: in latch, reads: reads, residency: residency, view: view) is { } signature) ? BindingSignature(bound: m_screenEmissionBound, signature: signature) : null);
    // The label of what the reduction the screens' recorder is recording read into the openings' slots, which the copy of
    // its means back to the host carries (SdfSkyEnvironmentRecorder, ReadScreenMeans).
    internal DeliveryLabel ScreenEmissionOpeningLabel => m_screenEmission.OpeningLabel;
    internal long SubmitScreenEmission() => m_screenEmission.Publish();
    // Records the reduction this frame's recording draws, which a view recorded after it reads (EnvironmentPublication).
    internal void RecordScreenEmission(long frame) => m_screenEmission.Publication.Record(frame: frame, tainted: m_screenEmission.Tainted);
    // The reduction a view of package frame `frame` samples.
    internal SdfEnvironmentSubmission? ScreenEmissionFor(long frame) => m_screenEmission.Publication.Current(frame: frame);
    internal void CompleteScreenEmission(long sequence) => m_screenEmission.Publication.Complete(sequence: sequence);
    internal void WithdrawScreenEmission(long sequence) => m_screenEmission.Withdraw(sequence: sequence);

    // Sizes each screen's range from its face's area, its peak luminance (SetScreenBrightness, WriteEmitterState) as its
    // adaptation shows it at the frame's brightest exposure (SdfPhotometry.AdaptedLuminance, the luminance sdfFaceLight
    // casts at), and that exposure, after the frame's screens are bound and placed. A face that follows the whole of the
    // eye's adaptation casts what its picture shows, so its range is its face's own scale under every exposure.
    private void PackScreenReaches(SdfFrame frame) {
        var gain = frame.Exposure.BrightestGain;
        var surfaces = MemoryMarshal.Cast<byte, float>(span: m_screenSurfaceRegion.Contents);
        var mappings = m_screenMappingRegion.Contents;

        m_screenOpenings = UInt128.Zero;
        foreach (var screen in BitWords.Members(mask: m_screenResident)) {
            var row = (screen * (ScreenSurfaceByteLength / sizeof(float)));
            var area = ((4f * surfaces[(row + 3)]) * surfaces[(row + 7)]);
            var record = (screen * ScreenMappingStride);
            var luminance = MemoryMarshal.Read<float>(source: mappings[((record + ScreenBoundOffset) + (sizeof(float) * 2))..]);
            var adaptation = MemoryMarshal.Read<float>(source: mappings[(record + ScreenDisplayOffset)..]);
            var shown = SdfPhotometry.AdaptedLuminance(adaptation: adaptation, exposure: gain, luminance: luminance);

            var opening = (m_screenFaces[screen] == SdfScreenFace.Opening);

            if (opening) { m_screenOpenings |= BitWords.Bit(index: screen); }
            m_screenReach[screen] = (opening ? 0f : SdfPhotometry.RangeOf(exposure: gain, weight: ((shown * area) / MathF.PI)));
            WriteScreenReach(screen: screen);
        }
    }
    // Writes a screen's range into its surface row, owing only a changed word.
    private void WriteScreenReach(int screen) =>
        _ = m_screenSurfaceRegion.Write(bytes: MemoryMarshal.AsBytes(span: new ReadOnlySpan<float>(reference: in m_screenReach[screen])),
            offset: ((screen * ScreenSurfaceByteLength) + (sizeof(float) * 11)));

    private sealed class ScreenEmissionPass : IDisposable {
        private readonly SdfWorldTables m_tables;
        private readonly ScreenSourceWatch m_watch;

        public ScreenEmissionPass(SdfWorldTables tables, GpuDeviceServices gpu, GpuCreationScope scope) {
            m_tables = tables;
            m_watch = new ScreenSourceWatch(tables: tables);
            Publication = new EnvironmentPublication(owner: this);
            Buffer = scope.Own(created: new GpuLentBuffer(buffer: gpu.BufferFactory.CreateDeviceLocal(name: NameOf(part: "screen-emission"),
                sizeBytes: SdfScreenEmission.Bytes, usage: GpuBufferUsage.Storage)));
        }

        public GpuLentBuffer Buffer { get; }

        // The emitting screens this observation read with a known image, a bit a screen.
        public UInt128 Screens => m_watch.Screens;
        public bool Owes { get; private set; } = true;
        // Whether the next observation reduces again whatever its sources say (SdfWorldTables.ProjectTaintedSourcesAgain).
        public bool Forced { get; set; }

        public EnvironmentPublication Publication { get; }
        // Whether the latest observation read a source with unfilled external content.
        public bool Tainted => m_watch.Tainted;
        // The label of what the latest observation read into the openings' slots.
        public DeliveryLabel OpeningLabel => m_watch.OpeningLabel;

        public ulong? Observe(SdfWorldResidency residency, int view, RenderGraphExternalReads? reads, in DeliveryLatch latch) {
            m_watch.Clear();
            if (residency.ScreenSources is { } sources) {
                foreach (var slot in BitWords.Members(mask: m_tables.m_screenResident)) {
                    var screen = m_tables.m_screenOfSlot[slot];

                    if (!sources.Emits(screen: screen)) { continue; }
                    var index = residency.ScreenRead(reads: reads, screen: screen, view: view);

                    if ((index < 0) || (reads is null)) { continue; }
                    var input = reads[index];

                    // An image with no known publication, such as a portal's level that has not rendered because its glass
                    // is out of view, is missing: it writes a zero record rather than holding every other screen's.
                    if (!input.TryRead(latch: in latch, read: out var resolved) || (resolved.ImageViewHandle == 0) || !resolved.Publication.IsPublished()) { continue; }
                    m_watch.Read(screen: slot);
                    m_watch.Observe(label: input.Label, publication: resolved.Publication, screen: slot, tainted: input.Label.External);
                }
            }
            // An emitter face reduces its material's paints and surface text, which change with the program and the text
            // the host supplies, and with no image publication: its reading is the live program and the decal table's
            // revision, which every surface text write moves.
            if (m_tables.m_screenEmitters != UInt128.Zero) {
                var reading = new ReferenceRevision(Owner: new ByReference<object>(value: (object?)m_tables.m_liveProgram ?? m_tables), Revision: unchecked((long)m_tables.m_decalRevision));

                foreach (var slot in BitWords.Members(mask: m_tables.m_screenEmitters)) {
                    m_watch.Read(screen: slot);
                    m_watch.Observe(label: DeliveryLabel.ForSource(source: DeliveryPublicSource.Host), publication: reading, screen: slot, tainted: false);
                }
            }
            Owes = ((Publication.Submitted is null) || (m_watch.ChangedScreens() != UInt128.Zero) || Forced);
            return Publication.Signature(owes: Owes);
        }
        // Publishes the reduction and judges the screens whose emission it changed against the scopes that shade
        // (NoteEmission): every screen when no earlier reduction stands or the sources are read again whole.
        public long Publish() {
            var screens = (((Publication.Submitted is null) || Forced) ? UInt128.MaxValue : m_watch.ChangedScreens());
            var owed = Owes;

            m_watch.Commit();
            Owes = false;
            Forced = false;
            var sequence = Publication.Publish(label: m_watch.Label, owed: owed, tainted: m_watch.Tainted);

            m_tables.NoteEmission(screens: screens);
            return sequence;
        }
        public void Withdraw(long sequence) {
            if (Publication.Unproven(sequence: sequence)) { Forget(); }
        }
        public void Forget() { Publication.Forget(); Owes = true; }
        public void Dispose() { Forget(); Buffer.Dispose(); }
    }
}
