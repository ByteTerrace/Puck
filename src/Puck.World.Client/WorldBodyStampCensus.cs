using System.Diagnostics.CodeAnalysis;

namespace Puck.World.Client;

/// <summary>
/// Resolves the authored creations of active bodies for a local or mirrored scene. A body's
/// placement, look and live size determine the stamp the scene registers, and a look with attachment choices
/// (<see cref="WorldLook.Attachments"/>) composes the body's creation from the cases its authority delivered for it
/// (<see cref="IWorldStampSource.Wears"/>).
/// </summary>
/// <remarks>
/// <para>What a body wears is prepared off the frame thread (<see cref="WorldLookCompositions"/>): a composition its cases
/// pick, and the derivations a registration of the creation reads, whether a plain look's or a composition's. A body whose
/// creation is not prepared yet keeps the stamp it had (or, arriving, is stamped once it is ready) while a worker
/// prepares it, and the worker's landing asks for a rebuild (<see cref="TryTakeMove"/>), which registers the creation as
/// the body's next form: the body draws its old form until the new one's meshes have landed
/// (<see cref="WorldCreationInstances"/>).</para>
/// <para>A refresh either reads every active body (<see cref="Refresh"/>) or only the bodies something named
/// (<see cref="TryRefreshChanged"/>): those the source's appearance journal names
/// (<see cref="IWorldStampSource.AppearanceChanges"/>), those whose live scale or delivered cases a move found, and those
/// waiting for a worker that landed. The invariant: a body's stamp (<see cref="StampOf"/>) answers as a full refresh
/// would, except for a body whose creation is still being prepared, as long as the source's journal names every body
/// whose look, cases, placement, occupant or activity moved; the journal is the one place that is enforced.</para>
/// </remarks>
public sealed class WorldBodyStampCensus {
    // Each active body's reads of its source's state mirror (its live scale), created on first need (growing with the
    // highest body read) and released when the body leaves.
    private WorldStateLease?[] m_reads = [];
    private readonly List<WorldCreationInstances.BodyStamp> m_stamps = new();
    // Each body's stamp, by body index, as the latest refresh that read it found it; null for a body with none.
    private WorldCreationInstances.BodyStamp?[] m_stampOf = [];
    // The presented live scale each stamped body's stamp baked (or the census last answered a move to), by body index,
    // and the scale row it was read from, so a move is answered once.
    private float[] m_bakedScale = [];
    // The creation each body last stamped, kept while its next composition is made, and the attachment cases its last
    // refresh read (null for a body wearing no look with attachment choices).
    private WorldPrototype?[] m_worn = [];
    private int[]?[] m_bodyCases = [];

    private string? m_scaleRow;

    // The creations the bodies wear, prepared off the frame thread; the source's delivered-cases revision the last
    // refresh or move read; the bodies whose resolve waits for a job; the bodies a move found since the last refresh;
    // the compositions the stamps hold, each with the bodies holding it; and the appearance journal's cursor.
    private readonly WorldLookCompositions m_compositions;
    private int m_wearsSeen;
    private readonly HashSet<int> m_awaiting = [];
    private readonly HashSet<int> m_moved = [];
    private readonly Dictionary<WorldPrototype, int> m_held = new(comparer: ReferenceEqualityComparer.Instance);
    private readonly WorldBodyChangeCursor m_appearance = new(appearance: true);
    private readonly List<int> m_named = [];
    private readonly Predicate<WorldPrototype> m_holds;

    /// <summary>Initializes a new instance of the <see cref="WorldBodyStampCensus"/> class, holding no stamps.</summary>
    /// <param name="jobs">The pool what the bodies wear is prepared on (<see cref="WorldLookCompositions"/>), or
    /// <see langword="null"/> for the process's offline pool.</param>
    public WorldBodyStampCensus(Puck.Hosting.Jobs.JobPool? jobs = null) {
        m_compositions = new WorldLookCompositions(jobs: jobs);
        m_holds = m_held.ContainsKey;
    }

    /// <summary>Gets the body-rooted stamps the census holds, in body order: every active body a refresh stamped.</summary>
    public IReadOnlyList<WorldCreationInstances.BodyStamp> Stamps => m_stamps;

