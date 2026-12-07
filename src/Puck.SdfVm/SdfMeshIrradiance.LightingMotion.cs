using System.Globalization;
using Puck.Hosting;
using Puck.SignedDistance;

namespace Puck.SdfVm;

// Whether the lighting the volume is given moves, read from that lighting each staged frame, never from how the volume's
// own work goes. A frame moves the lighting when its presented clock (SdfFrame.Clock) moved since the frame before and
// what a relight reads of its directionals, as the frame gives them before the capture grid snaps them, or its lit sky's
// light changed with it (SdfSkyEnvironment.SameLight, which leaves a cloud layer's wind out): a clock turned a sun,
// carried a star or keyed the sky, or the viewer moved against a body a light comes from (a sourced light's direction
// runs from the viewer to the body). The grid is left out because a sun a clock turns
// moves every frame but crosses one of the grid's lines only now and then. A change while the presented clock stands (an
// edit landing in a paused world, a frame staged again) moves nothing. The lighting moves while it moved at two frames no
// further apart than the span its light may trail it by (MotionSpan), the later within that span of now: a running clock
// reads as moving from its second frame and as still a span after it stops, while a single change (an edit, a scrubbed
// clock) is a jump the volume settles at rest. The local lighting (point and spot lights, materials, emitters, openings,
// the exposure's range) is not read here: a change there is a jump (Lighting.Jumps), and a playing opening is held still
// by its grid. The views move too: a camera that carries the probe windows across cells owes the probes each window takes
// in. While either moves the volume settles as a steady state, its owed work within its bound (ReadinessOf).
//
// Invariant: MovingLighting reads only what ObserveMotion records, and ObserveMotion runs once for each staged frame's
// lighting, in RefreshLighting before any capture decision returns; MovingWindows reads only what NoteWindowsMoved records
// as Stage moves the windows; nothing of the volume's work state enters either. All run under the gate.
public sealed partial class SdfMeshIrradiance {
    // The latest staged frame's presented clock, the digest of its directionals as given and its packed sky map, and
    // whether any frame has been observed.
    private bool m_motionObserved;
    private PresentedTick m_motionClock;
    private ulong m_motionDirectionals;
    private SdfSkyBlock m_motionSky;
    private readonly SdfSkyLayer[] m_motionSkyLayers = new SdfSkyLayer[SdfSky.MaxLayers];
    private SdfSkyReading? m_motionSkyReading;
    // When the lighting last moved and when it moved before that, as timestamps of Time; zero for never.
    private long m_movedAt;
    private long m_movedBefore;

    // When the views last moved the probe windows (a camera carrying a level's window across a cell, or a reader's camera
    // leaving what the layout covers) and when they did before that, as timestamps of Time; zero for never. Stage records
    // them (NoteWindowsMoved) as it moves the windows.
    private long m_windowsMovedAt;
    private long m_windowsMovedBefore;

    // Whether the lighting moves: it moved at two frames no further apart than MotionSpan, the later within it of now.
    private bool MovingLighting => Recurs(before: m_movedBefore, at: m_movedAt);
    // Whether the views move the probe windows, by the same rule: a camera walking or flying keeps them moving, one that
    // stops or only turns leaves them still a span later.
    private bool MovingWindows => Recurs(before: m_windowsMovedBefore, at: m_windowsMovedAt);
    // Whether a motion recurs: it happened at two moments no further apart than MotionSpan, the later within it of now.
    private bool Recurs(long before, long at) {
        if (before == 0L) { return false; }

        var span = MotionSpan;

        return ((Time.GetElapsedTime(startingTimestamp: before, endingTimestamp: at) <= span) && (Time.GetElapsedTime(startingTimestamp: at) <= span));
    }
    // Records that the views moved the windows. Under the gate.
    private void NoteWindowsMoved() {
        m_windowsMovedBefore = m_windowsMovedAt;
        m_windowsMovedAt = Time.GetTimestamp();
    }
    // The span within which a lighting moves again to count as moving: the budget's age target, how far its light may trail
    // it before the volume is behind, and at least the interval a moving lighting's captures are paced at.
    private TimeSpan MotionSpan => TimeSpan.FromSeconds(value: Math.Max(val1: m_budget.Age, val2: LightingInterval.TotalSeconds));

    // Records the lighting a staged frame hands the volume: the digest of its directionals' relit part as the frame gives
    // them (DirectionalsDigest), and, where the sky lights the volume, its packed sky map. The pack never sees a panorama's
    // image, so a sky with a lit panorama is read by the device's reading of its map instead, which moves once for each
    // projection, an edit's included: reading both would count one edit twice, once as packed and once as read back.
    private void ObserveMotion(PresentedTick clock, ulong directionals, bool skyLit, in SdfSkyBlock sky, ReadOnlySpan<SdfSkyLayer> layers, SdfSkyReading? reading) {
        var changed = (directionals != m_motionDirectionals);

        if (skyLit) {
            changed |= (SdfSkyEnvironmentRefresh.HasImages(block: in sky, layers: layers)
                ? !ReferenceEquals(objA: reading, objB: m_motionSkyReading)
                : !SdfSkyEnvironment.SameLight(block: in sky, layers: layers, otherBlock: in m_motionSky, otherLayers: m_motionSkyLayers));
            m_motionSky = sky;
            m_motionSkyReading = reading;
            layers[..Math.Min(val1: (int)sky.LayerCount, val2: layers.Length)].CopyTo(destination: m_motionSkyLayers);
        }
        if (m_motionObserved && changed && (clock != m_motionClock)) {
            m_movedBefore = m_movedAt;
            m_movedAt = Time.GetTimestamp();
        }
        m_motionObserved = true;
        m_motionClock = clock;
        m_motionDirectionals = directionals;
    }
    // The lighting's motion as Describe prints it: moving or still, and how long ago it last moved.
    private string DescribeMotion() => string.Create(provider: CultureInfo.InvariantCulture,
        handler: $"lighting-motion={(MovingLighting ? "moving" : "still")} lighting-moved={((m_movedAt == 0L) ? "never" : $"{Time.GetElapsedTime(startingTimestamp: m_movedAt).TotalSeconds:0.##}s")} windows-motion={(MovingWindows ? "moving" : "still")} windows-moved={((m_windowsMovedAt == 0L) ? "never" : $"{Time.GetElapsedTime(startingTimestamp: m_windowsMovedAt).TotalSeconds:0.##}s")}");
}
