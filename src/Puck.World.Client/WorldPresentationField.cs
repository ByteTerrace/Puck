using System.Runtime.ExceptionServices;
using Puck.Abstractions.Jobs;
using Puck.Hosting.Jobs;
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
/// A build stamps the delivered definition's placements and screens as a background job of the bake's class on the
/// presentation's pool (<see cref="JobPool"/>), a step a unit, while the field it replaces stays published; the caller
/// adopts it (<see cref="Adopt"/>) on the thread that requests builds, which drains the builds' channel there, and the
/// rebuild that came due while it ran starts then. One build runs at a time, since each reuses this field's builders. A
/// build that failed leaves no field and says why on <c>world.presentation-field</c>. A caller that must answer from the
/// first field finishes the build on its own thread rather than wait for a worker.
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
/// <param name="jobs">The pool its builds run on: the presentation's, or <see langword="null"/> for the process's offline
/// pool (<see cref="JobPool.Offline"/>).</param>
public sealed class WorldPresentationField(Action<WorldQueryField?>? publish = null, string? world = null, JobPool? jobs = null) {
    private readonly Action<WorldQueryField?>? m_publish = publish;
    private readonly string m_narrated = ((world is null) ? "" : $"'{world}' ");
    // The emission storage each build reuses; one build runs at a time.
    private readonly SdfProgramBuilder m_builder = new();
    private readonly SdfProgramBuilder m_respondingBuilder = new();
    // Each placement exclusion narrated, so a rebuild repeats none of them.
    private readonly HashSet<(string Placement, string Reason)> m_reported = [];
    // The builds' jobs and the channel they land through, drained where a build is adopted (Adopt). A build the pool drops
    // as it settles holds nothing to release.
    private readonly WorldClientJobs<FieldBuild> m_jobs = new(discard: static build => build.Dropped = true, jobClass: JobClass.Bake, kind: "world-query-field", pool: jobs);

    // The build in flight, or landed and not yet adopted.
    private FieldBuild? m_build;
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
    /// camera's clearance, a player package's prewarmed ground) builds it so, on its own thread, and a product it derives
    /// is keyed alike (<see cref="SdfFieldEvaluator.FieldKey"/>).</summary>
    /// <param name="definition">The definition.</param>
    /// <returns>The field, or <see langword="null"/> when the definition builds none.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static WorldQueryField? Of(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        var presentation = new WorldPresentationField();

        presentation.Rebuild(definition: definition, faces: WorldPrototypeFacets.Derive(
            definition: definition,
            derivedFaceBase: WorldPlacementPolicy.DerivedFaceBase(definition: definition),
            derivedFaceScreens: definition.DerivedFaceScreens,
            seating: definition
        ).Faces);
        presentation.Adopt(finish: true);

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

