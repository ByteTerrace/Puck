using Puck.Abstractions.Waiting;
using Puck.SignedDistance;
using Puck.SignedDistance.Queries;

namespace Puck.World.Client;

/// <summary>
/// The presentation query field of one world (<see cref="WorldQueryField"/>): the static scene a chase camera's clearance
/// sweep and cut, a limb probe and a pick ask. It is built from the same static scene the world's frame renders, its solid
/// placements and screens, and never from the live program, whose avatar catalog carries dynamic transforms: so a body is
/// never an obstacle to itself or to the camera that follows it. The boot presentation keeps one
/// (<c>WorldFramePresenter</c>, publishing it as <see cref="WorldClient.StaticField"/>), and every routed world's scene keeps
/// one (<see cref="WorldSessionSceneEmitter.QueryField"/>), so a seat presented in a routed world frames against that
/// world's walls exactly as a seat at home frames against its own.
/// </summary>
/// <remarks>
/// <para>
/// A build stamps the delivered definition's placements and screens on the thread pool, while the field it replaces stays
/// published; the caller adopts it (<see cref="Adopt"/>) on the thread that requests builds, and the rebuild that came due
/// while it ran starts then. One build runs at a time, since each reuses this field's builders. A build that
/// failed leaves no field and says why on <c>world.presentation-field</c>.
/// </para>
/// <para>
/// The field is two parts: the fixed part (the solid placements that do not respond, the screens, and whatever the caller
/// emits on its own thread, such as the boot world's neighbours' strips) and the responding part (the solid placements
/// whose shown creation follows a response sweep). A response rebuilds the responding part alone (<c>fixedToo</c> false),
/// so its cost is the rows it can swap, never the static world.
/// </para>
/// <para>
/// Not thread-safe: <see cref="Stands"/>, <see cref="Rebuild"/> and <see cref="Adopt"/> are called from one thread at a time.
/// <see cref="Field"/> is a published reference any thread may read.
/// </para>
/// </remarks>
/// <param name="publish">Called on the adopting thread with each field a build publishes, or <see langword="null"/> when
/// one leaves none.</param>
/// <param name="world">The world named in the field's narration, or <see langword="null"/> for the boot world.</param>
public sealed class WorldPresentationField(Action<WorldQueryField?>? publish = null, string? world = null) {
    private readonly Action<WorldQueryField?>? m_publish = publish;
    private readonly string m_narrated = ((world is null) ? "" : $"'{world}' ");
    // The emission storage each build reuses; one build runs at a time.
    private readonly SdfProgramBuilder m_builder = new();
    private readonly SdfProgramBuilder m_respondingBuilder = new();
    // Each placement exclusion narrated, so a rebuild repeats none of them.
    private readonly HashSet<(string Placement, string Reason)> m_reported = [];

    private static readonly WaitReason BuildWait = new(Subsystem: "world.presentation-field", WaitsFor: "the first query field build");

    private Task<Build>? m_build;
    // Whether a rebuild came due while a build ran, whether it includes the fixed part, and what it builds from.
    private bool m_owed;
    private bool m_owedFixed;
    private WorldDefinition? m_owedDefinition;

    private IReadOnlyList<WorldScreen> m_owedFaces = [];

    private Action<SdfProgramBuilder>? m_owedEmit;
    // What the latest completed build was built from: its document, the parts it read, and the faces it composed.
    private WorldDefinition? m_document;

    private WorldDocumentInputs m_inputs = WorldDocumentInputs.All;

    private IReadOnlyList<WorldScreen>? m_faces;
    private WorldQueryField? m_field;

    /// <summary>Gets the published field, or <see langword="null"/> before the first build completes or after a build
    /// that left none.</summary>
    public WorldQueryField? Field => Volatile.Read(location: ref m_field);

