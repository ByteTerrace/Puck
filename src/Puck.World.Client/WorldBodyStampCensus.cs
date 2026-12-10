using System.Diagnostics.CodeAnalysis;
using Puck.World.Authoring;

namespace Puck.World.Client;

/// <summary>
/// Resolves the authored creations of active bodies for a local or mirrored scene. A body's
/// placement, look and live size determine the stamp the scene registers, and a look with attachment choices
/// (<see cref="WorldLook.Attachments"/>) composes the body's creation from its own registers.
/// </summary>
/// <remarks>A composition is made off the frame thread: a body whose registers pick one this census has not composed yet
/// keeps the creation it wore (or, arriving, is drawn once its first composition is ready) while a worker composes the
/// creation and compiles its rig and part tables, and the worker's landing asks for a rebuild
/// (<see cref="TryTakeMove"/>), which registers the composed creation as the body's next form: the body draws its old
/// form until the new one's meshes have landed (<see cref="WorldCreationInstances"/>). A register change is noticed
/// through the same change-log watch a live-scale change is, so a frame in which no stamped body's register moved reads
/// none.</remarks>
public sealed class WorldBodyStampCensus {
    // Each active body's reads of its source's state mirror (its live scale and its attachment registers), created on
    // first need (growing with the highest body read) and released when the body leaves.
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

    // The compositions requested and not yet landed, and those a worker failed, by plan and cases; how many have landed.
    private readonly Lock m_gate = new();
    private readonly HashSet<CompositionRequest> m_pending = [];
    private readonly HashSet<CompositionRequest> m_failed = [];
    // The compositions landed since the last refresh, held so none is collected before a stamp holds it.
    private readonly List<WorldPrototype> m_landedHeld = [];
    private int m_landed;
    private int m_landedSeen;

    /// <summary>Gets the body-rooted stamps the latest <see cref="Refresh"/> found, for
    /// <see cref="WorldCreationInstances.Reconcile"/>.</summary>
    public IReadOnlyList<WorldCreationInstances.BodyStamp> Stamps => m_stamps;

    // One requested composition: a look's plan and the cases its choices picked.
    private sealed class CompositionRequest(WorldLookAttachmentPlan plan, int[] cases) : IEquatable<CompositionRequest> {
        public WorldLookAttachmentPlan Plan { get; } = plan;
        public int[] Cases { get; } = cases;

