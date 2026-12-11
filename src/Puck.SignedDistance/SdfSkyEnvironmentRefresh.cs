using System.Numerics;
using Puck.Maths;

namespace Puck.SignedDistance;

/// <summary>What a residency's environment producer records in one frame (<see cref="SdfSkyEnvironmentRefresh.Owes"/>).</summary>
[Flags]
public enum SdfSkyEnvironmentWork : byte {
    /// <summary>Nothing: the published map stands.</summary>
    None = 0,
    /// <summary>Render the latest candidate sky into the candidate map and reduce it to the coefficients the host reads back
    /// for its decision (<see cref="SdfSkyEnvironmentRefresh.Decide"/>).</summary>
    Candidate = 1,
    /// <summary>Publish the candidate map: copy it into the map the views read and reduce it into their coefficients. With
    /// <see cref="Candidate"/>, the candidate rendered in the same frame is published without a decision.</summary>
    Publish = 2,
}
/// <summary>Decides what a residency's environment producer records, from the packed sky and the coefficients the device
/// reduced each candidate to. It renders nothing itself: the device renders a candidate map apart from the published one,
/// and its coefficients come back a frame or two later to be compared with the published map's.
/// <para>A candidate is owed when the layers the lighting sees change (<see cref="SdfSkyEnvironment.SameMap"/>); a
/// camera-only edit owes none. A sky that drifts with the same lit layers (a turning day) takes a new candidate at most
/// once every <see cref="DriftFrames"/> frames, and any other change takes one at once. A candidate's coefficients
/// publish it when the largest irradiance difference from the published map's, over every normal and channel
/// (<see cref="SdfSkyEnvironment.IrradianceDifference"/>), reaches one display code of the published sky's brightness;
/// a smaller one is skipped, so skipped changes accumulate against the published map. A first render, a forgotten
/// publication and an image-backed sky (whose source publication and sample mapping are exact refresh inputs) publish the
/// candidate rendered in the same frame without a decision.</para>
/// <para>Invariant: at most one candidate is in flight or awaiting its publication, and the candidate map holds it, so a
/// publication copies the candidate it decided on. <see cref="Owes"/> enforces it: it owes no new candidate while one is
/// in flight (<see cref="Awaiting"/>) or decided and unpublished, and owes the publication before the next candidate.
/// Each candidate carries a ticket (<see cref="NextTicket"/>), so coefficients of a candidate forgotten meanwhile
/// (<see cref="Forget"/>, <see cref="Drop"/>) are never decided on.</para>
/// <para>Single-threaded, on the thread that packs and records the residency.</para></summary>
public sealed class SdfSkyEnvironmentRefresh {
    /// <summary>The frames (<see cref="Advance"/>) a drifting sky's candidate stands before the drift takes a new one: the
    /// lighting a sky gives moves by less than a display code over a few frames of a day's turn, which a candidate would
    /// only find again.</summary>
    public const int DriftFrames = 8;
    private readonly SdfSkyLayer[] m_candidateLayers = new SdfSkyLayer[SdfSky.MaxLayers];
    private readonly Vector3[] m_decided = new Vector3[SdfSkyEnvironment.CoefficientCount];
    private readonly Vector3[] m_published = new Vector3[SdfSkyEnvironment.CoefficientCount];

    // The latest candidate sky, and whether its render is still owed.
    private SdfSkyBlock m_candidateBlock;
    private bool m_hasCandidate;
    private bool m_candidateOwed;
    // The latest submitted candidate's ticket; the ticket whose coefficients are awaited (zero for none); the candidate
    // decided to publish and not yet published (zero for none); and the candidate the published map was copied from.
    private long m_tickets;
    private long m_flight;
    private long m_decidedTicket;
    private long m_publishedTicket;
    // Whether the published map is this refresh's, and whether m_published holds its coefficients (a candidate published
    // without a decision learns them when its own coefficients land).
    private bool m_hasPublished;
    private bool m_publishedKnown;
    private bool m_imageCandidate;
    private bool m_imageChanged;
    private int m_sinceCandidate;

