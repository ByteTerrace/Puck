using Puck.SdfVm;
using Puck.World.Protocol;

namespace Puck.World.Client;

/// <summary>
/// Names the deliveries each frame a composition dresses was composed from (<see cref="WorldFrameDelivery"/>), for the
/// frame's settings (<see cref="SdfFrameSettings.Delivery"/>): the span of the stream that fed the world it draws, and the
/// ticks from the one its program's content was read at to the one its dress read last.
/// </summary>
/// <remarks>
/// <para>Invariant: a stamp never names a tick later than the earliest delivery the frame's content reads, nor a span
/// other than the one every delivery it reads came in. A program built in the background stays the frames' program after
/// newer deliveries arrive, so the stamp's first tick is the one its emission read at, found by the emission number the
/// composition gives it (<see cref="SdfCompositionFrameSource.ProgramEmission"/>), never the tick of the capture that
/// carries it. A frame whose program's emission was not seen, or whose span moved between that emission and its dress,
/// names no deliveries, and nothing that checks a frame's stamp draws it.</para>
/// <para>What enforces it: the one stamper per composition, called at each capture's start (<see cref="Follow"/>) and
/// from its dress (<see cref="Dress"/>), on the frame thread. Where it stops: content an emitter keeps outside its
/// program (a mesh it reuses by geometry) is the mesh fence's.</para>
/// </remarks>
/// <param name="source">The composition whose frames are stamped.</param>
/// <param name="read">Reads the span of the stream that feeds the world the composition draws and that world's latest
/// delivered tick.</param>
public sealed class WorldFrameStamper(SdfCompositionFrameSource source, Func<(WorldStreamSpan Span, ulong Tick)> read) {
    // The span and tick each emission not yet superseded by the frames' program read its content at, by emission number.
    private readonly Dictionary<long, (WorldStreamSpan Span, ulong Tick)> m_emitted = [];
    private readonly List<long> m_superseded = [];
    // The span and tick read as the latest capture began, and how many emissions the composition had made then.
    private (WorldStreamSpan Span, ulong Tick) m_follow;
    private long m_emissionsAtFollow;
    private bool m_followed;
    private WorldFrameDelivery? m_stamp;
    // The run of rising ticks the stamps are counted on, and the latest tick read on it.
    private WorldFrameTimeline m_timeline = new();
    private ulong m_latest;

    /// <summary>Reads the span and tick of the world the composition draws as a capture begins, before the capture can
    /// emit a program from its content. Call on the frame thread at the start of every capture.</summary>
    public void Follow() {
        NoteEmission();
        m_follow = Read();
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

        var (span, tick) = Read();

        if (!m_emitted.TryGetValue(key: program, value: out var emitted) || !SameSpan(left: span, right: emitted.Span)) {
            return (m_stamp = null);
        }
        if ((m_stamp is { Stands: true } held) && held.Names(first: emitted.Tick, generation: span.Generation, stream: span.Stream)) {
            held.Extend(last: tick);
            return held;
        }

        return (m_stamp = new WorldFrameDelivery(first: emitted.Tick, generation: span.Generation, last: tick, stream: span.Stream, timeline: m_timeline));
    }
    /// <summary>Extends the stamp of a frame whose content a capture answers again unchanged (a refit of held content) to
    /// the tick it is answered at, while the span stands. Call on the frame thread from the refit, only once it has found
    /// that nothing its frames read has moved since the dress that stamped <paramref name="held"/>.</summary>
    /// <param name="held">The held frame's <see cref="SdfFrameSettings.Delivery"/>.</param>
    public void Refit(object? held) {
        if (!ReferenceEquals(objA: held, objB: m_stamp) || (m_stamp is not { } stamp)) { return; }
        var (span, tick) = Read();

        if (span.Holds(generation: stamp.Generation, stream: stamp.Stream)) { stamp.Extend(last: tick); }
    }

    // Reads the world's span and tick. A tick earlier than one read before counts the world's ticks again from an earlier
    // one (a checkpoint restored): the run every stamp so far was counted on ends, with the emissions read on it, so no
    // frame read on it is covered by a proof issued on the new run.
    private (WorldStreamSpan Span, ulong Tick) Read() {
        var now = read();

        if (now.Tick < m_latest) {
            m_timeline.End();
            m_timeline = new WorldFrameTimeline();
            m_emitted.Clear();
            m_stamp = null;
            m_followed = false;
        }
        m_latest = now.Tick;
        return now;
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