    /// <summary>Gets the bodies the latest refresh read: every active one for <see cref="Refresh"/>, and only those it was
    /// named for <see cref="TryRefreshChanged"/>.</summary>
    public int BodiesRead { get; private set; }

    /// <summary>Returns a body's stamp as the census holds it.</summary>
    /// <param name="body">The body's index.</param>
    /// <returns>The stamp, or <see langword="null"/> for a body the census stamps none for.</returns>
    public WorldCreationInstances.BodyStamp? StampOf(int body) => ((((uint)body) < ((uint)m_stampOf.Length)) ? m_stampOf[body] : null);

    // The body's lease over its source's state mirror, bound to the body and arrived with the document's templates.
    private WorldStateLease Lease(IWorldStampSource source, WorldDefinition definition, int index) {
        Fit(index: index);

        var reads = (m_reads[index] ??= new WorldStateLease());

        reads.Bind(
            bodyIndex: index,
            mirror: source.StateMirror
        );
        reads.Arrive(
            first: definition,
            second: null
        );

        return reads;
    }
    // Grows the per-body arrays to hold a body.
    private void Fit(int index) {
        Puck.Abstractions.Memory.ArrayCapacity.EnsureLength(array: ref m_reads, required: (index + 1));
        Puck.Abstractions.Memory.ArrayCapacity.EnsureLength(array: ref m_bakedScale, required: (index + 1));
        Puck.Abstractions.Memory.ArrayCapacity.EnsureLength(array: ref m_worn, required: (index + 1));
        Puck.Abstractions.Memory.ArrayCapacity.EnsureLength(array: ref m_bodyCases, required: (index + 1));
        Puck.Abstractions.Memory.ArrayCapacity.EnsureLength(array: ref m_stampOf, required: (index + 1));
    }

    /// <summary>Returns the creation a body renders as a stamp: an inhabitant wears its look's creation (a creation
    /// look) or its placement's own creation, and a crowd body wears its look's creation (a creation look). A look with
    /// attachment choices answers the composed creation <paramref name="stamps"/> registered for the body, the one its
    /// registers picked, and its base creation where the pool holds none.</summary>
    /// <param name="source">The world whose body is read.</param>
    /// <param name="definition">The source's live document.</param>
    /// <param name="index">The body's index.</param>
    /// <param name="creation">The creation the body renders as, or <see langword="null"/> when it has no authored creation.</param>
    /// <param name="scale">The creation's uniform stamp scale on the body, the placement scale times the look scale,
    /// before the body's own live scale; 1 when there is no creation.</param>
    /// <param name="stamps">The pool the source's bodies are drawn through, or <see langword="null"/> for none.</param>
    /// <returns><see langword="true"/> when the body renders as a creation stamp.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> or <paramref name="definition"/> is
    /// <see langword="null"/>.</exception>
    public static bool TryResolveCreation(IWorldStampSource source, WorldDefinition definition, int index, [NotNullWhen(returnValue: true)] out WorldPrototype? creation, out float scale, WorldCreationInstances? stamps = null) {
        ArgumentNullException.ThrowIfNull(argument: source);
        ArgumentNullException.ThrowIfNull(argument: definition);

        if (!TryResolveLook(definition, source.Look(index), source.PlacementId(index), out creation, out scale)) {
            return false;
        }
        if ((stamps is not null) && (source.Look(index).Attachments is { Count: > 0 }) && stamps.TryBodyCreation(bodyIndex: index, creation: out var worn) && Composes(basis: creation, worn: worn)) {
            creation = worn;
        }

        return true;
    }