        public bool Equals(CompositionRequest? other) => ((other is not null) && ReferenceEquals(objA: Plan, objB: other.Plan) && Puck.Maths.SequenceEqualityComparer<int>.Instance.Equals(x: Cases, y: other.Cases));
        public override bool Equals(object? obj) => Equals(other: (obj as CompositionRequest));
        public override int GetHashCode() => HashCode.Combine(value1: System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o: Plan), value2: Puck.Maths.SequenceEqualityComparer<int>.Instance.GetHashCode(obj: Cases));
    }
    // A body's attachment registers, read through its lease: each choice's register row keyed by the body, at its stored
    // truth, as raw Q48.16 bits.
    private readonly record struct LeaseRegisters(WorldStateLease Reads, WorldLookAttachmentPlan Plan) : WorldLookAttachmentPlan.IRegisters {
        public bool TryRead(int choice, out long raw) {
            var sample = Reads.Sample(slot: Reads.Slot(key: StateBinding.BodyKey, row: Plan.RegisterRows[choice], source: Plan.Choices[choice], target: true));

            raw = 0L;
            if (!sample.Value.HasValue || (sample.Value.Kind is not (Puck.State.CellKind.Fixed or Puck.State.CellKind.Int))) { return false; }
            raw = sample.Value.Raw;

            return true;
        }
    }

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
            if (Compose(index: index, plan: plan, reads: reads, look: look) is not { } composed) { return null; }
            creation = composed;
        } else {
            m_bodyCases[index] = null;
        }

        var liveScale = WorldGaitDrivers.LiveBodyScale(reads: reads, scaleRow: m_scaleRow);

        m_bakedScale[index] = liveScale;
        m_worn[index] = creation;

        return new WorldCreationInstances.BodyStamp(BodyIndex: index, Creation: creation, Scale: scale * liveScale, Look: look);
    }
    // The creation a body's registers pick for a look with attachment choices: its composition when this census holds it,
    // else the creation the body wore over the same base while a worker composes the new one, else null (an arriving
    // body is drawn once its first composition is ready). A composition a worker failed draws the base alone.
    private WorldPrototype? Compose(int index, WorldLookAttachmentPlan plan, WorldStateLease reads, WorldLook look) {
        var cases = ((plan.Choices.Count <= 16) ? stackalloc int[plan.Choices.Count] : new int[plan.Choices.Count]);

        if (!plan.Choose(cases: cases, registers: new LeaseRegisters(Plan: plan, Reads: reads))) {
            m_bodyCases[index] = null;

            return plan.Basis;
        }
        if ((m_bodyCases[index] is not { } held) || !held.AsSpan().SequenceEqual(other: cases)) { m_bodyCases[index] = cases.ToArray(); }
        if (plan.TryComposed(cases: cases, composed: out var composed)) {
            return composed;
        }

        var request = new CompositionRequest(cases: m_bodyCases[index]!, plan: plan);

        lock (m_gate) {
            if (m_failed.Contains(item: request)) { return plan.Basis; }
            if (m_pending.Add(item: request)) { Start(look: look, request: request); }
        }

        return ((m_worn[index] is { } worn) && Composes(basis: plan.Basis, worn: worn)) ? worn : null;
    }
    // Composes one request on a worker and warms everything a registration reads (the rig, the look's followed rig, the
    // part table, the engine document and the identity), so the frame that registers it compiles nothing.
    private void Start(CompositionRequest request, WorldLook look) {
        _ = Task.Run(action: () => {
            var failed = false;

            try {
                var composed = request.Plan.Compose(cases: request.Cases);

                // The plan holds it weakly; this census holds it until the refresh that registers it.
                lock (m_gate) { m_landedHeld.Add(item: composed); }
                // A composition holding state derives its rig on the frame thread, which owns that state.
                if (!composed.SharesDerivations) { return; }
                _ = composed.Hash;
                _ = composed.EngineDocument;
                _ = CreationMotionPlan.Of(rig: composed.Rig.Follow(partDynamics: look.Motion.PartDynamics));
                _ = CreationPartCompiler.Compile(document: composed.Document);
            } catch (Exception exception) when (exception is Puck.Assets.Documents.DocumentValidationException or ArgumentException or InvalidOperationException) {
                failed = true;
                WorldClientDiagnostics.Report(channel: "world.attachments", text: $"'{request.Plan.Basis.Id}' did not compose with cases [{string.Join(separator: ", ", values: request.Cases)}]; the body wears it alone: {exception.Message.ReplaceLineEndings(replacementText: " ")}");
            } finally {
                lock (m_gate) {
                    _ = m_pending.Remove(item: request);
                    if (failed) { _ = m_failed.Add(item: request); }
                }
                _ = Interlocked.Increment(location: ref m_landed);
            }
        });
    }

    /// <summary>Refreshes the census from a source's active entities. Called at each rebuild.</summary>
    /// <param name="source">The world whose entities the census reads.</param>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    public void Refresh(IWorldStampSource source) {
        ArgumentNullException.ThrowIfNull(argument: source);

        m_stamps.Clear();
        m_landedSeen = Volatile.Read(location: ref m_landed);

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
        lock (m_gate) {
            m_landedHeld.RemoveAll(match: composed => m_stamps.Exists(match: stamp => ReferenceEquals(objA: stamp.Creation, objB: composed)) || (Volatile.Read(location: ref m_landed) == m_landedSeen));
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
    // stamped bodies indexed by the mirror slot their scale and registers read; and the stamped bodies whose scale may
    // still be moving, each with the tick its slot last changed at.
    private readonly List<int> m_read = [];
    private IWorldStampSource? m_source;
    private readonly WorldLeaseWatch m_watch = new();
    private readonly Puck.Abstractions.Collections.MarkedIndexSet m_woken = new();
    private readonly List<(int Body, ulong Tick)> m_settling = [];

    /// <summary>Returns whether the scene must rebuild for its body stamps: a stamped body's presented live scale differs
    /// from the one its stamp baked at the last <see cref="Refresh"/> or the last move this answered (answering each move
    /// once), a body's attachment registers now pick other cases than its stamp was composed from, or a worker landed a
    /// composition since the last refresh. The presented scale is compared, not the tick a slot last changed at, so an
    /// eased scale settling between ticks is a move too. A check reads only the bodies whose slots the mirror's change
    /// log names, each scale until the tick after its change has been presented, so a frame in which no stamped body's
    /// scale or register changed and no composition landed reads none.</summary>
    /// <returns><see langword="true"/> when the scene must rebuild so its stamps bake the moved scale or wear the
    /// composed creation.</returns>
    public bool TryTakeMove() {
        if (m_source is not { } source) {
            return false;
        }

        var moved = (Volatile.Read(location: ref m_landed) != m_landedSeen);
        var mirror = source.StateMirror;
        var tick = mirror.Tick;

        m_woken.Clear();
        if (!m_watch.Collect(mirror: mirror, woken: m_woken)) {
            // The changes cannot be named slot by slot, so every stamped body is read.
            m_settling.Clear();
            foreach (var stamp in m_stamps) {
                m_settling.Add(item: (stamp.BodyIndex, tick));
                moved |= CasesMoved(body: stamp.BodyIndex, look: stamp.Look);
            }
        } else {
            foreach (var body in m_woken.Members) {
                var at = 0;

                while ((at < m_settling.Count) && (m_settling[at].Body != body)) {
                    at++;
                }

                if (at == m_settling.Count) { m_settling.Add(item: (body, tick)); } else { m_settling[at] = (body, tick); }
                if (source.Look(index: body).Attachments is { Count: > 0 }) {
                    moved |= CasesMoved(body: body, look: source.Look(index: body));
                }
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
    // Whether a stamped body's attachment registers pick other cases than its last refresh read.
    private bool CasesMoved(int body, WorldLook look) {
        if ((m_source is not { } source) || (((uint)body) >= ((uint)m_reads.Length)) || (m_reads[body] is not { } reads) ||
            (WorldLookAttachments.PlanFor(definition: source.Definition, look: look) is not { } plan)) {
            return false;
        }

        var cases = ((plan.Choices.Count <= 16) ? stackalloc int[plan.Choices.Count] : new int[plan.Choices.Count]);
        var any = plan.Choose(cases: cases, registers: new LeaseRegisters(Plan: plan, Reads: reads));

        return ((m_bodyCases[body] is { } held) ? (!any || !held.AsSpan().SequenceEqual(other: cases)) : any);
    }
}