    /// <summary>Builds the field a World presents a definition with when it boots (<c>WorldFramePresenter</c>): its solid
    /// placements and the screen faces its placements imply (<see cref="WorldPrototypeFacets.Derive"/>), with no
    /// neighbour's strip, which only a running World has. A tool that asks the World's own questions offline (a map, a
    /// camera's clearance, a player package's prewarmed ground) builds it so, and a product it derives is keyed alike
    /// (<see cref="SdfFieldEvaluator.FieldKey"/>).</summary>
    /// <param name="definition">The definition.</param>
    /// <param name="wait">How long the build may take.</param>
    /// <returns>The field, or <see langword="null"/> when the definition builds none or the build outlives
    /// <paramref name="wait"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static WorldQueryField? Of(WorldDefinition definition, WaitDeadline wait) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        var presentation = new WorldPresentationField();

        presentation.Rebuild(definition: definition, faces: WorldPrototypeFacets.Derive(
            definition: definition,
            derivedFaceBase: WorldPlacementPolicy.DerivedFaceBase(definition: definition),
            derivedFaceScreens: definition.DerivedFaceScreens,
            seating: definition
        ).Faces);
        presentation.Adopt(wait: wait);

        return presentation.Field;
    }

    /// <summary>Gets whether a build is running or owed, so the published field may not yet be the one the latest
    /// request calls for.</summary>
    public bool Pending => ((m_build is not null) || m_owed);

    /// <summary>Returns whether a delivery leaves the field standing: no build is running, and the delivery moved none of
    /// the parts the latest build read nor the faces it composed (a views row moves no solid placement or screen). When it
    /// does, the field is taken as built from <paramref name="definition"/>.</summary>
    /// <param name="definition">The delivered definition.</param>
    /// <param name="faces">The derived faces the delivery reconciled.</param>
    /// <returns><see langword="true"/> when the field needs no rebuild for the delivery.</returns>
    public bool Stands(WorldDefinition definition, IReadOnlyList<WorldScreen> faces) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        if (
            (m_build is not null) ||
            (m_document is not { } built) ||
            !ReferenceEquals(objA: faces, objB: m_faces) ||
            WorldDocumentInputs.Changed(after: definition, before: built).Overlaps(other: m_inputs)
        ) {
            return false;
        }

        m_document = definition;

        return true;
    }
    /// <summary>Starts a build from a definition, or owes one when a build is running.</summary>
    /// <param name="definition">The definition whose solid placements and screens the field holds.</param>
    /// <param name="faces">The derived faces the field's screen slabs are composed from.</param>
    /// <param name="fixedToo">Whether the fixed part is rebuilt too, rather than the responding part alone.</param>
    /// <param name="emit">What the caller emits into the fixed part on this thread before the build starts (the boot
    /// world's neighbours' strips), or <see langword="null"/> for nothing. An <see cref="ArgumentException"/> it throws
    /// leaves no field.</param>
    public void Rebuild(WorldDefinition definition, IReadOnlyList<WorldScreen> faces, bool fixedToo = true, Action<SdfProgramBuilder>? emit = null) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: faces);

        if (m_build is not null) {
            m_owed = true;
            m_owedFixed |= fixedToo;
            m_owedDefinition = definition;
            m_owedFaces = faces;
            m_owedEmit = emit;

            return;
        }

        fixedToo |= (m_owedFixed || (m_field is null));
        m_owed = false;
        m_owedFixed = false;
        m_owedDefinition = null;
        m_owedEmit = null;

        var held = (fixedToo ? null : m_field?.Fixed);
        var heldOwners = ((held is null) ? null : m_field?.FixedOwners);
        SdfProgramBuilder? builder = null;

        if (held is null) {
            builder = m_builder;
            builder.Clear();
            try {
                emit?.Invoke(obj: builder);
            } catch (ArgumentException exception) {
                Publish(field: null);
                m_document = null;
                ReportUnavailable(exception: exception);

                return;
            }
        }

        var respondingBuilder = m_respondingBuilder;

        // The build records what it reads of the document on its own thread, which the next delivery is judged by.
        m_build = Task.Run(function: () => WorldDocumentReads.Record(build: () => BuildParts(
            builder: builder,
            definition: definition,
            faces: faces,
            fixedPart: held,
            heldOwners: heldOwners,
            respondingBuilder: respondingBuilder
        ), inputs: out var read) with { Document = definition, Faces = faces, Inputs = read, KeptFixed = (held is not null) });
        Adopt();
    }
    /// <summary>Publishes the field a finished build made, then starts the rebuild that came due while it ran; a build still
    /// running is waited for only until <paramref name="wait"/>, and is left running when that passes first.</summary>
    /// <param name="wait">The deadline a query that must answer from the first field waits for a running build until, or
    /// <see langword="null"/> to wait for none.</param>
    public void Adopt(WaitDeadline? wait = null) {
        if ((m_build is { } running) && !running.IsCompleted && (wait is { } deadline) &&
            (HostWaits.Wait(deadline: deadline, reason: in BuildWait, task: running) == WaitOutcome.DeadlinePassed)) {
            return;
        }

        Build built;

        if ((m_build is { } build) && build.IsCompleted) {
            m_build = null;
            built = build.GetAwaiter().GetResult();
        } else {
            return;
        }

        foreach (var (placement, reason) in built.Excluded) {
            if (m_reported.Add(item: (placement.Id, reason))) {
                WorldClientDiagnostics.Report(channel: "world.presentation-field", text: $"{m_narrated}excluded placement '{placement.Id}': {reason}");
            }
        }

        Publish(field: built.Field);
        m_inputs = ((built.KeptFixed && (m_document is not null)) ? m_inputs | built.Inputs : built.Inputs);
        m_document = ((built.Field is null) ? null : built.Document);
        m_faces = built.Faces;

        if (built.Refusal is { } refusal) {
            ReportUnavailable(exception: refusal);
        }

        if (m_owed && (m_owedDefinition is { } owed)) {
            Rebuild(definition: owed, emit: m_owedEmit, faces: m_owedFaces, fixedToo: m_owedFixed);
        }
    }

    private void Publish(WorldQueryField? field) {
        Volatile.Write(location: ref m_field, value: field);
        m_publish?.Invoke(obj: field);
    }
    // Placement admission isolates unsupported props. A failure in the remaining combined scene still leaves no field; name
    // it so missing surface targets cannot be mistaken for a probe or rig problem.
    private void ReportUnavailable(Exception exception) => WorldClientDiagnostics.Report(channel: "world.presentation-field", text: $"{m_narrated}unavailable; camera clearance and surface effectors have no query field: {exception.Message.ReplaceLineEndings(replacementText: " ")}");
    // The build's pool half: the fixed part, unless one is held (the definition's solid placements that do not respond, as
    // their contact lowering, and its screens, over whatever the caller emitted into the builder), then the responding
    // part, each a program and its evaluator. A refusal is returned for the adopting thread to report, with the placements
    // the field excluded.
    private static Build BuildParts(SdfProgramBuilder? builder, SdfFieldEvaluator? fixedPart, IReadOnlyDictionary<ulong, string>? heldOwners, WorldDefinition definition, IReadOnlyList<WorldScreen> faces, SdfProgramBuilder respondingBuilder) {
        // The placement each of the fixed part's instances stands for: the held part's, else filled as the part is emitted.
        var fixedOwners = heldOwners;
        var excluded = new List<(WorldPlacement Placement, string Reason)>();

        try {
            // Only what every body touches: a solid placement no pass opens (WorldSolid.Passes), since one field serves
            // every seat and a camera must not stop in front of a body that crossed. A presentation-only placement (the
            // wallpaper-folded ground texture) has no fixed-point query twin and would refuse the whole field.
            var allPlacements = definition.Placements;
            var solid = new List<WorldPlacement>(capacity: allPlacements.Count);

            for (var index = 0; (index < allPlacements.Count); index++) {
                var placement = allPlacements[index];

                if (placement.Solid is { Gated: false }) { solid.Add(item: placement); }
            }
            var queryable = WorldPlacementStamper.Queryable(
                definition: definition,
                placements: solid,
                excluded: (placement, reason) => excluded.Add(item: (placement, reason))
            );
            var fixedPlacements = ((fixedPart is null) ? new List<WorldPlacement>(capacity: queryable.Count) : ((List<WorldPlacement>?)null));
            List<WorldPlacement>? responding = null;

            for (var index = 0; (index < queryable.Count); index++) {
                var placement = queryable[index];

                if (placement.Respond is { Count: > 0 }) {
                    (responding ??= []).Add(item: placement);
                } else {
                    fixedPlacements?.Add(item: placement);
                }
            }

            if (fixedPart is null) {
                var emitted = new Dictionary<ulong, string>(capacity: fixedPlacements!.Count);

                fixedOwners = emitted;
                WorldPlacementStamper.EmitContact(builder: builder!, definition: definition, owners: emitted, placements: fixedPlacements!);
                // The faces the caller reconciled this delivery against, so the field's screen slabs are the ones its frame
                // composes, less the glass of every door.
                WorldStaticSceneEmit.Emit(
                    builder: builder!,
                    derivedFaces: WithoutDoorGlass(definition: definition, faces: faces),
                    screens: definition.ScreenFrames
                );
                // Regional: a probe or a sweep walks the chains near its samples, not the whole static world.
                fixedPart = WorldQueryField.PartOf(builder: builder!);
            }

            SdfFieldEvaluator? respondingPart = null;
            Dictionary<ulong, string>? respondingOwners = null;

            if (responding is { Count: > 0 }) {
                respondingBuilder.Clear();
                respondingOwners = new Dictionary<ulong, string>(capacity: responding.Count);
                WorldPlacementStamper.EmitContact(builder: respondingBuilder, definition: definition, owners: respondingOwners, placements: responding);
                respondingPart = WorldQueryField.PartOf(builder: respondingBuilder);
            }

            return new Build(Excluded: excluded, Field: new WorldQueryField(fixedOwners: fixedOwners, fixedPart: fixedPart, responding: respondingPart, respondingOwners: respondingOwners), Refusal: null);
        } catch (Exception exception) when ((exception is ArgumentException or InvalidOperationException)) {
            // An instruction the contact evaluator does not interpret, or a placement bound to a live value its world has
            // not delivered.
            return new Build(Excluded: excluded, Field: null, Refusal: exception);
        }
    }
    // The faces less the glass of every portal door (WorldFaceCatalog.PortalDoors). A door's glass fills the opening a body
    // walks through, so it is no obstacle to the camera that follows the body: the boom of a body standing just past a
    // door would otherwise stop against the glass behind it. A same-world door carries a boom that passes it
    // (WorldPortalStraddle.CarryBoom), which needs the boom to reach the glass's far side; the walls and the frame round
    // the opening stay in the field.
    private static IReadOnlyList<WorldScreen> WithoutDoorGlass(WorldDefinition definition, IReadOnlyList<WorldScreen> faces) {
        var catalog = WorldFaceCatalog.For(definition: definition);
        var doors = catalog.PortalDoors(definition: definition);
        HashSet<int>? glass = null;

        foreach (var door in doors) {
            if (
                catalog.TryFind(placementId: definition.Placements[door.Row].Id, faceName: door.Face.Face, row: out var row) &&
                (row.ScreenIndex >= 0)
            ) {
                (glass ??= []).Add(item: row.ScreenIndex);
            }
        }

        return ((glass is null) ? faces : [.. faces.Where(predicate: face => !glass.Contains(item: face.Index))]);
    }

    // A finished build: its field, or the refusal that left none, and the placements it excluded. A build that kept a held
    // fixed part read only the responding part's inputs, which join the fixed part's.
    private readonly record struct Build(WorldQueryField? Field, Exception? Refusal, List<(WorldPlacement Placement, string Reason)> Excluded) {
        public WorldDefinition? Document { get; init; }
        public IReadOnlyList<WorldScreen>? Faces { get; init; }
        public WorldDocumentInputs Inputs { get; init; }
        public bool KeptFixed { get; init; }
    }
}