    /// <summary>Returns the base creation a body wearing a look renders as, before any attachment is composed onto it,
    /// and its stamp scale.</summary>
    /// <param name="definition">The world's live document.</param>
    /// <param name="look">The look the body wears.</param>
    /// <param name="placementId">The placement the body inhabits, or <see langword="null"/> for a crowd body.</param>
    /// <param name="creation">The creation, or <see langword="null"/> when the body renders none.</param>
    /// <param name="scale">The placement scale times the look scale; 1 when there is no creation.</param>
    /// <returns><see langword="true"/> when the body renders as a creation stamp.</returns>
    internal static bool TryResolveLook(WorldDefinition definition, WorldLook look, string? placementId,
        [NotNullWhen(true)] out WorldPrototype? creation, out float scale) {
        if (look.PresentationFrame is { } frame && WorldDefinitionRows.FindPlacement(definition.Placements, frame) is null) {
            creation = null;
            scale = 1f;
            return false;
        }
        var placementScale = 1f;
        string? prototypeId = null;

        if (placementId is not null) {
            if (WorldDefinitionRows.FindPlacement(
                placements: definition.Placements,
                id: placementId
            ) is { } placement) {
                placementScale = WorldDefinitionRows.ResolvedFrame(definition, placement).Scale;
                prototypeId = ((look.Source is WorldLookSource.Creation inhabitLook)
                    ? inhabitLook.PrototypeId.Value
                    : placement.PrototypeId
                );
            }
        } else if (look.Source is WorldLookSource.Creation crowdLook) {
            prototypeId = crowdLook.PrototypeId.Value;
        }

        creation = ((prototypeId is null)
            ? null
            : WorldDefinitionRows.FindCreation(
                creations: definition.Creations,
                id: prototypeId
            )
        );
        scale = ((creation is null)
            ? 1f
            : (placementScale * look.Scale)
        );

        return (creation is not null);
    }
    // Whether a worn creation is a base itself or a composition over it.
    private static bool Composes(WorldPrototype basis, WorldPrototype worn) =>
        (ReferenceEquals(objA: worn, objB: basis) || ((worn.ComposedFrom is { Count: > 0 } inputs) && ReferenceEquals(objA: inputs[0], objB: basis)));

    // The stamp a body renders as, or null. The uniform scale folds the placement scale, the look scale, and the body's
    // own live scale (see LiveBodyScale), the same bodies.scale register WorldPopulation.SyncBodyScale reads server-side.
    // A look with attachment choices composes the body's creation from its registers (Compose). A creation not prepared
    // yet keeps the stamp the body had, so a body that has drawn never draws a blank frame for it.
    private WorldCreationInstances.BodyStamp? ResolveStamp(IWorldStampSource source, WorldDefinition definition, int index) {
        var look = source.Look(index);

        if (!source.IsActive(index: index) || !TryResolveLook(definition, look, source.PlacementId(index), out var creation, out var scale)) {
            Retire(index: index);
            return null;
        }
        var reads = Lease(source: source, definition: definition, index: index);
        // Whether the body wears a stand-in while a worker composes what its cases pick: it stays awaited through the
        // stamp below, so the landing reads it again.
        var composing = false;

        if (WorldLookAttachments.PlanFor(definition: definition, look: look) is { } plan && ReferenceEquals(objA: plan.Basis, objB: creation)) {
            if (Compose(composing: out composing, index: index, plan: plan, source: source, look: look) is not { } composed) {
                _ = m_awaiting.Add(item: index);
                return null;
            }
            creation = composed;
        } else {
            m_bodyCases[index] = null;
        }
        if (m_prepareNow) {
            WorldLookCompositions.Prepare(creation: creation, look: look);
        } else if (!m_compositions.TryPrepared(creation: creation, look: look)) {
            _ = m_awaiting.Add(item: index);
            return m_stampOf[index];
        }
        if (composing) { _ = m_awaiting.Add(item: index); } else { _ = m_awaiting.Remove(item: index); }

        var liveScale = WorldGaitDrivers.LiveBodyScale(reads: reads, scaleRow: m_scaleRow);

        m_bakedScale[index] = liveScale;
        m_worn[index] = creation;

        return new WorldCreationInstances.BodyStamp(BodyIndex: index, Creation: creation, Scale: scale * liveScale, Look: look);
    }
    // Lets go of what the census reads for a body that renders none.
    private void Retire(int index) {
        if (index < m_reads.Length) { m_reads[index]?.Release(); }
        if (index < m_worn.Length) { m_worn[index] = null; m_bodyCases[index] = null; }
        _ = m_awaiting.Remove(item: index);
    }
    // The creation a body's delivered cases pick for a look with attachment choices: its composition when it is ready,
    // else the creation the body wore over the same base while a worker composes the new one, else the base for a body
    // that wore another look's creation (a body switching looks never vanishes), else null (an arriving body is drawn
    // once its first composition is ready). A composition a worker failed draws the base alone.
    private WorldPrototype? Compose(int index, WorldLookAttachmentPlan plan, IWorldStampSource source, WorldLook look, out bool composing) {
        Span<int> cases = stackalloc int[plan.Choices.Count];

        composing = false;
        if (!plan.Read(cases: cases, wears: source.Wears(index: index))) {
            m_bodyCases[index] = null;

            return plan.Basis;
        }
        if ((m_bodyCases[index] is not { } held) || !held.AsSpan().SequenceEqual(other: cases)) { m_bodyCases[index] = cases.ToArray(); }
        if (m_compositions.TryCreation(cases: cases, creation: out var creation, look: look, plan: plan)) {
            return creation;
        }
        composing = true;

        return ((m_worn[index] is { } worn) ? (Composes(basis: plan.Basis, worn: worn) ? worn : plan.Basis) : null);
    }

