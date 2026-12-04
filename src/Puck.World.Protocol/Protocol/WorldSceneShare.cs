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
/// later one; zero before any applied.</param>
public sealed class WorldFrameDelivery(ulong stream, long generation, ulong first, ulong last, long revision) {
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
    /// a proof that became true between two deliveries of one tick (<see cref="WorldProofStart"/>).</summary>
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

/// <summary>Where a proof starts to hold, in every stream whose images it judges: the first delivered tick, and the
/// record of each stream from which on the proof covers that stream's images. Ticks repeat (a paused world's edits
/// deliver again at the tick it stands at) and ordinals never do, so the records order an image against the proof where
/// the tick cannot. Only <see cref="WorldSceneShare.Issue"/> makes one, from stream stamps, so no proof starts at a tick
/// alone.</summary>
public readonly record struct WorldProofStart {
    private WorldProofStart(ulong tick, long record, long own) {
        Tick = tick;
        Record = record;
        Own = own;
    }

    /// <summary>Gets the first delivered tick the proof covers.</summary>
    public ulong Tick { get; }
    /// <summary>Gets the ordinal of the record, in the proof's own stream and generation, from which on the proof holds:
    /// a frame of that stream is covered only when its content was read at this revision or a later one.</summary>
    public long Record { get; }
    /// <summary>Gets the ordinal of the record of the issuing authority's own fan-out, on the proof's timeline, from which
    /// on the proof holds: a frame read from that fan-out is covered only at this revision or a later one. Unread for a
    /// proof that names no timeline.</summary>
    public long Own { get; }

    internal static WorldProofStart At(ulong tick, long record, long own) => new(own: own, record: record, tick: tick);
}

/// <summary>The authority's proof about the scene inputs one session's stream is handed, as a value a viewer carries:
/// their content identity, how they stand beside a whole reader of the world, and the range of the authority's
/// deliveries, in one generation of the stream, the proof covers. The authority issues it as it settles a session's
/// delivery (<c>WorldSceneProof</c>), or relays it as a table of what a world's screens observe
/// (<c>WorldRelayedSession.Proof</c>), and a presentation copies it; <see cref="Covers"/> and <see cref="CoversWhole"/>
/// are the one validation every reader of it takes, against the stamp of the frame it binds.</summary>
/// <remarks><para>Invariant: a proof covers only images of a stream it names that applied the record from which it holds
/// in that stream, or a later one, and that read no tick before its first (<see cref="Start"/>). What enforces it: the
/// constructor is private and <see cref="Issue"/>, the one way to make a proof, takes the records as stream stamps, so
/// a proof is never built in ticks alone; <see cref="Within"/> applies the bound of the stream a frame was read from to
/// every frame; and the default value names no stream and covers nothing. Where it stops: a frame of another spanned
/// stream (a shared scene's lead) is ordered by that stream's own proof, and this one judges only its ticks.</para></remarks>
public readonly record struct WorldSceneShare {
    private WorldSceneShare(ContentPin scene, bool sharesAuthority, bool sharesContent, ulong stream, long generation, long? timeline,
        WorldProofStart start, WorldProofStart contentStart) {
        Scene = scene;
        SharesAuthority = sharesAuthority;
        SharesContent = sharesContent;
        Stream = stream;
        Generation = generation;
        Timeline = timeline;
        Start = start;
        ContentStart = contentStart;
    }

    /// <summary>Gets the content identity of the scene inputs the stream is handed over the range.</summary>
    public ContentPin Scene { get; }
    /// <summary>Gets whether the stream is handed what a whole reader is handed.</summary>
    public bool SharesAuthority { get; }
    /// <summary>Gets whether the stream is handed what a whole reader is handed but, at most, the placements its
    /// disclosure varies; implied by <see cref="SharesAuthority"/>.</summary>
    public bool SharesContent { get; }
    /// <summary>Gets the identity of the stream the proof is about.</summary>
    public ulong Stream { get; }
    /// <summary>Gets the generation of that stream the proof was issued in; it covers no delivery of another. A restored
    /// checkpoint cuts every stream its authority serves, so a proof never outlives the timeline it was issued
    /// on.</summary>
    public long Generation { get; }
    /// <summary>Gets the timeline of the issuing authority's own fan-out the proof was issued on
    /// (<see cref="WorldStreamStamp.Own"/>): a frame drawn from that fan-out (the authority's own replica) is covered only
    /// when it was read on the same timeline; <see langword="null"/> for a proof that covers no frame of a fan-out (one
    /// relayed from another process).</summary>
    public long? Timeline { get; }
    /// <summary>Gets where the proof starts to hold, in its stream and its timeline.</summary>
    public WorldProofStart Start { get; }
    /// <summary>Gets where the unbroken run of content-sharing proofs this one ends started, within the generation and
    /// timeline: a whole reader's frame drawn with the placements the stream's disclosure varies is covered from
    /// here.</summary>
    public WorldProofStart ContentStart { get; }
    /// <summary>Gets the first delivered tick past the range, or <see langword="null"/> while the proof is the stream's
    /// current one.</summary>
    public ulong? End { get; private init; }

    /// <summary>Issues a proof, the one way one is made. It holds from <paramref name="from"/>, the record of the stream it
    /// is about that the stream had been handed when the proof became true, and from <paramref name="own"/>, the record
    /// of the issuing authority's own fan-out it became true in, at <paramref name="tick"/>.</summary>
    /// <param name="scene">The content identity of the scene inputs the stream is handed.</param>
    /// <param name="sharesAuthority">Whether the stream is handed what a whole reader is handed.</param>
    /// <param name="sharesContent">Whether the stream is handed what a whole reader is handed but, at most, the placements
    /// its disclosure varies.</param>
    /// <param name="tick">The first delivered tick the proof covers.</param>
    /// <param name="from">The stream, its generation, and the ordinal of the record from which on its images are
    /// covered.</param>
    /// <param name="own">The own fan-out's timeline and the ordinal of the record from which on its images are covered,
    /// or <see langword="null"/> for a proof that covers no frame of a fan-out.</param>
    /// <param name="run">The stream's previous proof, whose run of content-sharing proofs this one continues when both
    /// share content in the same generation and timeline; <see langword="null"/> starts a run.</param>
    /// <returns>The proof, open.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="from"/> names no spanned stream, or
    /// <paramref name="own"/> names a spanned one.</exception>
    public static WorldSceneShare Issue(ContentPin scene, bool sharesAuthority, bool sharesContent, ulong tick, in WorldStreamStamp from,
        WorldStreamStamp? own, WorldSceneShare? run) {
        if (!from.IsSpanned) { throw new ArgumentOutOfRangeException(paramName: nameof(from), message: "a scene proof is about a spanned stream"); }
        if (own is { IsSpanned: true }) { throw new ArgumentOutOfRangeException(paramName: nameof(own), message: "a scene proof's fan-out is an authority's own"); }
        var start = WorldProofStart.At(own: (own?.Ordinal ?? 0L), record: from.Ordinal, tick: tick);
        // A run of content-sharing proofs continues across the identity changes its varying placements make, within one
        // span: a cut or a restored checkpoint starts the run again.
        var contentStart = (((sharesContent || sharesAuthority) && (run is { SharesContent: true } held) && (held.Stream == from.Stream) &&
            (held.Generation == from.Generation) && (held.Timeline == own?.Generation)) ? held.ContentStart : start);

        return new WorldSceneShare(
            contentStart: contentStart,
            generation: from.Generation,
            scene: scene,
            sharesAuthority: sharesAuthority,
            sharesContent: (sharesAuthority || sharesContent),
            start: start,
            stream: from.Stream,
            timeline: own?.Generation
        );
    }
    /// <summary>Returns the proof closed before the delivery at <paramref name="end"/>, or itself when it is already
    /// closed.</summary>
    /// <param name="end">The first delivered tick past the range; one before the proof's first tick closes it at
    /// that.</param>
    /// <returns>The closed proof.</returns>
    public WorldSceneShare Closed(ulong end) => ((End is null) ? (this with { End = Math.Max(val1: end, val2: Start.Tick) }) : this);
    /// <summary>Returns whether a frame composed from <paramref name="frame"/>'s deliveries was handed alike to the stream
    /// the proof is about, as far as the proof's scene identity says: the proof covers every tick the frame reads and the
    /// record its stream's image was read at.</summary>
    /// <param name="frame">The stamp of the frame a viewer binds, or <see langword="null"/> for a frame that names none,
    /// which nothing covers.</param>
    /// <returns><see langword="true"/> when the frame may be drawn for the stream as a frame of a scene the proof's
    /// identity names.</returns>
    public bool Covers(WorldFrameDelivery? frame) => Within(start: Start, frame: frame);
    /// <summary>Returns whether a frame composed from <paramref name="frame"/>'s deliveries of the world's own replica may
    /// be drawn for the stream as a whole reader's: the proof shares the authority's scene over every tick and record the
    /// frame reads, or shares its content (a frame the viewer then draws with the placements its disclosure varies from its
    /// own delivery) over the run that covers them.</summary>
    /// <param name="frame">The stamp of the frame a viewer binds, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the frame may be drawn for the stream.</returns>
    public bool CoversWhole(WorldFrameDelivery? frame) => (SharesAuthority
        ? Within(start: Start, frame: frame)
        : (SharesContent && Within(start: ContentStart, frame: frame)));
    /// <summary>Returns whether a frame was read from the deliveries this proof is about: a frame of the proof's own
    /// stream, or of the issuing authority's own fan-out on the proof's timeline. <see cref="Covers"/> leaves a frame
    /// of another spanned stream to the proof of that stream, so a viewer draws a frame only while one of the proofs it
    /// judges by names it.</summary>
    /// <param name="frame">The stamp of the frame a viewer binds, or <see langword="null"/>, which no proof names.</param>
    /// <returns><see langword="true"/> when the frame's stream and generation are the proof's.</returns>
    public bool Names(WorldFrameDelivery? frame) => ((frame is not null) && (Stream != 0UL) && ((frame.Stream == Stream)
        ? (frame.Generation == Generation)
        : ((frame.Stream == 0UL) && (frame.Generation == Timeline))));
    // The one check every frame takes: every tick the frame reads lies from the start's tick to the end of the range; a
    // frame of the proof's own stream was read in its generation at the start's record or later; a frame of the issuing
    // authority's own fan-out was read on the proof's timeline at the start's fan-out record or later. A frame of another
    // spanned stream is the proof of that stream's to judge (a shared scene's lead). A frame refused only for content read
    // before the start asks its stamper for a later read (WorldFrameDelivery.Lag).
    private bool Within(WorldProofStart start, WorldFrameDelivery? frame) {
        if ((frame is null) || (Stream == 0UL)) { return false; }
        var own = (frame.Stream == Stream);
        var fanOut = (frame.Stream == 0UL);
        var span = (own ? (frame.Generation == Generation) : (!fanOut || (frame.Generation == Timeline)));
        var ends = ((End is not { } end) || (frame.Last < end));
        var record = (own ? start.Record : (fanOut ? start.Own : 0L));
        var begun = ((frame.First >= start.Tick) && (frame.Revision >= record));

        if (span && ends && !begun) { frame.Lag(); }
        return (span && ends && begun);
    }
}