        // The build records what it reads of the document on the threads that run its steps, which the next delivery is
        // judged by.
        m_build = new FieldBuild(builder: builder, definition: definition, faces: faces, fixedPart: held, heldOwners: heldOwners, respondingBuilder: m_respondingBuilder);
        m_jobs.Submit(job: m_build);
        Adopt();
    }
    /// <summary>Publishes the field a finished build made, then starts the rebuild that came due while it ran: the install
    /// point of the field's builds, which drains their channel first, so a build that settled before the call is adopted
    /// by it. A build still running is left running, unless <paramref name="finish"/> asks for it now.</summary>
    /// <param name="finish">Whether a build in flight is finished on the calling thread, for a query that must answer
    /// from the first field: the steps no worker has run run here, and only a step a worker is running now is waited
    /// for.</param>
    public void Adopt(bool finish = false) {
        m_jobs.Drain(land: static result => result.Job.Land(fault: result.Fault));
        if (m_build is { Landed: false, Dropped: true }) {
            m_build = null;
            return;
        }
        if (finish && (m_build is { Landed: false } running)) { running.Finish(); }
        if (m_build is not { Landed: true } landed) { return; }
        m_build = null;

        var built = landed.Take();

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

    // One build of the field, a step a unit: the solid placements that do not respond, as their contact lowering, and the
    // screens, over whatever the caller emitted into the builder, unless a fixed part is held; then the responding part;
    // each a program and its evaluator. What each step reads of the document is recorded on the thread that runs it, and
    // the steps' reads join. A refusal is kept for the adopting thread to report, with the placements the field excluded;
    // any other fault is rethrown there. A caller that must answer now finishes the steps no unit has run on its own
    // thread (Finish), and a unit that comes after finds nothing left.
    private sealed class FieldBuild(SdfProgramBuilder? builder, SdfFieldEvaluator? fixedPart, IReadOnlyDictionary<ulong, string>? heldOwners, WorldDefinition definition, IReadOnlyList<WorldScreen> faces, SdfProgramBuilder respondingBuilder) : BackgroundJob {
        private enum Step {
            Select,
            EmitFixed,
            FixedPart,
            Responding,
            Done,
        }

        // The steps run under this gate, by a unit or by a caller's Finish, never both.
        private readonly Lock m_steps = new();
        private readonly List<(WorldPlacement Placement, string Reason)> m_excluded = [];
        private Step m_step;
        private bool m_takenOver;
        private WorldDocumentInputs m_read;
        private List<WorldPlacement>? m_fixedPlacements;
        private List<WorldPlacement>? m_responding;
        private readonly bool m_keptFixed = (fixedPart is not null);
        private SdfFieldEvaluator? m_fixedPart = fixedPart;
        private IReadOnlyDictionary<ulong, string>? m_fixedOwners = heldOwners;
        private Build m_built;
        private ExceptionDispatchInfo? m_fault;
        // On the adopting thread: whether the build has landed.
        private bool m_landed;

        // Set by the channel's discard action once the pool dropped the build unlanded.
        public volatile bool Dropped;
        public bool Landed => m_landed;

        protected override JobStep RunUnit(JobUnit unit) {
            if (!m_steps.TryEnter()) { return JobStep.Done; }
            try {
                while (!m_takenOver && (m_step != Step.Done) && !unit.CancellationRequested) {
                    Advance();
                    if (unit.Spent) { break; }
                }
                m_fault?.Throw();
                return (((m_step == Step.Done) || m_takenOver || unit.CancellationRequested) ? JobStep.Done : JobStep.Continue);
            } finally {
                m_steps.Exit();
            }
        }
        // Runs every step no unit has run on the calling thread, waiting only for a step a unit runs now, and lands the
        // build.
        public void Finish() {
            lock (m_steps) {
                m_takenOver = true;
                while (m_step != Step.Done) { Advance(); }
            }
            m_landed = true;
        }
        // On the adopting thread: the build settled and was drained.
        public void Land(ExceptionDispatchInfo? fault) {
            if (m_landed) { return; }
            m_fault ??= fault;
            m_landed = true;
        }
        // On the adopting thread, once landed: rethrows a fault, or answers the build.
        public Build Take() {
            m_fault?.Throw();
            return m_built;
        }

        // Runs the next step, recording what it reads of the document. A refusal ends the build with no field; any other
        // fault ends it with the fault.
        private void Advance() {
            var recording = WorldDocumentReads.Begin();

            try {
                switch (m_step) {
                    case Step.Select:
                        Select();
                        m_step = ((m_fixedPart is null) ? Step.EmitFixed : Step.Responding);
                        break;
                    case Step.EmitFixed:
                        var emitted = new Dictionary<ulong, string>(capacity: m_fixedPlacements!.Count);

                        m_fixedOwners = emitted;
                        WorldPlacementStamper.EmitContact(builder: builder!, definition: definition, owners: emitted, placements: m_fixedPlacements!);
                        // The faces the caller reconciled this delivery against, so the field's screen slabs are the ones its
                        // frame composes, less the glass of every door.
                        WorldStaticSceneEmit.Emit(
                            builder: builder!,
                            derivedFaces: WithoutDoorGlass(definition: definition, faces: faces),
                            screens: definition.ScreenFrames
                        );
                        m_step = Step.FixedPart;
                        break;
                    case Step.FixedPart:
                        // Regional: a probe or a sweep walks the chains near its samples, not the whole static world.
                        m_fixedPart = WorldQueryField.PartOf(builder: builder!);
                        m_step = Step.Responding;
                        break;
                    case Step.Responding:
                        SdfFieldEvaluator? respondingPart = null;
                        Dictionary<ulong, string>? respondingOwners = null;

                        if (m_responding is { Count: > 0 } responding) {
                            respondingBuilder.Clear();
                            respondingOwners = new Dictionary<ulong, string>(capacity: responding.Count);
                            WorldPlacementStamper.EmitContact(builder: respondingBuilder, definition: definition, owners: respondingOwners, placements: responding);
                            respondingPart = WorldQueryField.PartOf(builder: respondingBuilder);
                        }
                        End(field: new WorldQueryField(fixedOwners: m_fixedOwners, fixedPart: m_fixedPart!, responding: respondingPart, respondingOwners: respondingOwners), refusal: null);
                        break;
                }
            } catch (Exception exception) when ((exception is ArgumentException or InvalidOperationException)) {
                // An instruction the contact evaluator does not interpret, or a placement bound to a live value its world
                // has not delivered.
                End(field: null, refusal: exception);
            } catch (Exception exception) {
                m_fault = ExceptionDispatchInfo.Capture(source: exception);
                m_step = Step.Done;
            } finally {
                m_read |= recording.End();
                if (m_step == Step.Done) { m_built = m_built with { Inputs = m_read }; }
            }
        }
        // Only what every body touches: a solid placement no pass opens (WorldSolid.Passes), since one field serves every
        // seat and a camera must not stop in front of a body that crossed. A presentation-only placement (the
        // wallpaper-folded ground texture) has no fixed-point query twin and would refuse the whole field.
        private void Select() {
            var allPlacements = definition.Placements;
            var solid = new List<WorldPlacement>(capacity: allPlacements.Count);

            for (var index = 0; (index < allPlacements.Count); index++) {
                var placement = allPlacements[index];

                if (placement.Solid is { Gated: false }) { solid.Add(item: placement); }
            }
            var queryable = WorldPlacementStamper.Queryable(
                definition: definition,
                placements: solid,
                excluded: (placement, reason) => m_excluded.Add(item: (placement, reason))
            );

            m_fixedPlacements = ((m_fixedPart is null) ? new List<WorldPlacement>(capacity: queryable.Count) : null);
            for (var index = 0; (index < queryable.Count); index++) {
                var placement = queryable[index];

                if (placement.Respond is { Count: > 0 }) {
                    (m_responding ??= []).Add(item: placement);
                } else {
                    m_fixedPlacements?.Add(item: placement);
                }
            }
        }
        private void End(WorldQueryField? field, Exception? refusal) {
            m_built = new Build(Excluded: m_excluded, Field: field, Refusal: refusal) { Document = definition, Faces = faces, KeptFixed = m_keptFixed };
            m_step = Step.Done;
        }
    }
}