    /// <summary>Refreshes the census from every active entity of a source. Called at a rebuild that may have moved what
    /// any body wears (a document delivery, another source, a journal that cannot name the bodies).</summary>
    /// <param name="source">The world whose entities the census reads.</param>
    /// <param name="prepareNow">Whether a creation not prepared yet is warmed on the calling thread, so every body is
    /// stamped at once: for a scene being built before its first frame, never for one presenting frames.</param>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    public void Refresh(IWorldStampSource source, bool prepareNow = false) {
        ArgumentNullException.ThrowIfNull(argument: source);

        m_prepareNow = prepareNow;
        try {
            RefreshEvery(source: source);
        } finally {
            m_prepareNow = false;
        }
    }
    // Whether the refresh in progress warms on the calling thread what is not prepared.
    private bool m_prepareNow;

    private void RefreshEvery(IWorldStampSource source) {
        m_wearsSeen = source.WearsRevision;
        // What the journal named so far is read below with every other body.
        m_named.Clear();
        _ = m_appearance.TryCollect(bodies: m_named, source: source);

        var mark = m_compositions.Mark();
        var definition = source.Definition;

        m_scaleRow = ((definition.Population.Scale is { } scale)
            ? WorldBodyStateReads.BindingRow(slot: scale)
            : null
        );

        // A body that left stops being read: its slots go back to the mirror.
        foreach (var index in m_read) {
            if (!source.IsActive(index: index)) {
                Retire(index: index);
                Hold(index: index, stamp: null);
            }
        }
        if (!ReferenceEquals(objA: source, objB: m_source)) {
            // Another source's bodies are other bodies.
            for (var index = 0; (index < m_stampOf.Length); index++) {
                if (m_stampOf[index] is not null) { Retire(index: index); Hold(index: index, stamp: null); }
            }
        }

        m_read.Clear();
        source.CopyActiveBodies(bodies: m_read);
        m_stamps.Clear();
        foreach (var index in m_read) {
            Fit(index: index);
            Hold(index: index, stamp: ResolveStamp(definition: definition, index: index, source: source));
            if (m_stampOf[index] is { } stamp) { m_stamps.Add(item: stamp); }
        }
        BodiesRead = m_read.Count;

        // The stamps hold what they wear now; a composition landing after the read above is held until the next refresh.
        m_compositions.Settle(holds: m_holds, mark: mark);
        m_moved.Clear();

        // Every stamp baked the scale its body presents now, which may still be on its way between two ticks.
        m_source = source;
        m_watch.Clear();
        m_settling.Clear();

        var tick = source.StateMirror.Tick;

        foreach (var stamp in m_stamps) {
            m_watch.Index(holder: stamp.BodyIndex, lease: m_reads[stamp.BodyIndex]!);
            m_settling.Add(item: (stamp.BodyIndex, tick));
        }
    }

    /// <summary>Refreshes only the bodies something named since the last refresh: those the source's appearance journal
    /// names (<see cref="IWorldStampSource.AppearanceChanges"/>), those a move found (<see cref="TryTakeMove"/>), and
    /// those waiting for a worker that has landed. The document, the source and the scale binding stand since the last
    /// refresh; the caller answers a change of any of them with <see cref="Refresh"/>.</summary>
    /// <param name="source">The world whose entities the census reads, the one the last refresh read.</param>
    /// <param name="changed">The list each body whose stamp moved is appended to, in ascending order.</param>
    /// <returns><see langword="false"/> when the bodies cannot be named (another source than the last refresh read, or a
    /// journal that cannot name them): nothing was read, and the caller refreshes every body.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> or <paramref name="changed"/> is
    /// <see langword="null"/>.</exception>
    public bool TryRefreshChanged(IWorldStampSource source, List<int> changed) {
        ArgumentNullException.ThrowIfNull(argument: source);
        ArgumentNullException.ThrowIfNull(argument: changed);

        m_named.Clear();
        if (!ReferenceEquals(objA: source, objB: m_source) || !m_appearance.TryCollect(bodies: m_named, source: source)) { return false; }

        var landed = m_compositions.Landed;
        var mark = m_compositions.Mark();
        var definition = source.Definition;
        var tick = source.StateMirror.Tick;

        m_named.AddRange(collection: m_moved);
        if (landed) { m_named.AddRange(collection: m_awaiting); }
        m_moved.Clear();
        m_named.Sort();

        var read = 0;

        for (var at = 0; (at < m_named.Count); at++) {
            var index = m_named[at];

            if ((at > 0) && (m_named[(at - 1)] == index)) { continue; }
            read++;
            Fit(index: index);

            var before = m_stampOf[index];
            var after = ResolveStamp(definition: definition, index: index, source: source);

            NoteRead(index: index, active: source.IsActive(index: index));
            if (Same(a: before, b: after)) { continue; }
            Hold(index: index, stamp: after);
            Restamp(index: index, stamp: after);
            if (after is not null) {
                m_watch.Index(holder: index, lease: m_reads[index]!);
                m_settling.Add(item: (index, tick));
            } else {
                m_watch.Forget(holder: index);
            }
            changed.Add(item: index);
        }
        BodiesRead = read;
        m_compositions.Settle(holds: m_holds, mark: mark);
        m_wearsSeen = source.WearsRevision;

        return true;
    }
    // Keeps the bodies the census reads, in ascending order, for the leavers a full refresh retires.
    private void NoteRead(int index, bool active) {
        var at = m_read.BinarySearch(item: index);

        if (active && (at < 0)) { m_read.Insert(index: ~at, item: index); } else if (!active && (at >= 0)) { m_read.RemoveAt(index: at); }
    }
    // Keeps the stamps list in body order with one body's stamp.
    private void Restamp(int index, WorldCreationInstances.BodyStamp? stamp) {
        var at = BinarySearchStamp(body: index);

        if (stamp is { } held) {
            if (at >= 0) { m_stamps[at] = held; } else { m_stamps.Insert(index: ~at, item: held); }
        } else if (at >= 0) {
            m_stamps.RemoveAt(index: at);
        }
    }
    private int BinarySearchStamp(int body) => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: m_stamps).BinarySearch(comparable: new StampOrder(Body: body));

    // Orders a stamp against a body index, for a search of the stamps in body order.
    private readonly record struct StampOrder(int Body) : IComparable<WorldCreationInstances.BodyStamp> {
        public int CompareTo(WorldCreationInstances.BodyStamp other) => Body.CompareTo(value: other.BodyIndex);
    }
    // Records a body's stamp and the compositions the stamps hold.
    private void Hold(int index, WorldCreationInstances.BodyStamp? stamp) {
        if (index >= m_stampOf.Length) { return; }
        if (m_stampOf[index] is { Creation.ComposedFrom: not null } before) {
            if ((m_held[before.Creation] -= 1) == 0) { _ = m_held.Remove(key: before.Creation); }
        }
        if (stamp is { Creation.ComposedFrom: not null } after) {
            m_held[after.Creation] = (m_held.GetValueOrDefault(key: after.Creation) + 1);
        }
        m_stampOf[index] = stamp;
    }
    // Whether two stamps stand for the same registration input, by reference: the creation and the look are document rows.
    private static bool Same(WorldCreationInstances.BodyStamp? a, WorldCreationInstances.BodyStamp? b) =>
        ((a is { } x) ? ((b is { } y) && (x.BodyIndex == y.BodyIndex) && ReferenceEquals(objA: x.Creation, objB: y.Creation) && ReferenceEquals(objA: x.Look, objB: y.Look) && (x.Scale == y.Scale)) : (b is null));

    // The bodies the census reads (every active one), in body order; the source the stamps were read from; the
    // stamped bodies indexed by the mirror slot their scale and registers read; and the stamped bodies whose scale may
    // still be moving, each with the tick its slot last changed at.
    private readonly List<int> m_read = [];
    private IWorldStampSource? m_source;
    private readonly WorldLeaseWatch m_watch = new();
    private readonly Puck.Abstractions.Collections.MarkedIndexSet m_woken = new();
    private readonly List<(int Body, ulong Tick)> m_settling = [];

    /// <summary>Returns whether the scene must rebuild for its body stamps: a stamped body's presented live scale differs
    /// from the one its stamp baked at the last refresh or the last move this answered (answering each move once), a
    /// body's delivered cases now pick other cases than its stamp was composed from, or a worker landed a composition or a
    /// warming since the last refresh. The presented scale is compared, not the tick a slot last changed at, so an
    /// eased scale settling between ticks is a move too. A check reads only the bodies whose slots the mirror's change
    /// log names, each scale until the tick after its change has been presented, and the cases only once the source's
    /// <see cref="IWorldStampSource.WearsRevision"/> moved, so a frame in which no stamped body's scale or cases changed
    /// and nothing landed reads none. Each body a move found is read by the next <see cref="TryRefreshChanged"/>.</summary>
    /// <returns><see langword="true"/> when the scene must rebuild so its stamps bake the moved scale or wear the
    /// prepared creation.</returns>
    public bool TryTakeMove() {
        if (m_source is not { } source) {
            return false;
        }

        var moved = (m_compositions.Landed && (m_awaiting.Count > 0));
        var mirror = source.StateMirror;
        var tick = mirror.Tick;

        // A delivery moved some body's cases. The appearance journal names the bodies whose cases moved; with none, each
        // stamped body wearing a look with choices is read again.
        if (source.WearsRevision != m_wearsSeen) {
            m_wearsSeen = source.WearsRevision;
            if (source.AppearanceChanges is not null) {
                moved = true;
            } else {
                foreach (var stamp in m_stamps) {
                    if ((stamp.Look.Attachments is { Count: > 0 }) && CasesMoved(body: stamp.BodyIndex, look: stamp.Look)) {
                        _ = m_moved.Add(item: stamp.BodyIndex);
                        moved = true;
                    }
                }
            }
        }

        m_woken.Clear();
        if (!m_watch.Collect(mirror: mirror, woken: m_woken)) {
            // The changes cannot be named slot by slot, so every stamped body is read.
            m_settling.Clear();
            foreach (var stamp in m_stamps) {
                m_settling.Add(item: (stamp.BodyIndex, tick));
            }
        } else {
            foreach (var body in m_woken.Members) {
                var at = 0;

                while ((at < m_settling.Count) && (m_settling[at].Body != body)) {
                    at++;
                }

                if (at == m_settling.Count) { m_settling.Add(item: (body, tick)); } else { m_settling[at] = (body, tick); }
            }
        }

        for (var at = (m_settling.Count - 1); (at >= 0); at--) {
            var (index, changed) = m_settling[at];

            if ((index < m_reads.Length) && (m_reads[index] is { } reads) && (m_stampOf[index] is not null)) {
                var scale = WorldGaitDrivers.LiveBodyScale(
                    reads: reads,
                    scaleRow: m_scaleRow
                );

                if (scale != m_bakedScale[index]) {
                    m_bakedScale[index] = scale;
                    _ = m_moved.Add(item: index);
                    moved = true;
                }
            }
            if (tick > (changed + 1UL)) {
                m_settling[at] = m_settling[^1];
                m_settling.RemoveAt(index: (m_settling.Count - 1));
            }
        }

        return moved;
    }
    // Whether a stamped body's delivered cases pick other cases than its last refresh read.
    private bool CasesMoved(int body, WorldLook look) {
        if ((m_source is not { } source) || (((uint)body) >= ((uint)m_bodyCases.Length)) ||
            (WorldLookAttachments.PlanFor(definition: source.Definition, look: look) is not { } plan)) {
            return false;
        }

        Span<int> cases = stackalloc int[plan.Choices.Count];
        var any = plan.Read(cases: cases, wears: source.Wears(index: body));

        return ((m_bodyCases[body] is { } held) ? (!any || !held.AsSpan().SequenceEqual(other: cases)) : any);
    }
}
