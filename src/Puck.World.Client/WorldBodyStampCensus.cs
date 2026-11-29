using System.Diagnostics.CodeAnalysis;

namespace Puck.World.Client;

/// <summary>
/// Resolves the authored creations of active bodies for a local or mirrored scene. A body's
/// placement, look and live size determine the stamp the scene registers.
/// </summary>
public sealed class WorldBodyStampCensus {
    private readonly List<(int Body, string Hash, float Scale, WorldLook Look)> m_articulated = [];
    internal int ArticulatedRevision { get; private set; }

    internal void ObserveArticulation(IReadOnlyList<WorldCreationInstances.BodyStamp> stamps) {
        var count = 0;
        var changed = false;
        for (var index = 0; index < stamps.Count; index++) {
            var stamp = stamps[index];
            if (WorldRigidAssets.IsRigid(stamp.Creation, stamp.Look)) { continue; }
            var entry = (stamp.BodyIndex, stamp.Creation.Hash, stamp.Scale, stamp.Look);
            if (count == m_articulated.Count) {
                m_articulated.Add(entry);
                changed = true;
            } else if (m_articulated[count] != entry) {
                m_articulated[count] = entry;
                changed = true;
            }
            count++;
        }
        if (count < m_articulated.Count) {
            m_articulated.RemoveRange(count, m_articulated.Count - count);
            changed = true;
        }
        if (changed) { ArticulatedRevision++; }
    }

    // Each active body's reads of its source's state mirror (its live scale), created on first need (growing with the
    // highest body read) and released when the body leaves.
    private WorldStateLease?[] m_reads = [];
    private readonly List<WorldCreationInstances.BodyStamp> m_stamps = new();
    // The presented live scale each stamped body's stamp baked (or the census last answered a move to), by body index,
    // and the scale row it was read from, so a move is answered once.
    private float[] m_bakedScale = [];

    private string? m_scaleRow;

    /// <summary>Gets the body-rooted stamps the latest <see cref="Refresh"/> found, for
    /// <see cref="WorldCreationInstances.Reconcile"/>.</summary>
    public IReadOnlyList<WorldCreationInstances.BodyStamp> Stamps => m_stamps;

    // The body's live scale through the state mirror slot its lease holds, acquired while the body is active.
    private float LiveBodyScale(IWorldStampSource source, WorldDefinition definition, int index) {
        Puck.Abstractions.Memory.ArrayCapacity.EnsureLength(array: ref m_reads, required: (index + 1));
        Puck.Abstractions.Memory.ArrayCapacity.EnsureLength(array: ref m_bakedScale, required: (index + 1));

        var reads = (m_reads[index] ??= new WorldStateLease());

        reads.Bind(
            bodyIndex: index,
            mirror: source.StateMirror
        );
        reads.Arrive(
            first: definition,
            second: null
        );

        return WorldGaitDrivers.LiveBodyScale(
            reads: reads,
            scaleRow: m_scaleRow
        );
    }

    /// <summary>Returns the creation a body renders as a stamp: an inhabitant wears its look's creation (a creation
    /// look) or its placement's own creation, and a crowd body wears its look's creation (a creation look).</summary>
    /// <param name="source">The world whose body is read.</param>
    /// <param name="definition">The source's live document.</param>
    /// <param name="index">The body's index.</param>
    /// <param name="creation">The creation the body renders as, or <see langword="null"/> when it has no authored creation.</param>
    /// <param name="scale">The creation's uniform stamp scale on the body, the placement scale times the look scale,
    /// before the body's own live scale; 1 when there is no creation.</param>
    /// <returns><see langword="true"/> when the body renders as a creation stamp.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> or <paramref name="definition"/> is
    /// <see langword="null"/>.</exception>
    public static bool TryResolveCreation(IWorldStampSource source, WorldDefinition definition, int index, [NotNullWhen(returnValue: true)] out WorldPrototype? creation, out float scale) {
        ArgumentNullException.ThrowIfNull(argument: source);
        ArgumentNullException.ThrowIfNull(argument: definition);

        return TryResolveLook(definition, source.Look(index), source.PlacementId(index), out creation, out scale);
    }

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

    // The creation a body renders as a stamp, or null. The uniform scale folds the
    // placement scale, the look scale, and the body's own live scale (see LiveBodyScale) — the same bodies.scale register
    // WorldPopulation.SyncBodyScale reads server-side.
    private WorldCreationInstances.BodyStamp? ResolveStampCreation(IWorldStampSource source, WorldDefinition definition, int index) {
        var look = source.Look(index);
        if (!TryResolveLook(definition, look, source.PlacementId(index), out var creation, out var scale)) {
            if (index < m_reads.Length) { m_reads[index]?.Release(); }
            return null;
        }
        var liveScale = LiveBodyScale(source, definition, index);
        m_bakedScale[index] = liveScale;
        return new WorldCreationInstances.BodyStamp(BodyIndex: index, Creation: creation, Scale: scale * liveScale, Look: look);
    }

    /// <summary>Refreshes the census from a source's active entities. Called at each rebuild.</summary>
    /// <param name="source">The world whose entities the census reads.</param>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    public void Refresh(IWorldStampSource source) {
        ArgumentNullException.ThrowIfNull(argument: source);

        m_stamps.Clear();

        var definition = source.Definition;

        m_scaleRow = ((definition.Population.Scale is { } scale)
            ? WorldBodyStateReads.BindingRow(slot: scale)
            : null
        );

        // A body that left stops being read: its scale slot goes back to the mirror.
        foreach (var index in m_read) {
            if (!source.IsActive(index: index)) {
                if (index < m_reads.Length) { m_reads[index]?.Release(); }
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
    // stamped bodies indexed by the mirror slot their scale reads; and the stamped bodies whose scale may still be
    // moving, each with the tick its slot last changed at.
    private readonly List<int> m_read = [];
    private IWorldStampSource? m_source;
    private readonly WorldLeaseWatch m_watch = new();
    private readonly Puck.Abstractions.Collections.MarkedIndexSet m_woken = new();
    private readonly List<(int Body, ulong Tick)> m_settling = [];

    /// <summary>Returns whether a stamped body's presented live scale differs from the one its stamp baked at the last
    /// <see cref="Refresh"/> or the last move this answered, answering each move once. The presented value is compared,
    /// not the tick a slot last changed at, so an eased scale settling between ticks is a move too. A check reads the
    /// scale of the bodies whose slot the mirror's change log names, each until the tick after its change has been
    /// presented (a slot's presented value moves only between the refresh that changed it and the next one), so a
    /// frame in which no stamped body's scale changed reads none.</summary>
    /// <returns><see langword="true"/> when the scene must rebuild so its stamps bake the moved scale.</returns>
    public bool TryTakeMove() {
        if (m_source is not { } source) {
            return false;
        }

        var mirror = source.StateMirror;
        var tick = mirror.Tick;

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

        var moved = false;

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
}
