using System.Globalization;
using Puck.Hosting;
using Puck.SignedDistance;

namespace Puck.SdfVm;

// Whether the lighting the volume is given moves, read from that lighting each staged frame, never from how the volume's
// own work goes. A frame moves the lighting when its presented clock (SdfFrame.Clock) moved since the frame before and
// what a relight reads of its directionals, as the frame gives them before the capture grid snaps them, or its lit sky map
// changed with it: a clock turned a sun, carried a star or keyed the sky, or the viewer moved against a body a light comes
// from (a sourced light's direction runs from the viewer to the body). The grid is left out because a sun a clock turns
// moves every frame but crosses one of the grid's lines only now and then. A change while the presented clock stands (an
// edit landing in a paused world, a frame staged again) moves nothing. The lighting moves while it moved at two frames no
// further apart than the span its light may trail it by (MotionSpan), the later within that span of now: a running clock
// reads as moving from its second frame and as still a span after it stops, while a single change (an edit, a scrubbed
// clock) is a jump the volume settles at rest. The local lighting (point and spot lights, materials, emitters, openings,
// the exposure's range) is not read here: a change there is a jump (Lighting.Jumps), and a playing opening is held still
// by its grid. Under a moving lighting the volume settles as a steady state (MeasurementPending, ConvergedUnder).
//
// Invariant: MovingLighting reads only what ObserveMotion records, and ObserveMotion runs once for each staged frame's
// lighting, in RefreshLighting before any capture decision returns; nothing of the volume's work state enters either.
// Both run under the gate.
public sealed partial class SdfMeshIrradiance {
    // The latest staged frame's presented clock, the digest of its directionals as given and its packed sky map, and
    // whether any frame has been observed.
    private bool m_motionObserved;
    private PresentedTick m_motionClock;
    private ulong m_motionDirectionals;
    private SdfSkyBlock m_motionSky;
    private readonly SdfSkyLayer[] m_motionSkyLayers = new SdfSkyLayer[SdfSky.MaxLayers];
    // When the lighting last moved and when it moved before that, as timestamps of Time; zero for never.
    private long m_movedAt;
    private long m_movedBefore;

    // Whether the lighting moves: it moved at two frames no further apart than MotionSpan, the later within it of now.
    private bool MovingLighting {
        get {
            if (m_movedBefore == 0L) { return false; }

            var span = MotionSpan;

            return ((Time.GetElapsedTime(startingTimestamp: m_movedBefore, endingTimestamp: m_movedAt) <= span) && (Time.GetElapsedTime(startingTimestamp: m_movedAt) <= span));
        }
    }
    // The span within which a lighting moves again to count as moving: the budget's age target, how far its light may trail
    // it before the volume is behind, and at least the interval a moving lighting's captures are paced at.
    private TimeSpan MotionSpan => TimeSpan.FromSeconds(value: Math.Max(val1: m_budget.Age, val2: LightingInterval.TotalSeconds));

    // Records the lighting a staged frame hands the volume: the digest of its directionals' relit part as the frame gives
    // them (DirectionalsDigest), and its packed sky map where the sky lights the volume.
    private void ObserveMotion(PresentedTick clock, ulong directionals, bool skyLit, in SdfSkyBlock sky, ReadOnlySpan<SdfSkyLayer> layers) {
        var changed = (directionals != m_motionDirectionals);

        if (skyLit) {
            changed |= !SdfSkyEnvironment.SameMap(block: in sky, layers: layers, otherBlock: in m_motionSky, otherLayers: m_motionSkyLayers);
            m_motionSky = sky;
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
        handler: $"lighting-motion={(MovingLighting ? "moving" : "still")} lighting-moved={((m_movedAt == 0L) ? "never" : $"{Time.GetElapsedTime(startingTimestamp: m_movedAt).TotalSeconds:0.##}s")}");
}
