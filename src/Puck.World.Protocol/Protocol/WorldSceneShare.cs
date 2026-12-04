using Puck.Assets;

namespace Puck.World.Protocol;

/// <summary>The deliveries a frame's scene content was composed from: the span of the stream that fed the mirror it was
/// drawn from, and the range of that stream's delivered ticks its content reads, from the tick its program's content was
/// read at to the tick its latest dress or refit read. A frame carries it with its settings
/// (<c>SdfFrameSettings.Delivery</c>), so a viewer that may draw the frame only under a proof about those deliveries
/// checks the frame it actually binds (<see cref="WorldSceneShare.Covers"/>).</summary>
/// <remarks>A stamp is shared by every frame its stamper dresses over one program in one span: <see cref="Last"/> only
/// moves later, which can only narrow what a proof covers, never widen it. Written and read on the frame thread.</remarks>
/// <param name="stream">The identity of the stream that fed the mirror; zero for an authority's own fan-out.</param>
/// <param name="generation">The generation the mirror held throughout: of its stream, or the timeline of an authority's
/// own fan-out (<see cref="WorldStreamStamp.Own"/>).</param>
/// <param name="first">The earliest delivered tick the frame's content reads.</param>
/// <param name="last">The latest delivered tick the frame's content reads.</param>
/// <param name="revision">The image revision the frame's content was read at: the ordinal of the latest record of the
/// span whose content the mirror had applied when the content was read (<c>WorldSessionMirror.Revision</c>), never a
/// later one; zero for a stream that numbers no records (an authority's own fan-out) or before any applied.</param>
public sealed class WorldFrameDelivery(ulong stream, long generation, ulong first, ulong last, long revision = 0L) {
    private ulong m_last = Math.Max(val1: first, val2: last);

    /// <summary>Gets the identity of the stream that fed the mirror the frame was drawn from; zero for an authority's own
    /// fan-out.</summary>
    public ulong Stream { get; } = stream;
    /// <summary>Gets the generation the mirror held while the frame's content was read: of its stream, or, for an
    /// authority's own fan-out, the authority's timeline, one more at each restored checkpoint.</summary>
    public long Generation { get; } = generation;
    /// <summary>Gets the earliest delivered tick the frame's content reads.</summary>
    public ulong First { get; } = first;
    /// <summary>Gets the latest delivered tick the frame's content reads.</summary>
    public ulong Last => m_last;
    /// <summary>Gets the image revision the frame's content was read at: within <see cref="Generation"/> of
    /// <see cref="Stream"/>, the ordinal of the latest record whose content the frame reads, or an earlier one. Ticks
    /// repeat (a paused world's edits deliver again at its tick), and ordinals never do, so this orders the frame against
    /// a proof that became true between two deliveries of one tick (<see cref="WorldSceneShare.After"/>).</summary>
    public long Revision { get; } = revision;
    /// <summary>Gets whether a viewer refused the frame only because its content was read before the first delivery the
    /// viewer's proof covers (<see cref="Lag"/>): its stamper then stamps the same content afresh at the next capture that
    /// reads it at a later tick or revision, while that content is still the program the capture calls for.</summary>
    public bool Lags { get; private set; }

    /// <summary>Returns whether the stamp names a span, so a later frame of the same stamper's program may share
    /// it.</summary>
    /// <param name="stream">The stream's identity.</param>
    /// <param name="generation">The generation.</param>
    /// <returns><see langword="true"/> when both are this stamp's.</returns>
    public bool Names(ulong stream, long generation) => ((Stream == stream) && (Generation == generation));
    /// <summary>Moves <see cref="Last"/> to a later tick a dress or refit of the same content read.</summary>
    /// <param name="last">The tick; an earlier one changes nothing.</param>
    public void Extend(ulong last) {
        if (last > m_last) { m_last = last; }
    }
    /// <summary>Records that a viewer refused the frame only for content read before its proof's range
    /// (<see cref="Lags"/>). It widens nothing: a fresh stamp names a later read, which the viewer checks again.</summary>
    public void Lag() => Lags = true;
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
/// another. A restored checkpoint cuts every stream its authority serves, so a proof never outlives the timeline it was
/// issued on.</param>
/// <param name="Timeline">The timeline of the issuing authority's own fan-out the proof was issued on
/// (<see cref="WorldStreamStamp.Own"/>): a frame drawn from that fan-out (the authority's own replica) is covered only
/// when it was read on the same timeline.</param>
/// <param name="First">The first delivered tick the proof covers.</param>
/// <param name="ContentFirst">The first delivered tick of the unbroken run of content-sharing proofs, within the
/// generation, this one ends.</param>
/// <param name="End">The first delivered tick past the range, or <see langword="null"/> while the proof is the stream's
/// current one.</param>
/// <param name="After">The image revision the range starts after, within <paramref name="Generation"/> of
/// <paramref name="Stream"/>: a frame of that stream is covered only when its content was read at a later revision
/// (<see cref="WorldFrameDelivery.Revision"/>). A proof that became true between two deliveries of one tick names the
/// record it was relayed in, so no image delivered before it, at that tick or any other, passes; zero bounds nothing.</param>
public readonly record struct WorldSceneShare(ContentPin Scene, bool SharesAuthority, bool SharesContent, ulong Stream, long Generation,
    long Timeline, ulong First, ulong ContentFirst, ulong? End, long After = 0L) {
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
    /// <summary>Returns whether a frame was read from the deliveries this proof is about: a frame of the proof's own
    /// stream, or of the issuing authority's own fan-out on the proof's timeline. <see cref="Covers"/> leaves a frame
    /// of another spanned stream to the proof of that stream, so a viewer draws a frame only while one of the proofs it
    /// judges by names it.</summary>
    /// <param name="frame">The stamp of the frame a viewer binds, or <see langword="null"/>, which no proof names.</param>
    /// <returns><see langword="true"/> when the frame's stream and generation are the proof's.</returns>
    public bool Names(WorldFrameDelivery? frame) => ((frame is not null) && ((frame.Stream == Stream)
        ? (frame.Generation == Generation)
        : ((frame.Stream == 0UL) && (frame.Generation == Timeline))));
    // Whether every tick the frame reads lies from a first delivery to the end of the range, read in the proof's
    // generation when the frame is of the proof's own stream and on the proof's timeline when it is of the authority's
    // own fan-out, and, for a frame of the proof's own stream, at a revision past the one the range starts after. A frame
    // of another spanned stream is the proof of that stream's to judge (a shared scene's lead). A frame refused only for
    // content read before the range asks its stamper for a later read (WorldFrameDelivery.Lag).
    private bool Within(ulong first, WorldFrameDelivery? frame) {
        if (frame is null) { return false; }
        var own = (frame.Stream == Stream);
        var span = (own
            ? (frame.Generation == Generation)
            : ((frame.Stream != 0UL) || (frame.Generation == Timeline)));
        var ends = ((End is not { } end) || (frame.Last < end));
        var begun = ((frame.First >= first) && (!own || (After == 0L) || (frame.Revision > After)));

        if (span && ends && !begun) { frame.Lag(); }
        return (span && ends && begun);
    }
}
