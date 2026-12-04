using Puck.SdfVm;
using Puck.World.Protocol;

namespace Puck.World.Client;

/// <summary>
/// Names the deliveries each frame a composition dresses was composed from (<see cref="WorldFrameDelivery"/>), for the
/// frame's settings (<see cref="SdfFrameSettings.Delivery"/>): the span of the stream that fed the world it draws, and the
/// ticks from the one its program's content was read at to the one its dress read last.
/// </summary>
/// <remarks>
/// <para>Invariant: a stamp never names a tick or an image revision later than the earliest delivery the frame's content
/// reads, nor a span other than the one every delivery it reads came in. The revision is the mirror's
/// (<see cref="WorldSessionMirror.Revision"/>), read after the span and before the content, so it never runs ahead of
/// what the content holds. A frame's program is stamped one of two ways:</para>
/// <list type="bullet">
/// <item>While the composition holds the program its content calls for (no build stands, so the program was emitted
/// from the revisions this capture read, <see cref="SdfCompositionFrameSource.Building"/>), the program is what an
/// emission now would compose, so it is stamped as read at this capture's start (<see cref="Follow"/>), in the span read
/// then, provided the span still stands at the dress. That is sound only because every move of the span moves a
/// revision the program is emitted from: a mirror's ingress withdraws it, which composes again
/// (<see cref="WorldSessionMirror"/>), and a client's span moves only with a snapshot that composes again
/// (<see cref="WorldClient.Span"/>). A program emitted before the move therefore is not the program the content calls
/// for after it. So a span that moves and returns to identical content is stamped afresh once its program is
/// recomposed, without waiting for the content to change.</item>
/// <item>While a newer program builds in the background, the frames carry the program held before it, whose content
/// was read at its emission: the stamp's first tick is the one that emission read at, found by the emission number the
/// composition gives it (<see cref="SdfCompositionFrameSource.ProgramEmission"/>), never the tick of the capture that
/// carries it. A frame whose program's emission was not seen, or whose span moved since, names no deliveries.</item>
/// </list>
/// <para>A stamp a viewer refused only because its content was read before the first delivery the viewer's proof covers
/// (<see cref="WorldFrameDelivery.Lags"/>) is stamped afresh at the next capture that reads a later tick or revision
/// while its program is still the one its content calls for. A span's first deliveries can leave the world's tick behind its
/// proof's first tick (a mirror keeps its last tick across a cut until the new span's first snapshot), so this is what
/// bounds how long a legitimately shared view waits.</para>
/// <para>What enforces it: the one stamper per composition, called at each capture's start (<see cref="Follow"/>) and
/// from its dress (<see cref="Dress"/>), on the frame thread. Where it stops: content an emitter keeps outside its
/// program (a mesh it reuses by geometry) is the mesh fence's.</para>
/// </remarks>
/// <param name="source">The composition whose frames are stamped.</param>
/// <param name="read">Reads the span of the stream that feeds the world the composition draws, that world's latest
/// delivered tick and its image revision (zero for a reader whose stream numbers no records), the span first.</param>
public sealed class WorldFrameStamper(SdfCompositionFrameSource source, Func<(WorldStreamSpan Span, ulong Tick, long Revision)> read) {
    // The span, tick and image revision each emission not yet superseded by the frames' program read its content at, by
    // emission number.
    private readonly Dictionary<long, (WorldStreamSpan Span, ulong Tick, long Revision)> m_emitted = [];
    private readonly List<long> m_superseded = [];
    // The span, tick and revision read as the latest capture began, and how many emissions the composition had made then.
    private (WorldStreamSpan Span, ulong Tick, long Revision) m_follow;
    private long m_emissionsAtFollow;
    private bool m_followed;
    private WorldFrameDelivery? m_stamp;
    // The emission of the program m_stamp names.
    private long m_stampProgram;

    /// <summary>Reads the span and tick of the world the composition draws as a capture begins, before the capture can
    /// emit a program from its content. Call on the frame thread at the start of every capture.</summary>
    public void Follow() {
        NoteEmission();
        m_follow = read();
        m_emissionsAtFollow = source.Emissions;
        m_followed = true;
    }
    /// <summary>Returns the stamp of the frame the capture in progress dresses. Call on the frame thread from the dress,
    /// after the composition emitted and adopted what the capture asks of it.</summary>
    /// <returns>The stamp, the same object as the previous frame's while its program and span stand; or
    /// <see langword="null"/> when the frame names no deliveries.</returns>
    public WorldFrameDelivery? Dress() {
        NoteEmission();

        var program = source.ProgramEmission;

        m_superseded.Clear();
        foreach (var emission in m_emitted.Keys) {
            if (emission < program) { m_superseded.Add(item: emission); }
        }
        foreach (var emission in m_superseded) { _ = m_emitted.Remove(key: emission); }

        var (span, tick, _) = read();
        var held = (((m_stamp is { } stamp) && (m_stampProgram == program) && stamp.Names(generation: span.Generation, stream: span.Stream) && !span.Closed) ? stamp : null);

        if (!source.Building) {
            // The program is what this capture's content calls for, read in the span its start read.
            if (!m_followed || !SameSpan(left: span, right: m_follow.Span)) { return (m_stamp = null); }
            if ((held is not null) && !(held.Lags && ((m_follow.Tick > held.First) || (m_follow.Revision > held.Revision)))) {
                held.Extend(last: tick);
                return held;
            }
            return Stamp(first: m_follow.Tick, last: tick, program: program, revision: m_follow.Revision, span: span);
        }
        if (held is not null) {
            held.Extend(last: tick);
            return held;
        }
        if (!m_emitted.TryGetValue(key: program, value: out var emitted) || !SameSpan(left: span, right: emitted.Span)) { return (m_stamp = null); }
        return Stamp(first: emitted.Tick, last: tick, program: program, revision: emitted.Revision, span: span);
    }
    /// <summary>Extends the stamp of a frame whose content a capture answers again unchanged (a refit of held content) to
    /// the tick it is answered at, while the span stands. Call on the frame thread from the refit, only once it has found
    /// that nothing its frames read has moved since the dress that stamped <paramref name="held"/>.</summary>
    /// <param name="held">The held frame's <see cref="SdfFrameSettings.Delivery"/>.</param>
    public void Refit(object? held) {
        if (!ReferenceEquals(objA: held, objB: m_stamp) || (m_stamp is not { } stamp)) { return; }
        var (span, tick, _) = read();

        if (span.Holds(generation: stamp.Generation, stream: stamp.Stream)) { stamp.Extend(last: tick); }
    }

    private WorldFrameDelivery Stamp(long program, WorldStreamSpan span, ulong first, ulong last, long revision) {
        m_stampProgram = program;
        return (m_stamp = new WorldFrameDelivery(first: first, generation: span.Generation, last: last, revision: revision, stream: span.Stream));
    }
    // Records the span and tick an emission the latest capture made read its content at: the capture's own start, which
    // it read no earlier than.
    private void NoteEmission() {
        if (m_followed && (source.Emissions != m_emissionsAtFollow)) {
            m_emitted[source.Emissions] = m_follow;
            m_emissionsAtFollow = source.Emissions;
        }
    }
    // Whether two reads hold one span of one stream, open.
    private static bool SameSpan(WorldStreamSpan left, WorldStreamSpan right) => (!right.Closed && left.Holds(generation: right.Generation, stream: right.Stream));
}