    /// <summary>Gets whether the last <see cref="Owes"/> took a new candidate sky for the device to render.</summary>
    public bool Taken { get; private set; }
    /// <summary>Gets whether the last <see cref="Owes"/> held a drifting sky's standing candidate (<see cref="DriftFrames"/>).</summary>
    public bool Held { get; private set; }
    /// <summary>Gets whether the last <see cref="Decide"/> skipped a candidate within one display code of the published
    /// sky.</summary>
    public bool Skipped { get; private set; }
    /// <summary>Gets whether the last <see cref="Decide"/> decided to publish its candidate.</summary>
    public bool Decided { get; private set; }
    /// <summary>Gets whether a newer published map may come: a candidate's render is owed, its coefficients are in flight,
    /// or a decided candidate awaits its publication.</summary>
    public bool Awaiting => (m_candidateOwed || (m_flight != 0) || (m_decidedTicket != 0));
    /// <summary>Gets the ticket the next submitted candidate carries.</summary>
    public long NextTicket => (m_tickets + 1);
    /// <summary>Gets the ticket of the candidate a publication recorded now copies: the candidate recorded in the same frame
    /// when <paramref name="direct"/>, else the decided one.</summary>
    /// <param name="direct">Whether the frame also renders the candidate it publishes.</param>
    /// <returns>The ticket.</returns>
    public long PublishedTicketOf(bool direct) => (direct ? NextTicket : m_decidedTicket);

    /// <summary>Counts one frame of the candidate's age, once a frame before the frame's first decision.</summary>
    public void Advance() => m_sinceCandidate++;

