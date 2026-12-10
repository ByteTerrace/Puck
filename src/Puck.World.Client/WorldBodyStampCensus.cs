using System.Diagnostics.CodeAnalysis;

namespace Puck.World.Client;

/// <summary>
/// Resolves the authored creations of active bodies for a local or mirrored scene. A body's
/// placement, look and live size determine the stamp the scene registers, and a look with attachment choices
/// (<see cref="WorldLook.Attachments"/>) composes the body's creation from the cases its authority delivered for it
/// (<see cref="IWorldStampSource.Wears"/>).
/// </summary>
/// <remarks>A composition is made off the frame thread (<see cref="WorldLookCompositions"/>): a body whose cases pick one
/// not composed yet keeps the creation it wore (or, arriving, is drawn once its first composition is ready) while a worker
/// composes the creation and compiles its rig and part tables, and the worker's landing asks for a rebuild
/// (<see cref="TryTakeMove"/>), which registers the composed creation as the body's next form: the body draws its old
/// form until the new one's meshes have landed (<see cref="WorldCreationInstances"/>). A delivered case change is noticed
/// by its source's <see cref="IWorldStampSource.WearsRevision"/>, and a live-scale change through the body's state-mirror
/// watch, so a frame in which neither moved reads no body.</remarks>
public sealed class WorldBodyStampCensus {
    // Each active body's reads of its source's state mirror (its live scale), created on first need (growing with the
    // highest body read) and released when the body leaves.
    private WorldStateLease?[] m_reads = [];
    private readonly List<WorldCreationInstances.BodyStamp> m_stamps = new();
    // The presented live scale each stamped body's stamp baked (or the census last answered a move to), by body index,
    // and the scale row it was read from, so a move is answered once.
    private float[] m_bakedScale = [];
    // The creation each body last stamped, kept while its next composition is made, and the attachment cases its last
    // refresh read (null for a body wearing no look with attachment choices).
    private WorldPrototype?[] m_worn = [];
    private int[]?[] m_bodyCases = [];

    private string? m_scaleRow;

    // The compositions the bodies' cases pick, made off the frame thread; and the source's delivered-cases revision the
    // last refresh or move read.
    private readonly WorldLookCompositions m_compositions = new();
    private int m_wearsSeen;

    /// <summary>Gets the body-rooted stamps the latest <see cref="Refresh"/> found, for
    /// <see cref="WorldCreationInstances.Reconcile"/>.</summary>
    public IReadOnlyList<WorldCreationInstances.BodyStamp> Stamps => m_stamps;

