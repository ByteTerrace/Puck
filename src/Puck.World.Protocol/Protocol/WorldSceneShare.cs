using Puck.Assets;

namespace Puck.World.Protocol;

/// <summary>The deliveries a frame's scene content was composed from: the span of the stream that fed the mirror it was
/// drawn from, and the range of that stream's delivered ticks its content reads, from the tick its program's content was
/// read at to the tick its latest dress or refit read. A frame carries it with its settings
/// (<c>SdfFrameSettings.Delivery</c>), so a viewer that may draw the frame only under a proof about those deliveries
/// checks the frame it actually binds (<see cref="WorldSceneShare.Covers"/>).</summary>
/// <remarks>A stamp is shared by every frame its stamper dresses over one program in one span: <see cref="Last"/> only
/// moves later, which can only narrow what a proof covers, never widen it. Written and read on the frame thread.</remarks>
public sealed class WorldFrameDelivery {
    private readonly WorldFrameTimeline m_timeline;
    private ulong m_last;

    /// <summary>Initializes a new instance of the <see cref="WorldFrameDelivery"/> class.</summary>
    /// <param name="timeline">The timeline the ticks are counted on, which ends when the world's ticks are counted
    /// again from an earlier one.</param>
    /// <param name="stream">The identity of the stream that fed the mirror; zero for an authority's own fan-out.</param>
    /// <param name="generation">The generation the mirror held throughout.</param>
    /// <param name="first">The earliest delivered tick the frame's content reads.</param>
    /// <param name="last">The latest delivered tick the frame's content reads.</param>
    /// <exception cref="ArgumentNullException"><paramref name="timeline"/> is <see langword="null"/>.</exception>
    public WorldFrameDelivery(WorldFrameTimeline timeline, ulong stream, long generation, ulong first, ulong last) {
        ArgumentNullException.ThrowIfNull(argument: timeline);

        m_timeline = timeline;
        Stream = stream;
        Generation = generation;
        First = first;
        m_last = Math.Max(val1: first, val2: last);
    }

    /// <summary>Gets whether the ticks the stamp names still count on the world's timeline: false once the world's
    /// ticks were counted again from an earlier one (a checkpoint restored), after which no proof covers the stamp.</summary>
    public bool Stands => !m_timeline.Ended;

    /// <summary>Gets the identity of the stream that fed the mirror the frame was drawn from; zero for an authority's own
    /// fan-out (<see cref="WorldStreamStamp.Unspanned"/>).</summary>
    public ulong Stream { get; }
    /// <summary>Gets the generation of that stream the mirror held while the frame's content was read.</summary>
    public long Generation { get; }
    /// <summary>Gets the earliest delivered tick the frame's content reads.</summary>
    public ulong First { get; }
    /// <summary>Gets the latest delivered tick the frame's content reads.</summary>
    public ulong Last => m_last;

    /// <summary>Returns whether the stamp names the span it was read in and the content its program was read from, so
    /// a later frame of the same stamper may share it.</summary>
    /// <param name="stream">The stream's identity.</param>
    /// <param name="generation">The generation.</param>
    /// <param name="first">The earliest delivered tick.</param>
    /// <returns><see langword="true"/> when all three are this stamp's.</returns>
    public bool Names(ulong stream, long generation, ulong first) => ((Stream == stream) && (Generation == generation) && (First == first));
    /// <summary>Moves <see cref="Last"/> to a later tick a dress or refit of the same content read.</summary>
    /// <param name="last">The tick; an earlier one changes nothing.</param>
    public void Extend(ulong last) {
        if (last > m_last) { m_last = last; }
    }
}

/// <summary>One run of a world's delivered ticks that only rises, which the stamps of the frames read on it share
/// (<see cref="WorldFrameDelivery.Stands"/>). Its stamper ends it when the world's ticks are counted again from an
/// earlier one, so a frame read on the replaced run is covered by no proof issued on the new one, whose ticks can
/// repeat the replaced run's.</summary>
public sealed class WorldFrameTimeline {
    private volatile bool m_ended;

    /// <summary>Gets whether the run ended.</summary>
    public bool Ended => m_ended;
    /// <summary>Ends the run.</summary>
    public void End() => m_ended = true;
}

/// <summary>The authority's proof about the scene inputs one session's stream is handed, as a value a viewer carries:
/// their content identity, how they stand beside a whole reader of the world, and the range of the authority's
/// deliveries, in one generation of the stream, the proof covers. The authority's <c>WorldSceneProof</c> issues it and a
/// presentation copies it; <see cref="Covers"/> and <see cref="CoversWhole"/> are the one validation every reader of it
/// takes, against the stamp of the frame it binds.</summary>
/// <param name="Scene">The content identity of the scene inputs the stream is handed over the range.</param>
/// <param name="SharesAuthority">Whether the stream is handed what a whole reader is handed.</param>
/// <param name="SharesContent">Whether the stream is handed what a whole reader is handed but, at most, the placements its
/// disclosure varies; implied by <paramref name="SharesAuthority"/>.</param>
/// <param name="Stream">The identity of the stream the proof is about.</param>
/// <param name="Generation">The generation of that stream the proof was issued in; it covers no delivery of
/// another.</param>
/// <param name="First">The first delivered tick the proof covers.</param>
/// <param name="ContentFirst">The first delivered tick of the unbroken run of content-sharing proofs, within the
/// generation, this one ends.</param>
/// <param name="End">The first delivered tick past the range, or <see langword="null"/> while the proof is the stream's
/// current one.</param>
public readonly record struct WorldSceneShare(ContentPin Scene, bool SharesAuthority, bool SharesContent, ulong Stream, long Generation,
    ulong First, ulong ContentFirst, ulong? End) {
    /// <summary>Returns whether a frame composed from <paramref name="frame"/>'s deliveries was handed alike to the stream
    /// the proof is about, as far as the proof's scene identity says: the proof covers every tick the frame reads, and a
    /// frame of the proof's own stream was read in the proof's generation.</summary>
    /// <param name="frame">The stamp of the frame a viewer binds, or <see langword="null"/> for a frame that names none,
    /// which nothing covers.</param>
    /// <returns><see langword="true"/> when the frame may be drawn for the stream as a frame of a scene the proof's
    /// identity names.</returns>
    public bool Covers(WorldFrameDelivery? frame) => Within(first: First, frame: frame);
    /// <summary>Returns whether a frame composed from <paramref name="frame"/>'s deliveries of the world's own replica may
    /// be drawn for the stream as a whole reader's: the proof shares the authority's scene over every tick the frame
    /// reads, or shares its content (a frame the viewer then draws with the placements its disclosure varies from its own
    /// delivery) over the run that covers them.</summary>
    /// <param name="frame">The stamp of the frame a viewer binds, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the frame may be drawn for the stream.</returns>
    public bool CoversWhole(WorldFrameDelivery? frame) => (SharesAuthority
        ? Within(first: First, frame: frame)
        : (SharesContent && Within(first: ContentFirst, frame: frame)));
    // Whether every tick the frame reads lies from a first delivery to the end of the range, in the proof's generation
    // when the frame is of the proof's own stream.
    private bool Within(ulong first, WorldFrameDelivery? frame) => (
        (frame is { Stands: true }) &&
        ((frame.Stream != Stream) || (frame.Generation == Generation)) &&
        (frame.First >= first) &&
        ((End is not { } end) || (frame.Last < end))
    );
}