    /// <summary>Takes a new candidate sky when the lighting-visible layers changed, and returns what the producer records
    /// this frame. Repeated calls for one packed sky return the same work until a submission or a decision moves it.</summary>
    /// <param name="block">The packed sky block.</param>
    /// <param name="layers">The packed layer table.</param>
    /// <param name="physical">Whether a physical lighting consumer needs the map independently of artistic gains.</param>
    /// <param name="imageChanged">Whether an image-backed layer's acquired publication or sample mapping changed.</param>
    /// <returns>The work the producer records.</returns>
    public SdfSkyEnvironmentWork Owes(in SdfSkyBlock block, ReadOnlySpan<SdfSkyLayer> layers, bool physical = false, bool imageChanged = false) {
        Taken = false;
        Held = false;
        if (!Demands(block: in block, physical: physical)) { return SdfSkyEnvironmentWork.None; }
        if (!m_hasCandidate || !SdfSkyEnvironment.SameMap(block: block, layers: layers, otherBlock: m_candidateBlock, otherLayers: m_candidateLayers)) {
            var images = HasImages(block: block, layers: layers);

            // A drift of a sky whose lit layers keep their kinds stands on the latest candidate for its frames; the latest
            // sky is taken once they pass, so no drift is lost, only gathered.
            Held = (m_hasCandidate && !images && !m_imageCandidate && (m_sinceCandidate < DriftFrames) &&
                SdfSkyEnvironment.SameLayerKinds(block: block, layers: layers, otherBlock: m_candidateBlock, otherLayers: m_candidateLayers));
            if (!Held) {
                if (images != m_imageCandidate) { ForgetPublished(); }
                m_imageCandidate = images;
                if (images) {
                    m_imageChanged = true;
                } else {
                    m_candidateOwed = true;
                    Taken = true;
                    m_sinceCandidate = 0;
                }
                m_candidateBlock = block;
                layers.CopyTo(destination: m_candidateLayers);
                m_hasCandidate = true;
            }
        }
        const SdfSkyEnvironmentWork Direct = (SdfSkyEnvironmentWork.Candidate | SdfSkyEnvironmentWork.Publish);

        if (m_imageCandidate) { return ((!m_hasPublished || m_imageChanged || imageChanged) ? Direct : SdfSkyEnvironmentWork.None); }
        if (m_hasPublished && !m_publishedKnown) {
            // A candidate published without a decision: wait for its coefficients, or publish again if they never come.
            return ((m_flight == m_publishedTicket) ? SdfSkyEnvironmentWork.None : Direct);
        }
        if (!m_hasPublished) { return Direct; }
        if (m_decidedTicket != 0) { return SdfSkyEnvironmentWork.Publish; }
        return ((m_candidateOwed && (m_flight == 0)) ? SdfSkyEnvironmentWork.Candidate : SdfSkyEnvironmentWork.None);
    }
    /// <summary>Records that a candidate's render and reduction reached the queue: its coefficients are now awaited.</summary>
    /// <param name="ticket">The ticket it was recorded with (<see cref="NextTicket"/>).</param>
    public void CandidateSubmitted(long ticket) {
        m_tickets = Math.Max(val1: m_tickets, val2: ticket);
        m_flight = ticket;
        m_candidateOwed = false;
    }
    /// <summary>Records that a publication reached the queue: the map the views read is now the candidate's.</summary>
    /// <param name="ticket">The candidate it copied (<see cref="PublishedTicketOf"/>).</param>
    public void PublishSubmitted(long ticket) {
        m_publishedTicket = ticket;
        m_hasPublished = true;
        m_imageChanged = false;
        if ((m_decidedTicket != 0) && (ticket == m_decidedTicket)) {
            m_decided.CopyTo(array: m_published, index: 0);
            m_publishedKnown = true;
        } else {
            m_publishedKnown = false;
        }
        m_decidedTicket = 0;
    }
    /// <summary>Decides on a candidate from the coefficients the device reduced it to: one published without a decision
    /// learns its coefficients; any other is published when its irradiance differs from the published map's by one display
    /// code of the published sky's brightness, and skipped otherwise. Coefficients of a candidate no longer awaited are
    /// ignored.</summary>
    /// <param name="ticket">The candidate's ticket.</param>
    /// <param name="coefficients">Its nine coefficients.</param>
    public void Decide(long ticket, ReadOnlySpan<Vector3> coefficients) {
        Skipped = false;
        Decided = false;
        if ((ticket == 0) || (ticket != m_flight)) { return; }
        m_flight = 0;
        if (m_hasPublished && (ticket == m_publishedTicket)) {
            coefficients.CopyTo(destination: m_published);
            m_publishedKnown = true;
            return;
        }
        if (m_hasPublished && m_publishedKnown && !Crosses(candidate: coefficients, published: m_published)) {
            Skipped = true;
            return;
        }
        coefficients.CopyTo(destination: m_decided);
        m_decidedTicket = ticket;
        Decided = true;
    }
    /// <summary>Drops a candidate whose coefficients will never arrive (a readback discarded or abandoned, a recorder
    /// released): its render is owed again, or, for one published without a decision, the publication.</summary>
    /// <param name="ticket">The candidate's ticket.</param>
    public void Drop(long ticket) {
        if ((ticket == 0) || (ticket != m_flight)) { return; }
        m_flight = 0;
        if (ticket == m_publishedTicket) { m_publishedKnown = false; } else { m_candidateOwed = true; }
    }
    /// <summary>Forgets the published map, so the next decision owes a publication: a kernel reload, or a submission
    /// withdrawn, refused by its latch or left unproven. The candidate sky stands, since it is derived from the packed sky
    /// alone (<see cref="SdfSkyEnvironment.SameMap"/> names every input it reads), and the device renders and publishes it
    /// in one frame; a candidate in flight or decided is forgotten with the map.</summary>
    public void Forget() => ForgetPublished();
    /// <summary>Returns whether a lighting-visible panorama needs actual image samples. Such a map cannot use the CPU
    /// reference's irradiance threshold; its source publication and mapping are exact refresh inputs.</summary>
    /// <param name="block">The packed sky block.</param>
    /// <param name="layers">The packed layer table.</param>
    /// <returns>Whether a panorama contributes to the lighting map.</returns>
    public static bool HasImages(in SdfSkyBlock block, ReadOnlySpan<SdfSkyLayer> layers) =>
        SdfSkyEnvironment.DrawsAny(block: in block, kind: SdfSkyLayerKind.Panorama, layers: layers);
    /// <summary>Returns whether a packed sky reads its environment map at all: an ambient or reflection gain, a fog that
    /// in-scatters the sky, a haze, or a physical lighting consumer.</summary>
    /// <param name="block">The packed sky block.</param>
    /// <param name="physical">Whether a physical lighting consumer needs the map independently of artistic gains.</param>
    /// <returns>Whether the map is read.</returns>
    public static bool Demands(in SdfSkyBlock block, bool physical) =>
        (physical || (block.Ambient > 0f) || (block.Reflection > 0f) || (block.HazeExtinction > 0f) ||
            ((block.FogExtinction > 0f) && ((block.AirFlags & SdfAir.FogColorAuthored) == 0u)));
    /// <summary>Returns whether a candidate's coefficients differ from the published map's by at least one display code of
    /// the published sky's own brightness: the irradiance it gives an upward or downward surface shown as display white,
    /// or the absolute code for a sky dimmer than that unit.</summary>
    /// <param name="candidate">The candidate's nine coefficients.</param>
    /// <param name="published">The published map's nine coefficients.</param>
    /// <returns>Whether the candidate is published.</returns>
    public static bool Crosses(ReadOnlySpan<Vector3> candidate, ReadOnlySpan<Vector3> published) {
        var white = Math.Max(val1: 1d, val2: MathF.Max(x: Brightest(irradiance: SdfSkyEnvironment.Irradiance(coefficients: published, normal: Vector3.UnitY)),
            y: Brightest(irradiance: SdfSkyEnvironment.Irradiance(coefficients: published, normal: -Vector3.UnitY))));

        return (SdfSkyEnvironment.IrradianceDifference(coefficients: candidate, other: published) >= (SdfSkyEnvironment.DisplayCode * white));
    }

    private void ForgetPublished() {
        m_hasPublished = false;
        m_publishedKnown = false;
        m_flight = 0;
        m_decidedTicket = 0;
        m_imageChanged = false;
    }
    private static float Brightest(Vector3 irradiance) => VectorFunctions.MaxComponent(value: irradiance);
}