    // The body's lease over its source's state mirror, bound to the body and arrived with the document's templates.
    private WorldStateLease Lease(IWorldStampSource source, WorldDefinition definition, int index) {
        Puck.Abstractions.Memory.ArrayCapacity.EnsureLength(array: ref m_reads, required: (index + 1));
        Puck.Abstractions.Memory.ArrayCapacity.EnsureLength(array: ref m_bakedScale, required: (index + 1));
        Puck.Abstractions.Memory.ArrayCapacity.EnsureLength(array: ref m_worn, required: (index + 1));
        Puck.Abstractions.Memory.ArrayCapacity.EnsureLength(array: ref m_bodyCases, required: (index + 1));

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

    // The creation a body renders as a stamp, or null. The uniform scale folds the placement scale, the look scale, and
    // the body's own live scale (see LiveBodyScale), the same bodies.scale register WorldPopulation.SyncBodyScale reads
    // server-side. A look with attachment choices composes the body's creation from its registers (Compose).
    private WorldCreationInstances.BodyStamp? ResolveStampCreation(IWorldStampSource source, WorldDefinition definition, int index) {
        var look = source.Look(index);
        if (!TryResolveLook(definition, look, source.PlacementId(index), out var creation, out var scale)) {
            if (index < m_reads.Length) { m_reads[index]?.Release(); }
            if (index < m_worn.Length) { m_worn[index] = null; m_bodyCases[index] = null; }
            return null;
        }
        var reads = Lease(source: source, definition: definition, index: index);

        if (WorldLookAttachments.PlanFor(definition: definition, look: look) is { } plan && ReferenceEquals(objA: plan.Basis, objB: creation)) {
            if (Compose(index: index, plan: plan, source: source, look: look) is not { } composed) { return null; }
            creation = composed;
        } else {
            m_bodyCases[index] = null;
        }

        var liveScale = WorldGaitDrivers.LiveBodyScale(reads: reads, scaleRow: m_scaleRow);

        m_bakedScale[index] = liveScale;
        m_worn[index] = creation;

        return new WorldCreationInstances.BodyStamp(BodyIndex: index, Creation: creation, Scale: scale * liveScale, Look: look);
    }
    // The creation a body's delivered cases pick for a look with attachment choices: its composition when it is ready,
    // else the creation the body wore over the same base while a worker composes the new one, else the base for a body
    // that wore another look's creation (a body switching looks never vanishes), else null (an arriving body is drawn
    // once its first composition is ready). A composition a worker failed draws the base alone.
    private WorldPrototype? Compose(int index, WorldLookAttachmentPlan plan, IWorldStampSource source, WorldLook look) {
        Span<int> cases = stackalloc int[plan.Choices.Count];

        if (!plan.Read(cases: cases, wears: source.Wears(index: index))) {
            m_bodyCases[index] = null;

            return plan.Basis;
        }
        if ((m_bodyCases[index] is not { } held) || !held.AsSpan().SequenceEqual(other: cases)) { m_bodyCases[index] = cases.ToArray(); }
        if (m_compositions.TryCreation(cases: cases, creation: out var creation, look: look, plan: plan)) {
            return creation;
        }

        return ((m_worn[index] is { } worn) ? (Composes(basis: plan.Basis, worn: worn) ? worn : plan.Basis) : null);
    }

    /// <summary>Refreshes the census from a source's active entities. Called at each rebuild.</summary>
    /// <param name="source">The world whose entities the census reads.</param>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    public void Refresh(IWorldStampSource source) {
        ArgumentNullException.ThrowIfNull(argument: source);

        m_stamps.Clear();
        m_wearsSeen = source.WearsRevision;

        var mark = m_compositions.Mark();
        var definition = source.Definition;

        m_scaleRow = ((definition.Population.Scale is { } scale)
            ? WorldBodyStateReads.BindingRow(slot: scale)
            : null
        );

        // A body that left stops being read: its slots go back to the mirror.
        foreach (var index in m_read) {
            if (!source.IsActive(index: index)) {
                if (index < m_reads.Length) { m_reads[index]?.Release(); }
                if (index < m_worn.Length) { m_worn[index] = null; m_bodyCases[index] = null; }
            }
        }

        m_read.Clear();
        source.CopyActiveBodies(bodies: m_read);
        foreach (var index in m_read) {
            if (
                (ResolveStampCreation(
                definition: definition,
                index: index,
                source: source
            ) is not { } stamp)
            ) {
                continue;
            }

            m_stamps.Add(item: stamp);
        }

        // The stamps hold what they wear now; a composition landing after the read above is held until the next refresh.
        m_compositions.Settle(holds: composed => m_stamps.Exists(match: stamp => ReferenceEquals(objA: stamp.Creation, objB: composed)), mark: mark);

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

    // The bodies the last refresh read (every active one), in body order; the source the stamps were read from; the
    // stamped bodies indexed by the mirror slot their scale and registers read; and the stamped bodies whose scale may
    // still be moving, each with the tick its slot last changed at.
    private readonly List<int> m_read = [];
    private IWorldStampSource? m_source;
    private readonly WorldLeaseWatch m_watch = new();
    private readonly Puck.Abstractions.Collections.MarkedIndexSet m_woken = new();
    private readonly List<(int Body, ulong Tick)> m_settling = [];

    /// <summary>Returns whether the scene must rebuild for its body stamps: a stamped body's presented live scale differs
    /// from the one its stamp baked at the last <see cref="Refresh"/> or the last move this answered (answering each move
    /// once), a body's delivered cases now pick other cases than its stamp was composed from, or a worker landed a
    /// composition since the last refresh. The presented scale is compared, not the tick a slot last changed at, so an
    /// eased scale settling between ticks is a move too. A check reads only the bodies whose slots the mirror's change
    /// log names, each scale until the tick after its change has been presented, and the cases only once the source's
    /// <see cref="IWorldStampSource.WearsRevision"/> moved, so a frame in which no stamped body's scale or cases changed
    /// and no composition landed reads none.</summary>
    /// <returns><see langword="true"/> when the scene must rebuild so its stamps bake the moved scale or wear the
    /// composed creation.</returns>
    public bool TryTakeMove() {
        if (m_source is not { } source) {
            return false;
        }

        var moved = m_compositions.Landed;
        var mirror = source.StateMirror;
        var tick = mirror.Tick;

        // A delivery moved some body's cases: each stamped body wearing a look with choices is read again.
        if (source.WearsRevision != m_wearsSeen) {
            m_wearsSeen = source.WearsRevision;
            foreach (var stamp in m_stamps) {
                moved |= ((stamp.Look.Attachments is { Count: > 0 }) && CasesMoved(body: stamp.BodyIndex, look: stamp.Look));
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

            if (m_reads[index] is { } reads) {
                var scale = WorldGaitDrivers.LiveBodyScale(
                    reads: reads,
                    scaleRow: m_scaleRow
                );

                if (scale != m_bakedScale[index]) {
                    m_bakedScale[index] = scale;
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
